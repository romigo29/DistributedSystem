#requires -Version 5.1

[CmdletBinding()]
param(
    [ValidateRange(1, 100)]
    [int] $Clients = 10,

    [ValidateRange(1, 1000)]
    [int] $RequestsPerClient = 50,

    [ValidateRange(1, 65535)]
    [int] $Port = 5000,

    [ValidateSet('Search', 'Rental')]
    [string] $Scenario = 'Search',

    [ValidateRange(1, 2147483647)]
    [int] $CarId = 1,

    [ValidateRange(1, 2147483647)]
    [int] $CustomerId = 1,

    [datetime] $StartDate = [datetime]::Today.AddDays(1),

    [ValidateRange(1, 600)]
    [int] $TimeoutSeconds = 5,

    [ValidateRange(0, 5)]
    [int] $ConsensusRetries = 2,
    [switch] $SkipComposeCalendar
)

$ErrorActionPreference = 'Stop'
if ($Scenario -eq 'Rental' -and -not $PSBoundParameters.ContainsKey('TimeoutSeconds')) {
    # Rental writes wait for the server's reservation and replication locks.
    $TimeoutSeconds = 180
}
$operations = if ($Scenario -eq 'Rental') { 'CreateRental', 'ReturnCar' } else { 'SearchCar' }
$plannedPerOperation = $Clients * $RequestsPerClient
$rentalDays = @()
if ($Scenario -eq 'Rental') {
    $culture = [Globalization.CultureInfo]::InvariantCulture
    $day = $StartDate.Date
    $occupiedPeriods = @()
    $composeFile = Join-Path (Split-Path -Parent $PSScriptRoot) 'compose.yaml'
    $publishedAddress = $null
    if (-not $SkipComposeCalendar -and (Test-Path -LiteralPath $composeFile) -and (Get-Command docker -ErrorAction SilentlyContinue)) {
        try {
            $addresses = @(docker compose -f $composeFile port server 5000 2>$null)
            if ($LASTEXITCODE -eq 0) {
                $publishedAddress = $addresses
            }
        }
        catch {
            # A server started outside Compose can still be tested.
            $publishedAddress = $null
        }
    }

    if ($publishedAddress -contains "127.0.0.1:$Port" -or $publishedAddress -contains "0.0.0.0:$Port") {
        $firstDay = $day.ToString('yyyy-MM-dd', $culture)
        $sql = @"
SELECT to_char(startdate, 'YYYY-MM-DD'), to_char(enddate, 'YYYY-MM-DD')
FROM rentals
WHERE carid = $CarId AND status IN (0, 1) AND enddate >= DATE '$firstDay';
"@
        $occupiedPeriods = @(foreach ($database in 'primary', 'replica') {
            $rows = @(docker compose -f $composeFile exec -T $database psql -X -U rental -d car_rental --no-align --tuples-only --set ON_ERROR_STOP=1 --command $sql)
            if ($LASTEXITCODE -ne 0) {
                throw "Could not read the rental calendar from $database."
            }
            foreach ($row in $rows) {
                $start, $end = $row -split '\|', 2
                [pscustomobject]@{
                    Start = [datetime]::ParseExact($start, 'yyyy-MM-dd', $culture)
                    End = [datetime]::ParseExact($end, 'yyyy-MM-dd', $culture)
                }
            }
        })
        $occupiedPeriods = @($occupiedPeriods | Sort-Object Start)
    }
    elseif (-not $SkipComposeCalendar) {
        Write-Warning "The Compose rental calendar could not be verified for port $Port. Check that the dates starting at -StartDate are free."
    }

    $rentalDays = [string[]]::new($plannedPerOperation)
    $periodIndex = 0
    for ($offset = 0; $offset -lt $rentalDays.Length; $offset++) {
        while ($periodIndex -lt $occupiedPeriods.Count -and $occupiedPeriods[$periodIndex].Start -le $day) {
            $period = $occupiedPeriods[$periodIndex]
            if ($period.End -ge $day) {
                $day = $period.End.AddDays(1)
            }
            $periodIndex++
        }
        $rentalDays[$offset] = $day.ToString('dd.MM.yyyy', $culture)
        if ($offset + 1 -lt $rentalDays.Length) {
            $day = $day.AddDays(1)
        }
    }
}
$settings = @{
    Operations = $operations
    Iterations = $RequestsPerClient
    Port = $Port
    CarId = $CarId.ToString()
    CustomerId = $CustomerId.ToString()
    RentalDays = $rentalDays
    TimeoutMilliseconds = $TimeoutSeconds * 1000
    ConsensusRetries = $ConsensusRetries
}

