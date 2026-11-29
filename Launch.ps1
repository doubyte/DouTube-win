$ErrorActionPreference = 'Stop'
$app = Join-Path $PSScriptRoot 'artifacts\portable\DouTube.exe'
if (!(Test-Path -LiteralPath $app)) {
    & (Join-Path $PSScriptRoot 'scripts\Build.ps1')
}
Start-Process -FilePath $app -WorkingDirectory (Split-Path $app -Parent)
