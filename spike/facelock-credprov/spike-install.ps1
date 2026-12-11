# Installs the Face Lock credential provider spike. Run in the VM only, as administrator.
# This registers a test sign-in tile and a test service. It is not part of the shipping app.

$ErrorActionPreference = "Stop"

if (-not ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw "Run this script as administrator."
}

$clsid  = "{7C1B9D2E-5F4A-4C3B-9E1D-2A6B8C0D4F71}"
$target = Join-Path $env:ProgramFiles "AppLock\FaceLock"
$data   = Join-Path $env:ProgramData "AppLock\FaceLock"

Write-Host "Installing to $target"
New-Item -ItemType Directory -Force -Path $target | Out-Null

$root = $PSScriptRoot
$serviceOut = "$root\AppLock.FaceSpikeService\bin\x64\Release\net8.0-windows\win-x64"
$files = @(
    @{ From = "$root\AppLock.FaceSpikeProvider\x64\Release\AppLock.FaceSpikeProvider.dll"; To = "AppLock.FaceSpikeProvider.dll" },
    @{ From = "$root\AppLock.FaceSpikeProbe\x64\Release\AppLock.FaceSpikeProbe.exe";          To = "AppLock.FaceSpikeProbe.exe" }
)

foreach ($file in $files) {
    if (-not (Test-Path $file.From)) { throw "Missing build output: $($file.From)" }
    Copy-Item $file.From (Join-Path $target $file.To) -Force
}

if (-not (Test-Path "$serviceOut\AppLock.FaceSpikeService.exe")) { throw "Missing service build: $serviceOut" }
Copy-Item "$serviceOut\*" $target -Force

Write-Host "Registering the COM class"
$inproc = "HKLM:\SOFTWARE\Classes\CLSID\$clsid\InprocServer32"
New-Item -Path $inproc -Force | Out-Null
Set-ItemProperty -Path "HKLM:\SOFTWARE\Classes\CLSID\$clsid" -Name "(Default)" -Value "AppLock Face Lock spike provider"
Set-ItemProperty -Path $inproc -Name "(Default)" -Value (Join-Path $target "AppLock.FaceSpikeProvider.dll")
Set-ItemProperty -Path $inproc -Name "ThreadingModel" -Value "Apartment"

Write-Host "Registering the sign-in tile"
$cpKey = "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Authentication\Credential Providers\$clsid"
New-Item -Path $cpKey -Force | Out-Null
Set-ItemProperty -Path $cpKey -Name "(Default)" -Value "AppLock Face Lock spike"

Write-Host "Creating the test service (manual start)"
New-Item -ItemType Directory -Force -Path $data | Out-Null
& icacls $data /inheritance:r /grant:r "SYSTEM:(OI)(CI)F" "Administrators:(OI)(CI)F" | Out-Null

& sc.exe query AppLockFaceUnlock 2>$null | Out-Null
if ($LASTEXITCODE -ne 0) {
    $binPath = '"' + (Join-Path $target "AppLock.FaceSpikeService.exe") + '"'
    & sc.exe create AppLockFaceUnlock binPath= $binPath start= demand | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "sc.exe create failed with error $LASTEXITCODE" }
    & sc.exe description AppLockFaceUnlock "AppLock Face Lock spike service (test only)" | Out-Null
}

Write-Host ""
Write-Host "Installed. Next steps:"
Write-Host "  1) Run spike-arm.ps1 -User <test user> to arm one attempt."
Write-Host "  2) Press Win+L. The 'Face Lock spike' tile must appear above the password tile."
Write-Host "  3) Type your password to sign in normally."
Write-Host "To undo everything, run spike-uninstall.ps1 (also works from Safe Mode)."
