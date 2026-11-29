$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path $PSScriptRoot -Parent
$version = '5.5.4'
$checksum = '46ED236E65DAB7FA7AAC2F85BBB9B89181FFF710C483501C4AE687247BDE80A9'
$cache = Join-Path $projectRoot '.tools\adguard'
$payload = Join-Path $projectRoot "src\DouTube\Extensions\AdGuard\$version"
New-Item -ItemType Directory -Path $cache -Force | Out-Null
$archive = Join-Path $cache "adguard-edge-mv3-v$version.zip"
if (!(Test-Path -LiteralPath $archive)) {
    Invoke-WebRequest -Uri "https://github.com/AdguardTeam/AdguardBrowserExtension/releases/download/v$version/edge-mv3.zip" -OutFile $archive
}
if ((Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash -ne $checksum) {
    throw 'AdGuard archive checksum does not match the pinned official release.'
}
if (!(Test-Path -LiteralPath $payload)) {
    Expand-Archive -LiteralPath $archive -DestinationPath $payload
}
$manifest = Get-Content -LiteralPath (Join-Path $payload 'manifest.json') -Raw | ConvertFrom-Json
if ($manifest.manifest_version -ne 3 -or $manifest.version -ne '5.5.4.55') {
    throw 'Unexpected AdGuard manifest.'
}
Write-Output "Official AdGuard Edge MV3 $($manifest.version) is ready."
