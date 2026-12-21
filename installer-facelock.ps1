# Installs or removes the Face Lock files for AppLock.
# Called by the AppLock setup. It asks for administrator rights itself.
#
#   -Payload <dir>   folder with the Face Lock files (default: .\payload next to this script)
#   -Uninstall       stop the service and remove every Face Lock file and setting

param(
    [string]$Payload,
    [switch]$Uninstall
)

$ErrorActionPreference = "Stop"

$clsid  = "{7C1B9D2E-5F4A-4C3B-9E1D-2A6B8C0D4F71}"
$dir    = Join-Path $env:ProgramFiles "AppLock\FaceLock"
$data   = Join-Path $env:ProgramData "AppLock\FaceLock"
$public = "C:\Users\Public\AppLock"
$service = "AppLockFaceUnlock"

if (-not $Payload) { $Payload = Join-Path $PSScriptRoot "payload" }

$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) {
    $argLine = "-NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`" -Payload `"$Payload`""
    if ($Uninstall) { $argLine += " -Uninstall" }
    $child = Start-Process powershell.exe -Verb RunAs -ArgumentList $argLine -Wait -PassThru
    exit $child.ExitCode
}

function Stop-FaceService {
    & sc.exe query $service 2>$null | Out-Null
    if ($LASTEXITCODE -eq 0) {
        & sc.exe stop $service 2>$null | Out-Null
        Start-Sleep -Seconds 3
    }
}

function Remove-Tile {
    Remove-Item -Path "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Authentication\Credential Providers\$clsid" -Recurse -Force -ErrorAction SilentlyContinue
    Remove-Item -Path "HKLM:\SOFTWARE\Classes\CLSID\$clsid" -Recurse -Force -ErrorAction SilentlyContinue
}

if ($Uninstall) {
    Write-Host "Removing Face Unlock"
    Stop-FaceService
    & sc.exe delete $service 2>$null | Out-Null
    Remove-Tile
    Remove-Item -Path $dir -Recurse -Force -ErrorAction SilentlyContinue
    Remove-Item -Path $data -Recurse -Force -ErrorAction SilentlyContinue
    Remove-Item -Path $public -Recurse -Force -ErrorAction SilentlyContinue
    Write-Host "Face Unlock removed. The password always works."
    exit 0
}

if (-not (Test-Path (Join-Path $Payload "AppLock.FaceSpikeProvider.dll"))) {
    Write-Host "Face Unlock files are missing: $Payload"
    exit 1
}

Write-Host "Installing Face Unlock to $dir"
Stop-FaceService

New-Item -ItemType Directory -Force -Path $dir | Out-Null
Get-ChildItem $Payload -File |
    Where-Object { $_.Extension -in ".exe", ".dll", ".json" } |
    Copy-Item -Destination $dir -Force

New-Item -ItemType Directory -Force -Path (Join-Path $dir "match") | Out-Null
Get-ChildItem (Join-Path $Payload "match") -File -ErrorAction SilentlyContinue |
    Where-Object { $_.Extension -in ".exe", ".dll", ".json", ".onnx" } |
    Copy-Item -Destination (Join-Path $dir "match") -Force

# The lock screen (SYSTEM) and the settings app must read the files.
& icacls.exe $dir /grant "*S-1-5-18:(OI)(CI)RX" /T /Q | Out-Null
& icacls.exe $dir /grant "*S-1-5-32-545:(OI)(CI)RX" /T /Q | Out-Null

New-Item -ItemType Directory -Force -Path $data | Out-Null
$policy = Join-Path $data "policy.json"
if (-not (Test-Path $policy)) {
    Set-Content $policy '{"failuresBeforeTileDisabled":10,"matchThreshold":0.75,"failuresBeforeCooldown":5,"cooldownSeconds":15}' -Encoding ASCII
}
Set-Content (Join-Path $data "armed.flag") "armed" -Encoding ASCII

& sc.exe query $service 2>$null | Out-Null
if ($LASTEXITCODE -ne 0) {
    $binPath = '"' + (Join-Path $dir "AppLock.FaceSpikeService.exe") + '"'
    & sc.exe create $service binPath= $binPath start= auto | Out-Null
    & sc.exe description $service "AppLock face sign-in at the Windows lock screen" | Out-Null
}
& sc.exe config $service start= auto | Out-Null
& sc.exe start $service | Out-Null
Start-Sleep -Seconds 4

$dll = Join-Path $dir "AppLock.FaceSpikeProvider.dll"
$inproc = "HKLM:\SOFTWARE\Classes\CLSID\$clsid\InprocServer32"
New-Item -Path $inproc -Force | Out-Null
Set-ItemProperty -Path "HKLM:\SOFTWARE\Classes\CLSID\$clsid" -Name "(Default)" -Value "AppLock Face Unlock provider"
Set-ItemProperty -Path $inproc -Name "(Default)" -Value $dll
Set-ItemProperty -Path $inproc -Name "ThreadingModel" -Value "Apartment"

$cpKey = "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Authentication\Credential Providers\$clsid"
New-Item -Path $cpKey -Force | Out-Null
    Set-ItemProperty -Path $cpKey -Name "(Default)" -Value "AppLock Face Unlock"
Remove-ItemProperty -Path $cpKey -Name "Disabled" -ErrorAction SilentlyContinue

& sc.exe query $service | Select-String "STATE" | ForEach-Object { Write-Host $_.Line.Trim() }
Write-Host "Face Unlock is installed. Turn it on in AppLock, Face Unlock page."
exit 0
