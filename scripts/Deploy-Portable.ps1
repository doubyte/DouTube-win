param(
    [string]$Destination = (Join-Path $env:LOCALAPPDATA 'Programs\DouTube'),
    [switch]$Run
)
$ErrorActionPreference = 'Stop'
$projectRoot = [IO.Path]::GetFullPath((Split-Path $PSScriptRoot -Parent))
$source = Join-Path $projectRoot 'artifacts\portable\DouTube.exe'
if (!(Test-Path -LiteralPath $source)) { throw 'Build the single-file application first (.\scripts\Build.ps1).' }
$targetDir = [IO.Path]::GetFullPath($Destination)
New-Item -ItemType Directory -Path $targetDir -Force | Out-Null
$installedExe = Join-Path $targetDir 'DouTube.exe'
foreach ($process in Get-Process -Name DouTube -ErrorAction SilentlyContinue) {
    if ($process.Path -eq $installedExe) {
        $null = $process.CloseMainWindow()
        if (!$process.WaitForExit(5000)) { $process | Stop-Process -Force }
    }
}
Start-Sleep -Milliseconds 300
Copy-Item -LiteralPath $source -Destination $installedExe -Force
$sourceHash = (Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash
if ((Get-FileHash -LiteralPath $installedExe -Algorithm SHA256).Hash -ne $sourceHash) {
    throw 'Deployed EXE checksum mismatch.'
}
Write-Output ('Single EXE deployed: ' + $installedExe)
if ($Run) {
    Remove-Item Env:DOUTUBE_DATA_ROOT -ErrorAction SilentlyContinue
    Start-Process -FilePath $installedExe -WorkingDirectory $targetDir
}
