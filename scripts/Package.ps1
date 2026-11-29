param([switch]$SkipBuild)
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path $PSScriptRoot -Parent
if (!$SkipBuild) { & (Join-Path $PSScriptRoot 'Build.ps1') -Folder }
$appDirectory = Join-Path $projectRoot 'artifacts\app'
if (!(Test-Path -LiteralPath (Join-Path $appDirectory 'DouTube.exe'))) { throw 'Build the application first.' }
$toolsRoot = Join-Path $projectRoot '.tools\nuget\microsoft.windows.sdk.buildtools'
$makeappx = Get-ChildItem -LiteralPath $toolsRoot -Filter makeappx.exe -Recurse | Where-Object { $_.FullName -match '\\x64\\' } | Sort-Object FullName -Descending | Select-Object -First 1
$signtool = Get-ChildItem -LiteralPath $toolsRoot -Filter signtool.exe -Recurse | Where-Object { $_.FullName -match '\\x64\\' } | Sort-Object FullName -Descending | Select-Object -First 1
if (!$makeappx -or !$signtool) { throw 'Windows SDK packaging tools not found. Run Build.ps1 first.' }
$distribution = Join-Path $projectRoot 'artifacts\dist'
New-Item -ItemType Directory -Force -Path $distribution | Out-Null
$manifestPath = Join-Path $appDirectory 'AppxManifest.xml'
Copy-Item -LiteralPath (Join-Path $projectRoot 'packaging\AppxManifest.xml') -Destination $manifestPath -Force
$packagePath = Join-Path $distribution 'DouTube_0.2.0_x64.msix'
$packLog = Join-Path $distribution 'makeappx.log'
& $makeappx.FullName pack /d $appDirectory /p $packagePath /o *> $packLog
if ($LASTEXITCODE -ne 0) { Get-Content -LiteralPath $packLog -Tail 30; throw 'MSIX packaging failed.' }

# Generate a local development signer without modifying Windows certificate stores.
$rsa = [System.Security.Cryptography.RSA]::Create(2048)
$request = [System.Security.Cryptography.X509Certificates.CertificateRequest]::new(
    'CN=YouTubeDesktop Development', $rsa,
    [System.Security.Cryptography.HashAlgorithmName]::SHA256,
    [System.Security.Cryptography.RSASignaturePadding]::Pkcs1)
$request.CertificateExtensions.Add([System.Security.Cryptography.X509Certificates.X509BasicConstraintsExtension]::new($false,$false,0,$true))
$request.CertificateExtensions.Add([System.Security.Cryptography.X509Certificates.X509KeyUsageExtension]::new([System.Security.Cryptography.X509Certificates.X509KeyUsageFlags]::DigitalSignature,$true))
$purposes = [System.Security.Cryptography.OidCollection]::new()
$purposes.Add([System.Security.Cryptography.Oid]::new('1.3.6.1.5.5.7.3.3')) | Out-Null
$request.CertificateExtensions.Add([System.Security.Cryptography.X509Certificates.X509EnhancedKeyUsageExtension]::new($purposes,$true))
$certificate = $request.CreateSelfSigned([DateTimeOffset]::UtcNow.AddDays(-1),[DateTimeOffset]::UtcNow.AddYears(1))
$certificatePath = Join-Path $distribution 'DouTube.Development.cer'
[System.IO.File]::WriteAllBytes($certificatePath,$certificate.Export([System.Security.Cryptography.X509Certificates.X509ContentType]::Cert))
$privateKeyPath = Join-Path $distribution ('signing-' + [Guid]::NewGuid().ToString('N') + '.pfx')
$password = [Convert]::ToBase64String([System.Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
try {
    [System.IO.File]::WriteAllBytes($privateKeyPath,$certificate.Export([System.Security.Cryptography.X509Certificates.X509ContentType]::Pfx,$password))
    & $signtool.FullName sign /fd SHA256 /f $privateKeyPath /p $password $packagePath
    if ($LASTEXITCODE -ne 0) { throw 'MSIX signing failed.' }
}
finally {
    if (Test-Path -LiteralPath $privateKeyPath) { Remove-Item -LiteralPath $privateKeyPath -Force }
    $certificate.Dispose()
    $rsa.Dispose()
}
Write-Output ('Signed MSIX: ' + $packagePath)
Write-Output ('Development certificate: ' + $certificatePath)
Write-Output 'The certificate has NOT been installed into Windows. The portable EXE can run without trusting it.'
