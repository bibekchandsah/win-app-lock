# Arms one test attempt for the Face Lock spike. Run as administrator in the VM.
# Uses a throwaway local account only. The password is stored in plain text by design
# for this spike, in a SYSTEM/Administrators-only folder. Never use a real password.

param(
    [Parameter(Mandatory = $true)][string]$User
)

$ErrorActionPreference = "Stop"
$data = Join-Path $env:ProgramData "AppLock\FaceSpike"
New-Item -ItemType Directory -Force -Path $data | Out-Null

$password = Read-Host "Password for the throwaway account '$User'"
if ([string]::IsNullOrEmpty($password)) { throw "No password given." }

# The tile asks the service for these two lines, once.
Set-Content -Path (Join-Path $data "grant.txt") -Value @($User, $password) -Encoding UTF8
Set-Content -Path (Join-Path $data "armed.flag") -Value "armed" -Encoding ASCII

Write-Host "Armed one attempt for '$User'."
Write-Host "Start the service if it is not running: sc.exe start AppLockFaceSpike"
Write-Host "Then press Win+L."
