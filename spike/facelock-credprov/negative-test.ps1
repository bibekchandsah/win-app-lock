# Runs the two missing negative tests for Face Lock matching.
# No admin needed. Run from PowerShell:  .\negative-test.ps1

$ErrorActionPreference = "Stop"
$root  = $PSScriptRoot
$probe = Join-Path $root "AppLock.FaceSpikeProbe\x64\Release\AppLock.FaceSpikeProbe.exe"
$match = Join-Path $root "AppLock.FaceSpikeMatch\bin\x64\Release\net8.0-windows10.0.19041.0\win-x64\AppLock.FaceSpikeMatch.exe"
$model = "D:\programming exercise\winUI\win app lock\src\AppLock\bin\x64\Release\net8.0-windows10.0.19041.0\Assets\Models\FaceLock\face_recognition_sface_2021dec.onnx"
$work  = Join-Path $env:TEMP "facespike-negative"
$frame = "C:\Users\Public\facespike-frame.nv12"

New-Item -ItemType Directory -Force -Path $work | Out-Null

function Capture([string]$name) {
    & $probe | Out-Null
    Copy-Item $frame (Join-Path $work "$name.nv12") -Force
}

function Compare([string]$name) {
    $out = & $match $model --compare (Join-Path $work "$name.nv12") (Join-Path $work "enroll.json") --threshold 0.80
    $out | Where-Object { $_ -match "frame:|score=|VERDICT|RESULT" } | ForEach-Object { Write-Host "  $_" }
}

Write-Host "Step 1: look at the camera. Capturing your face in 3 seconds..."
Start-Sleep -Seconds 3
Capture "own1"; Start-Sleep -Seconds 2; Capture "own2"
& $match $model --enroll (Join-Path $work "enroll.json") (Join-Path $work "own1.nv12") (Join-Path $work "own2.nv12") |
    Where-Object { $_ -match "face|enrolled|RESULT" } | ForEach-Object { Write-Host "  $_" }

Write-Host ""
Write-Host "Step 2: ask ANOTHER person to look at the camera, then press Enter."
Read-Host | Out-Null
Capture "other1"; Start-Sleep -Seconds 2; Capture "other2"
Write-Host "  other person:"
Compare "other1"
Compare "other2"

Write-Host ""
Write-Host "Step 3: hold a PHONE PHOTO of your own face to the camera, then press Enter."
Read-Host | Out-Null
Capture "photo1"; Start-Sleep -Seconds 2; Capture "photo2"
Write-Host "  phone photo:"
Compare "photo1"
Compare "photo2"

Write-Host ""
Write-Host "Frames and enrollment are in $work"
