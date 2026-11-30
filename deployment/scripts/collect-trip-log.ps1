# CR-082: collects the CONTAINER logs of the last hours after an RCS test trip, so that they can be sent with the log file exported on the page "RCS test trips".
# Read only: nothing is changed, restarted or sent anywhere. Known secrets are masked. The result holds internal addresses: send it to the project team only.
# Usage: .\collect-trip-log.ps1               (last 24 hours)
#        .\collect-trip-log.ps1 -Hours 4
param([ValidateRange(1, 168)][int]$Hours = 24)
. (Join-Path $PSScriptRoot '_common.ps1')
Start-WcsRun 'collect-trip-log.ps1'

Write-Step 'Checking prerequisites'
Assert-Docker
$null = Assert-EnvFile

Write-Step 'Collecting container logs'
$stamp = (Get-Date).ToString('yyyyMMdd-HHmmss')
Initialize-WcsLog
$root = if ($script:LogReady) { $script:LogDir } else { $env:TEMP }
$folder = Join-Path $root "trip-log-$stamp"
New-Item -ItemType Directory -Force -Path $folder | Out-Null
$compose = @('compose', '--project-directory', $script:DeployDir, '-f', (Join-Path $script:DeployDir 'docker-compose.yml'), '--env-file', $script:EnvFile, '-p', $script:Project)
function Save-Output([string]$Name, [string[]]$Arguments) {
    $prev = $ErrorActionPreference; $ErrorActionPreference = 'Continue'
    try { $lines = & docker @compose @Arguments 2>&1 | ForEach-Object { Hide-Secrets ("$_") } } finally { $ErrorActionPreference = $prev }
    [System.IO.File]::WriteAllText((Join-Path $folder $Name), (@($lines) -join "`r`n"), $script:Utf8NoBom)
    Write-Host ("   {0}: {1} lines" -f $Name, @($lines).Count)
}
Save-Output 'containers.txt' @('ps')
Save-Output 'backend.log' @('logs', '--no-color', '--timestamps', '--since', "$($Hours)h", 'backend')
# the web server log shows every call of the RCS as it arrived: source address, path and status (also a wrong path that never reaches the backend)
Save-Output 'frontend-nginx.log' @('logs', '--no-color', '--timestamps', '--since', "$($Hours)h", 'frontend')

$zip = "$folder.zip"
Compress-Archive -Path (Join-Path $folder '*') -DestinationPath $zip -Force
Write-Ok "Saved: $zip"
Write-Host 'Send this file together with the JSON file exported on the page "RCS test trips".'
Complete-WcsRun 0
exit 0
