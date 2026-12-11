# Enrolls the face for the Face Lock spike.
# Run it from PowerShell:  .\enroll-face.ps1   (it asks for administrator rights)

$ErrorActionPreference = "Stop"
$root  = $PSScriptRoot
$dir   = Join-Path $env:ProgramFiles "AppLock\FaceSpike"
$data  = "C:\ProgramData\AppLock\FaceSpike"
$work  = Join-Path $env:TEMP "facespike-enroll"
$probe = Join-Path $root "AppLock.FaceSpikeProbe\x64\Release\AppLock.FaceSpikeProbe.exe"
$match = Join-Path $dir "match\AppLock.FaceSpikeMatch.exe"
$model = Join-Path $dir "match\face_recognition_sface_2021dec.onnx"
$frame = "C:\Users\Public\facespike-frame.nv12"

if (-not ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Write-Host "Administrator rights are required. Accept the Windows prompt."
    Start-Process powershell.exe -Verb runas -ArgumentList "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", "`"$PSCommandPath`""
    return
}

Write-Host ""
Write-Host "Face Lock spike - register your face"
Write-Host ""
Write-Host "1. Look straight at the camera."
Write-Host "2. Keep your face in the middle of the picture."
Write-Host "3. Do not cover the camera."
Write-Host ""
Write-Host "The camera is busy while the test service runs, so this stops it for a moment."
Read-Host "Press Enter when you are ready"

& sc.exe stop AppLockFaceSpike | Out-Null
Start-Sleep -Seconds 3
New-Item -ItemType Directory -Force -Path $work | Out-Null
Remove-Item "$work\*.nv12" -ErrorAction SilentlyContinue

$frames = @()
for ($i = 1; $i -le 4; $i++) {
    if (-not (Test-Path $probe)) { Write-Host "Missing probe: $probe"; break }
    Remove-Item $frame -ErrorAction SilentlyContinue
    & $probe | Out-Null
    Start-Sleep -Milliseconds 400
    if (Test-Path $frame) {
        $path = Join-Path $work "f$i.nv12"
        Copy-Item $frame $path -Force
        $frames += $path
        Write-Host ("picture {0} taken" -f $i)
    }
    else {
        Write-Host ("picture {0} failed - is the camera in use by another app?" -f $i)
    }
    Start-Sleep -Seconds 2
}

if ($frames.Count -eq 0) {
    Write-Host ""
    Write-Host "No picture was taken. Close apps that use the camera, then run this again."
    Read-Host "Press Enter to close"
    return
}

Write-Host ""
Write-Host "Checking the pictures and building the face file..."
$log = Join-Path $data "enroll.log"
"=== $(Get-Date -Format o) frames: $($frames -join ', ') ===" | Out-File -FilePath $log -Encoding UTF8 -Append
if (-not (Test-Path $match)) { Write-Host "Missing $match"; Read-Host "Press Enter to close"; return }
if (-not (Test-Path $model)) { Write-Host "Missing $model"; Read-Host "Press Enter to close"; return }
$output = & $match $model --enroll (Join-Path $data "enroll.json") @frames 2>&1
$output | Out-File -FilePath $log -Encoding UTF8 -Append
$output | Where-Object { "$_" -match "face |enrolled|RESULT|skipped|no face" } | ForEach-Object { Write-Host ("  " + $_) }
Write-Host ("  log: " + $log)

if (($output | Out-String) -match "RESULT enroll done") {
    Remove-Item (Join-Path $data "attempts.json") -ErrorAction SilentlyContinue
    Set-Content (Join-Path $data "armed.flag") "armed" -Encoding ASCII
    Write-Host ""
    Write-Host "Your face is registered. The tile is ready."
    Write-Host "Lock the PC (Win+L) and click the Face Lock spike tile."
}
else {
    Write-Host ""
    Write-Host "The face was not registered. Look straight at the camera, in good light, and run this again."
}

& sc.exe start AppLockFaceSpike | Out-Null
Read-Host "Press Enter to close"
