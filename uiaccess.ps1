param([switch]$Uninstall)

# Installs / removes the UIAccess build of MouseGhost.
# UIAccess needs: (1) an exe signed with a certificate trusted on THIS PC, (2) the exe in a secure folder like Program Files.
# This script creates a local self-signed code-signing certificate (private key NOT exportable), trusts it on this PC,
# copies publish-uiaccess\ to C:\Program Files\MouseGhost and signs the exe there.

$ErrorActionPreference = 'Stop'
$subject = 'CN=MouseGhost Local UIAccess'
$destDir = Join-Path $env:ProgramFiles 'MouseGhost'
$srcDir  = Join-Path $PSScriptRoot 'publish-uiaccess'

function Stop-App {
    Get-Process -Name MouseGhost -ErrorAction SilentlyContinue | ForEach-Object { try { [void]$_.CloseMainWindow() } catch { } }
    Start-Sleep -Milliseconds 700
    Get-Process -Name MouseGhost -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
    Start-Sleep -Milliseconds 300
}

try {
    if ($Uninstall) {
        Stop-App
        foreach ($store in 'My', 'Root', 'TrustedPublisher') {
            Get-ChildItem "Cert:\LocalMachine\$store" | Where-Object { $_.Subject -eq $subject } | Remove-Item -Force
        }
        if (Test-Path $destDir) { Remove-Item $destDir -Recurse -Force }
        Write-Host 'Removed the certificate and C:\Program Files\MouseGhost.' -ForegroundColor Green
        Write-Host 'If "Start with Windows" was enabled from the UIAccess copy, turn it off/on again from the tray menu of your normal build.'
        return
    }

    $exe = Join-Path $srcDir 'MouseGhost.exe'
    if (-not (Test-Path $exe)) { throw "publish-uiaccess\MouseGhost.exe was not found. Run build-uiaccess.bat first." }

    # 1) certificate (reuse if it already exists)
    $cert = Get-ChildItem Cert:\LocalMachine\My | Where-Object { $_.Subject -eq $subject -and $_.NotAfter -gt (Get-Date).AddDays(30) } | Select-Object -First 1
    if (-not $cert) {
        Write-Host 'Creating local code-signing certificate...'
        $cert = New-SelfSignedCertificate -Type CodeSigningCert -Subject $subject -KeyExportPolicy NonExportable `
            -KeyUsage DigitalSignature -HashAlgorithm SHA256 -KeyLength 2048 `
            -CertStoreLocation Cert:\LocalMachine\My -NotAfter (Get-Date).AddYears(10)
    }

    # 2) trust it on this PC
    $cer = Join-Path $env:TEMP 'MouseGhostLocalUIAccess.cer'
    [void](Export-Certificate -Cert $cert -FilePath $cer)
    [void](Import-Certificate -FilePath $cer -CertStoreLocation Cert:\LocalMachine\Root)
    [void](Import-Certificate -FilePath $cer -CertStoreLocation Cert:\LocalMachine\TrustedPublisher)
    Remove-Item $cer -Force -ErrorAction SilentlyContinue

    # 3) install into a secure folder
    Stop-App
    New-Item -ItemType Directory -Path $destDir -Force | Out-Null
    Copy-Item (Join-Path $srcDir '*') $destDir -Recurse -Force

    # 4) sign
    $target = Join-Path $destDir 'MouseGhost.exe'
    [void](Set-AuthenticodeSignature -FilePath $target -Certificate $cert -HashAlgorithm SHA256)
    $status = (Get-AuthenticodeSignature -FilePath $target).Status
    if ($status -ne 'Valid') { throw "The exe was signed but Windows reports the signature as '$status'." }

    Write-Host ''
    Write-Host 'Done. Run:  C:\Program Files\MouseGhost\MouseGhost.exe' -ForegroundColor Green
    Write-Host 'If you use "Start with Windows", toggle it once from the tray menu of THIS copy so it points to the new path.'
}
catch {
    Write-Host ''
    Write-Host ('ERROR: ' + $_) -ForegroundColor Red
    exit 1
}