$runClient = {
    param([int] $clientNumber, [hashtable] $settings)

    $ErrorActionPreference = 'Stop'
    $consensusNotAchieved = 8 # Shared/Protocol/Response.cs
    $stats = @{}
    foreach ($operation in $settings.Operations) {
        $stats[$operation] = [pscustomobject]@{
            Latencies = [Collections.Generic.List[double]]::new()
            ServerErrors = 0
            ConsensusRejections = 0
            RetryAttempts = 0
        }
    }
    $pendingRentals = [Collections.Generic.List[string]]::new()
    $firstError = $null
    $requestContext = 'Connect'
    $tcp = [Net.Sockets.TcpClient]::new()
    $reader = $null
    $writer = $null
    try {
        if (-not $tcp.ConnectAsync('127.0.0.1', $settings.Port).Wait(5000)) {
            throw 'Connection timed out.'
        }
        $tcp.ReceiveTimeout = $settings.TimeoutMilliseconds
        $tcp.SendTimeout = $settings.TimeoutMilliseconds
        $stream = $tcp.GetStream()
        $encoding = [Text.UTF8Encoding]::new($false)
        $reader = [IO.StreamReader]::new($stream, $encoding, $true, 1024, $true)
        $writer = [IO.StreamWriter]::new($stream, $encoding, 1024, $true)
        $writer.AutoFlush = $true

        for ($index = 0; $index -lt $settings.Iterations; $index++) {
            $rentalId = $null
            foreach ($operation in $settings.Operations) {
                $requestContext = $operation
                switch ($operation) {
                    'SearchCar' {
                        $operationCode = 1
                        $payload = @{ City = $null }
                    }
                    'CreateRental' {
                        $operationCode = 2
                        $dayOffset = ($clientNumber - 1) * $settings.Iterations + $index
                        $day = $settings.RentalDays[$dayOffset]
                        $requestContext = "$operation (car $($settings.CarId), $day)"
                        $payload = @{
                            CarId = $settings.CarId
                            CustomerId = $settings.CustomerId
                            StartDate = $day
                            EndDate = $day
                        }
                    }
                    'ReturnCar' {
                        $operationCode = 4
                        $requestContext = "$operation (rental $rentalId)"
                        $payload = @{ RentalId = $rentalId }
                    }
                }

                $requestClock = [Diagnostics.Stopwatch]::StartNew()
                for ($attempt = 0; ; $attempt++) {
                    $requestId = [guid]::NewGuid()
                    $request = @{
                        RequestId = $requestId
                        ClientId = "load-$clientNumber"
                        Operation = $operationCode
                        Payload = $payload
                    } | ConvertTo-Json -Compress

                    $writer.WriteLine($request)
                    $line = $reader.ReadLine()
                    if ($null -eq $line) {
                        throw 'Server closed the connection.'
                    }
                    $response = $line | ConvertFrom-Json
                    if ($response.RequestId -ne $requestId.ToString()) {
                        throw 'Unexpected response RequestId.'
                    }

                    # The server requires consensus before changing rental data.
                    if ($operation -eq 'SearchCar' -or $response.Success -eq $true -or $response.Error -ne $consensusNotAchieved) {
                        break
                    }
                    $stats[$operation].ConsensusRejections++
                    if ($attempt -ge $settings.ConsensusRetries) {
                        break
                    }

                    Start-Sleep -Milliseconds (Get-Random -Minimum 250 -Maximum 751)
                    $stats[$operation].RetryAttempts++
                }
                $requestClock.Stop()

                if ($response.Success -ne $true) {
                    $stats[$operation].ServerErrors++
                    if ($null -eq $firstError) {
                        $firstError = "${requestContext}: server error $($response.Error): $($response.ErrorMessage)"
                    }
                    if ($operation -eq 'CreateRental') { break }
                    continue
                }

                if ($operation -eq 'CreateRental') {
                    $id = 0
                    if (-not [int]::TryParse([string] $response.Data.Id, [ref] $id) -or $id -le 0) {
                        throw 'The response did not contain a valid rental ID.'
                    }
                    $rentalId = $id.ToString()
                    $pendingRentals.Add($rentalId)
                }
                elseif ($operation -eq 'ReturnCar') {
                    [void] $pendingRentals.Remove($rentalId)
                }
                $stats[$operation].Latencies.Add($requestClock.Elapsed.TotalMilliseconds)
            }
        }
    }
    catch {
        $cause = $_.Exception.GetBaseException()
        if ($cause -is [Net.Sockets.SocketException] -and $cause.SocketErrorCode -eq [Net.Sockets.SocketError]::TimedOut) {
            $firstError = "${requestContext}: timed out after $($settings.TimeoutMilliseconds / 1000) seconds. The outcome on the server is unknown."
        }
        else {
            $firstError = "${requestContext}: $($_.Exception.Message)"
        }
    }
    finally {
        $tcp.Dispose()
        if ($null -ne $reader) { $reader.Dispose() }
        if ($null -ne $writer) { $writer.Dispose() }
    }

    [pscustomobject]@{
        Client = $clientNumber
        Stats = $stats
        PendingRentals = $pendingRentals.ToArray()
        Error = $firstError
    }
}

