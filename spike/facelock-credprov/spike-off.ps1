# Hides the Face Lock spike tile and stops its service. Keeps all files.
# Run as administrator, while signed in.

$ErrorActionPreference = "Continue"
$data = Join-Path $env:ProgramData "AppLock\FaceLock"

if (-not ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw "Run this script as administrator."
}

& sc.exe stop AppLockFaceUnlock | Out-Null
Remove-Item (Join-Path $data "armed.flag") -Force -ErrorAction SilentlyContinue

Write-Host "The Face Lock spike tile is off. The password tile is not affected."
Write-Host "Run spike-on.ps1 to turn it on again."
