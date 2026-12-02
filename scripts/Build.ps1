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
function Get-BuildCode([string]$RepoRoot) {
    $gitCmd = Get-Command git -ErrorAction SilentlyContinue
    if (-not $gitCmd) {
        $fallbackGit = 'C:\Program Files\Git\cmd\git.exe'
        if (Test-Path -LiteralPath $fallbackGit) { $gitExe = $fallbackGit } else { return '' }
    } else {
        $gitExe = $gitCmd.Source
    }
    $count = (& $gitExe -C $RepoRoot rev-list --count HEAD 2>$null)
    $head  = (& $gitExe -C $RepoRoot rev-parse HEAD 2>$null)
    if ($LASTEXITCODE -ne 0 -or -not $count -or -not $head) { return '' }
    $status = (& $gitExe -C $RepoRoot status --porcelain --untracked-files=no 2>$null) -join "`n"
    $diff   = if ($status) { (& $gitExe -C $RepoRoot diff HEAD 2>$null) -join "`n" } else { '' }
    $payload = "$($count.Trim())|$($head.Trim())|$status|$diff"
    $hasher = [System.Security.Cryptography.SHA256]::Create()
    try { $sha = $hasher.ComputeHash([System.Text.Encoding]::UTF8.GetBytes($payload)) }
    finally { $hasher.Dispose() }
    $value = [uint64]([BitConverter]::ToUInt64($sha, 0) % [uint64]2176782336) # 36^6
    $alphabet = '0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ'
    $chars = New-Object char[] 6
    for ($i = 5; $i -ge 0; $i--) {
        $chars[$i] = $alphabet[[int]($value % [uint64]36)]
        $value = [uint64][Math]::Floor($value / 36.0)
    }
    return (-join $chars)
}

$buildCode = Get-BuildCode $projectRoot
Push-Location $projectRoot
try {
    $publishArgs = @('publish', '.\src\DouTube\DouTube.csproj', '-c', 'Release', '-p:Platform=x64', "-p:PublishSingleFile=$singleFile", '-o', $outputPath, '--nologo')
    if ($buildCode) { $publishArgs += "-p:BuildStamp=$buildCode" }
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
