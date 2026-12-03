#!/usr/bin/env bash
set -euo pipefail

results_dir=${1:?Specify the test results directory}
mkdir -p "$results_dir"

pg_bin=/usr/lib/postgresql/17/bin
# The Jenkins service provides a 256 MiB /dev/shm for the disposable cluster.
run_dir=$(mktemp -d /dev/shm/riot-ci.XXXXXXXX)
pg_data=$run_dir/postgres
server_pid=

cleanup() {
    local status=$?
    if [[ -n "$server_pid" ]]; then
        kill "$server_pid" 2>/dev/null || true
        wait "$server_pid" 2>/dev/null || true
    fi
    if [[ -f "$pg_data/postmaster.pid" ]]; then
        if ! "$pg_bin/pg_ctl" -D "$pg_data" -m immediate -w stop >/dev/null; then
            echo 'Failed to stop the temporary PostgreSQL instance.' >&2
            exit 1
        fi
    fi
    rm -rf -- "$run_dir"
    exit "$status"
}
trap cleanup EXIT
trap 'exit 130' INT
trap 'exit 143' TERM

export PGHOST="$run_dir" PGPORT=5432 PGUSER=rental
PGPASSWORD=$(cat /proc/sys/kernel/random/uuid)
export PGPASSWORD
printf '%s\n' "$PGPASSWORD" > "$run_dir/password"
"$pg_bin/initdb" -D "$pg_data" --username="$PGUSER" \
    --auth=scram-sha-256 --pwfile="$run_dir/password" >/dev/null
rm -- "$run_dir/password"
"$pg_bin/pg_ctl" -D "$pg_data" -l "$results_dir/postgresql.log" \
    -o "-c listen_addresses= -c unix_socket_directories=$PGHOST" -w start

psql -X --quiet --set ON_ERROR_STOP=1 --dbname postgres --file Database/04_test_database.sql
connection="Host=$PGHOST;Port=$PGPORT;Username=$PGUSER;Timeout=15;Command Timeout=30"
export CAR_RENTAL_TEST_CONNECTION_STRING="$connection;Database=car_rental_tests;Pooling=false"
dotnet test Tests/Tests.csproj --configuration Release --no-build --no-restore \
    --logger 'trx;LogFileName=tests.trx' --results-directory "$results_dir"

for database in car_rental car_rental_replica; do
    createdb "$database"
    psql -X --quiet --set ON_ERROR_STOP=1 --dbname "$database" \
        --file Database/01_schema.sql --file Database/02_procedures.sql --file Database/03_seed.sql
done

# Reuse database connections across the concurrent load test requests.
export PRIMARY_CONNECTION_STRING="$connection;Database=car_rental;Pooling=true"
export REPLICA_CONNECTION_STRING="$connection;Database=car_rental_replica;Pooling=true"
dotnet Server/bin/Release/net8.0/Server.dll </dev/null > "$results_dir/server.log" 2>&1 &
server_pid=$!

for ((attempt=0; attempt<40; attempt++)); do
    if ! kill -0 "$server_pid" 2>/dev/null; then
        echo 'Rental server stopped before accepting connections.' >&2
        exit 1
    fi
    if ( : </dev/tcp/127.0.0.1/5000 ) 2>/dev/null; then
        break
    fi
    sleep 1
done
if ((attempt == 40)); then
    echo 'Rental server did not start within 40 seconds.' >&2
    exit 1
fi

pwsh -NoLogo -NoProfile -NonInteractive -Command '
    $ErrorActionPreference = "Stop"
    $search = @(& ./Tests/Invoke-RentalLoadTest.ps1 -Scenario Search -Clients 10 -RequestsPerClient 20 -TimeoutSeconds 30)
    $rental = @(& ./Tests/Invoke-RentalLoadTest.ps1 -Scenario Rental -Clients 3 -RequestsPerClient 2 -SkipComposeCalendar)
    $summary = $search + $rental
    $summary | Format-List
    if ($summary.Count -ne 3 -or ($summary | Where-Object { $_.Successful -ne $_.PlannedRequests })) {
        throw "One or more load test operations did not complete successfully."
    }
' | tee "$results_dir/load-test.log"
