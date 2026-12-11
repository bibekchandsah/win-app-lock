# Shows the Face Lock spike tile at the next lock and starts its service.
# Run as administrator, while signed in.

$ErrorActionPreference = "Continue"
$data = Join-Path $env:ProgramData "AppLock\FaceLock"

if (-not ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw "Run this script as administrator."
}

New-Item -ItemType Directory -Force -Path $data | Out-Null
Set-Content (Join-Path $data "armed.flag") "armed" -Encoding ASCII
Remove-Item (Join-Path $data "attempts.json"), (Join-Path $data "cooldown.json") -Force -ErrorAction SilentlyContinue

& sc.exe start AppLockFaceUnlock | Out-Null

Write-Host "The Face Lock spike tile is on. Lock the PC to see it."
Write-Host "run spike-off.ps1 to turn it off again."
