# Unregisters the Face Lock spike tile and COM class. Keeps files, faces and the stored password.
# Run as administrator. spike-enable.ps1 registers it again.

$ErrorActionPreference = "Continue"
$clsid = "{7C1B9D2E-5F4A-4C3B-9E1D-2A6B8C0D4F71}"

if (-not ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw "Run this script as administrator."
}

& sc.exe stop AppLockFaceUnlock | Out-Null

Remove-Item "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Authentication\Credential Providers\$clsid" -Recurse -Force -ErrorAction SilentlyContinue
Remove-Item "HKLM:\SOFTWARE\Classes\CLSID\$clsid" -Recurse -Force -ErrorAction SilentlyContinue

Write-Host "The Face Lock spike tile is unregistered. The password tile is not affected."
Write-Host "Run spike-enable.ps1 to register it again."
