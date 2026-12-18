param([Parameter(Mandatory)][ValidateSet('dev','test')][string]$Action, [switch]$Probe)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
Set-Location $PSScriptRoot
if ($Action -eq 'test') {
    docker run --rm -v "${PSScriptRoot}:/src:ro" mcr.microsoft.com/dotnet/sdk:10.0.300 sh -ec 'cp -R /src /tmp/check && cd /tmp/check && dotnet restore tests/ServiceDesk.Domain.Tests --locked-mode && dotnet test tests/ServiceDesk.Domain.Tests --no-restore'
    return
}

$project = 'sd-' + [guid]::NewGuid().ToString('N')
$env:SD_LOCAL_DB = [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
$env:SD_LOCAL_JWT = [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
$env:SD_LOCAL_OTP = [Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
try {
    docker compose -p $project -f local.yaml up --build -d
    foreach ($attempt in 1..60) {
        try {
            Invoke-RestMethod http://127.0.0.1:5000/health/ready -TimeoutSec 2 | Out-Null
            Write-Host 'API ready http://127.0.0.1:5000'
            if ($Probe) { return }
            docker compose -p $project -f local.yaml wait api
            return
        } catch [Microsoft.PowerShell.Commands.HttpResponseException], [System.Net.Http.HttpRequestException], [System.Threading.Tasks.TaskCanceledException] {
            Start-Sleep 1
        }
    }
    throw 'API chưa sẵn sàng'
} finally {
    docker compose -p $project -f local.yaml down -v
}