$pool = [runspacefactory]::CreateRunspacePool(1, $Clients)
$workers = [Collections.Generic.List[object]]::new()
try {
    $pool.Open()
    $wallClock = [Diagnostics.Stopwatch]::StartNew()
    foreach ($clientNumber in 1..$Clients) {
        $worker = [powershell]::Create()
        $entry = [pscustomobject]@{ Pipeline = $worker; Pending = $null }
        $workers.Add($entry)
        $worker.RunspacePool = $pool
        [void] $worker.AddScript($runClient.ToString()).AddArgument($clientNumber).AddArgument($settings)
        $entry.Pending = $worker.BeginInvoke()
    }
    $results = @(foreach ($entry in $workers) {
        $entry.Pipeline.EndInvoke($entry.Pending)
    })
    $wallClock.Stop()
}
finally {
    foreach ($entry in $workers) {
        $entry.Pipeline.Dispose()
    }
    $pool.Dispose()
}

$duration = $wallClock.Elapsed.TotalSeconds
$failedCreations = 0
foreach ($operation in $operations) {
    $operationStats = $results | ForEach-Object { $_.Stats[$operation] }
    $latencies = @($operationStats | ForEach-Object { $_.Latencies } | Sort-Object)
    $successfulCount = $latencies.Count
    $serverErrors = ($operationStats | Measure-Object -Property ServerErrors -Sum).Sum
    $skipped = 0
    if ($operation -eq 'CreateRental') { $failedCreations = $serverErrors }
    if ($operation -eq 'ReturnCar') { $skipped = $failedCreations }
    $average = $null
    $p95 = $null
    if ($successfulCount -gt 0) {
        $average = [math]::Round(($latencies | Measure-Object -Average).Average, 2)
        $p95Index = [int][math]::Ceiling(0.95 * $successfulCount) - 1
        $p95 = [math]::Round($latencies[$p95Index], 2)
    }

    [pscustomobject]@{
        Operation = $operation
        Clients = $Clients
        PlannedRequests = $plannedPerOperation
        Successful = $successfulCount
        ServerErrors = $serverErrors
        ConsensusRejections = ($operationStats | Measure-Object -Property ConsensusRejections -Sum).Sum
        RetryAttempts = ($operationStats | Measure-Object -Property RetryAttempts -Sum).Sum
        Skipped = $skipped
        Unfinished = $plannedPerOperation - $successfulCount - $serverErrors - $skipped
        ElapsedSeconds = [math]::Round($duration, 2)
        SuccessfulRequestsPerSecond = [math]::Round($successfulCount / $duration, 2)
        AverageMilliseconds = $average
        P95Milliseconds = $p95
    }
}

foreach ($result in $results | Where-Object Error) {
    Write-Warning "Client $($result.Client): $($result.Error)"
}
foreach ($result in $results | Where-Object PendingRentals) {
    Write-Warning "Client $($result.Client): no successful return response for rental IDs $($result.PendingRentals -join ', ')."
}
