[CmdletBinding()]
param(
    [ValidatePattern('^[1-9][0-9]*(m|h)$')]
    [string] $Duration = '8h'
)

$ErrorActionPreference = 'Stop'
$context = 'docker-desktop'
$namespace = 'default'
$account = 'riot-cicd-deployer'
$composeFile = Join-Path (Split-Path -Parent $PSScriptRoot) 'compose.jenkins.yaml'
$rbacFile = Join-Path $PSScriptRoot 'kubernetes-rbac.yaml'

$cluster = kubectl --context $context config view --minify --flatten --raw -o 'jsonpath={.clusters[0].cluster.server}{"\n"}{.clusters[0].cluster.certificate-authority-data}'
if ($LASTEXITCODE -ne 0 -or $cluster.Count -ne 2 -or $cluster[0] -ne 'https://kubernetes.docker.internal:6443' -or -not $cluster[1]) {
    throw 'The docker-desktop context must identify the local Kubernetes endpoint and contain its CA certificate.'
}

kubectl --context $context apply -f $rbacFile
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$token = kubectl --context $context --namespace $namespace create token $account "--duration=$Duration"
if ($LASTEXITCODE -ne 0 -or -not $token) { throw 'Could not issue the Jenkins deployment token.' }

try {
    $config = @{
        apiVersion = 'v1'
        kind = 'Config'
        clusters = @(@{
            name = $context
            cluster = @{ server = $cluster[0]; 'certificate-authority-data' = $cluster[1] }
        })
        users = @(@{ name = $account; user = @{ token = $token } })
        contexts = @(@{
            name = $context
            context = @{ cluster = $context; user = $account; namespace = $namespace }
        })
        'current-context' = $context
    } | ConvertTo-Json -Depth 8

    $config | docker compose -f $composeFile exec -T jenkins sh -ec '
        umask 077
        mkdir -p "$HOME/.kube"
        temporary=$(mktemp "$HOME/.kube/riot-cicd.XXXXXXXX")
        trap "rm -f -- \"$temporary\"" EXIT
        cat > "$temporary"
        kubectl --kubeconfig "$temporary" auth can-i patch deployment/car-rental-server --quiet
        kubectl --kubeconfig "$temporary" get deployment/car-rental-server -o name
        mv -f -- "$temporary" "$HOME/.kube/riot-cicd"
    '
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
} finally {
    Remove-Variable token,config -ErrorAction SilentlyContinue
}
