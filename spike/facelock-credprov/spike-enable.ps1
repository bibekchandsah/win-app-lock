# Registers the Face Lock spike tile and COM class again after spike-disable.ps1.
# Run as administrator.

$ErrorActionPreference = "Stop"
$clsid  = "{7C1B9D2E-5F4A-4C3B-9E1D-2A6B8C0D4F71}"
$target = Join-Path $env:ProgramFiles "AppLock\FaceSpike"
$dll    = Join-Path $target "AppLock.FaceSpikeProvider.dll"

if (-not ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw "Run this script as administrator."
}
if (-not (Test-Path $dll)) { throw "Provider is not installed: $dll" }

$inproc = "HKLM:\SOFTWARE\Classes\CLSID\$clsid\InprocServer32"
New-Item -Path $inproc -Force | Out-Null
Set-ItemProperty -Path "HKLM:\SOFTWARE\Classes\CLSID\$clsid" -Name "(Default)" -Value "AppLock Face Lock spike provider"
Set-ItemProperty -Path $inproc -Name "(Default)" -Value $dll
Set-ItemProperty -Path $inproc -Name "ThreadingModel" -Value "Apartment"

$cpKey = "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Authentication\Credential Providers\$clsid"
New-Item -Path $cpKey -Force | Out-Null
Set-ItemProperty -Path $cpKey -Name "(Default)" -Value "AppLock Face Lock spike"

Write-Host "The Face Lock spike tile is registered again. Lock the PC to see it."
