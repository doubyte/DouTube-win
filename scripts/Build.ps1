param([switch]$Run, [switch]$Folder)
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path $PSScriptRoot -Parent
$adGuardDir = Join-Path $projectRoot 'src\DouTube\Extensions\AdGuard\5.5.4'
if (!(Test-Path -LiteralPath (Join-Path $adGuardDir 'manifest.json'))) {
    & (Join-Path $PSScriptRoot 'Prepare-AdGuard.ps1')
}
$localDotnet = Join-Path $projectRoot '.tools\dotnet\dotnet.exe'
$dotnet = if (Test-Path -LiteralPath $localDotnet) { $localDotnet } else { (Get-Command dotnet -ErrorAction Stop).Source }
$env:DOTNET_CLI_HOME = Join-Path $projectRoot '.tools\cli'
$env:NUGET_PACKAGES = Join-Path $projectRoot '.tools\nuget'
$env:NUGET_HTTP_CACHE_PATH = Join-Path $projectRoot '.tools\http-cache'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'
$outputPath = Join-Path $projectRoot $(if ($Folder) { 'artifacts\app' } else { 'artifacts\portable' })
$singleFile = if ($Folder) { 'false' } else { 'true' }
$shortSha = ''
$gitCmd = Get-Command git -ErrorAction SilentlyContinue
if ($gitCmd) {
    $shaOut = & $gitCmd.Source -C $projectRoot rev-parse --short=7 HEAD 2>$null
    if ($LASTEXITCODE -eq 0 -and $shaOut) { $shortSha = $shaOut.Trim() }
}
Push-Location $projectRoot
try {
    $publishArgs = @('publish', '.\src\DouTube\DouTube.csproj', '-c', 'Release', '-p:Platform=x64', "-p:PublishSingleFile=$singleFile", '-o', $outputPath, '--nologo')
    if ($shortSha) { $publishArgs += "-p:SourceRevisionId=$shortSha" }
    & $dotnet @publishArgs
    if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }
    if ($Folder -and !(Test-Path -LiteralPath (Join-Path $outputPath 'DouTube.pri'))) {
        throw 'WinUI resource index missing from publish output.'
    }
    if (!$Folder -and @(Get-ChildItem -LiteralPath $outputPath -Force).Count -ne 1) {
        throw 'Single-file publish produced unexpected loose files. Inspect the portable output.'
    }
    Write-Output ('Application: ' + (Join-Path $outputPath 'DouTube.exe'))
    if ($Run) { Start-Process -FilePath (Join-Path $outputPath 'DouTube.exe') -WorkingDirectory $outputPath }
}
finally { Pop-Location }
