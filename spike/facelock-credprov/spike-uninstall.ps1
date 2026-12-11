# Removes the Face Lock spike completely. Works from Safe Mode too.
# Run as administrator.

$ErrorActionPreference = "Continue"

$clsid  = "{7C1B9D2E-5F4A-4C3B-9E1D-2A6B8C0D4F71}"
$target = Join-Path $env:ProgramFiles "AppLock\FaceLock"
$data   = Join-Path $env:ProgramData "AppLock\FaceLock"

Write-Host "Stopping and deleting the service"
& sc.exe stop AppLockFaceUnlock | Out-Null
& sc.exe delete AppLockFaceUnlock | Out-Null

Write-Host "Removing the sign-in tile registration"
Remove-Item -Path "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Authentication\Credential Providers\$clsid" -Recurse -Force -ErrorAction SilentlyContinue

Write-Host "Removing the COM registration"
Remove-Item -Path "HKLM:\SOFTWARE\Classes\CLSID\$clsid" -Recurse -Force -ErrorAction SilentlyContinue

Write-Host "Removing the test data (grant file, flags, logs)"
Remove-Item -Path $data -Recurse -Force -ErrorAction SilentlyContinue

Write-Host "Removing the files"
Remove-Item -Path $target -Recurse -Force -ErrorAction SilentlyContinue

Write-Host "Removing the shared state files (face names, test results)"
Remove-Item -Path "C:\Users\Public\AppLock" -Recurse -Force -ErrorAction SilentlyContinue

Write-Host "Done. Sign out or lock and unlock once to confirm the tile is gone and the password works."
