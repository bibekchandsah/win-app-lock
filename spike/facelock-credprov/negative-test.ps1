# Negative tests for Face Lock matching and liveness, against the installed spike files.
# No administrator rights are needed. Run from PowerShell:  .\negative-test.ps1
# Steps 1 and 2 run alone; steps 3 and 4 need another person and a phone photo.

$ErrorActionPreference = "Continue"
$dir   = Join-Path $env:ProgramFiles "AppLock\FaceSpike"
$probe = Join-Path $dir "AppLock.FaceSpikeProbe.exe"
$match = Join-Path $dir "match\AppLock.FaceSpikeMatch.exe"
$model = Join-Path $dir "match\face_recognition_sface_2021dec.onnx"
$work  = Join-Path $env:TEMP "facespike-negative"
$store = Join-Path $work "faces.json"

New-Item -ItemType Directory -Force -Path $work | Out-Null
Remove-Item $store -Force -ErrorAction SilentlyContinue

function Capture([string]$name) {
    $path = Join-Path $work "$name.nv12"
    Remove-Item $path -Force -ErrorAction SilentlyContinue
    & $probe $path | Out-Null
    Start-Sleep -Milliseconds 300
    if (-not (Test-Path $path)) { Write-Host ("  picture {0} failed: the camera did not answer" -f $name) }
    return $path
}

function Match([string]$name) {
    $out = & $match $model --match (Join-Path $work "$name.nv12") $store --threshold 0.80 2>&1
    $score = ($out | Where-Object { $_ -match "best=" }) -join ""
    $verdict = ($out | Where-Object { $_ -match "VERDICT|REASON" }) -join " / "
    Write-Host ("  {0}: {1} {2}" -f $name, $score.Trim(), $verdict.Trim())
}

Write-Host "Step 1: look at the camera. Three pictures, about 2 s apart..."
Start-Sleep -Seconds 3
$own1 = Capture "own1"; Start-Sleep -Seconds 2
$own2 = Capture "own2"; Start-Sleep -Seconds 2
$own3 = Capture "own3"

& $match $model --add $store "Me" $own1 $own2 2>&1 | Where-Object { $_ -match "ADDED|RESULT" } | ForEach-Object { Write-Host "  $_" }

Write-Host "  My own face (must pass):"
Match "own3"

Write-Host "  My own face moved between pictures (must pass):"
& $match $model --move $own1 $own2 2>&1 | Where-Object { $_ -match "move=|VERDICT" } | ForEach-Object { Write-Host "  $_" }

Copy-Item $own1 (Join-Path $work "copy.nv12") -Force
Write-Host "  A copied still picture (must be refused):"
& $match $model --move $own1 (Join-Path $work "copy.nv12") 2>&1 | Where-Object { $_ -match "move=|VERDICT|REASON" } | ForEach-Object { Write-Host "  $_" }

Write-Host "Step 2: hidden camera check passed if the copied picture says still."

# The checks below are optional: press Enter to run them, or close the window.
Write-Host ""
Write-Host "Step 3: ask ANOTHER person to look at the camera, then press Enter (or close this window)."
if ($null -eq (Read-Host)) { return }

$other1 = Capture "other1"; Start-Sleep -Seconds 2
$other2 = Capture "other2"
Write-Host "  Another person (must fail):"
Match "other1"
Match "other2"
& $match $model --move $other1 $other2 2>&1 | Where-Object { $_ -match "move=|VERDICT" } | ForEach-Object { Write-Host "  $_" }

Write-Host ""
Write-Host "Step 4: hold a PHONE PHOTO of your own face to the camera, then press Enter."
if ($null -eq (Read-Host)) { return }
$photo1 = Capture "photo1"; Start-Sleep -Seconds 2
$photo2 = Capture "photo2"
Write-Host "  Phone photo (must fail the movement check if the phone does not move):"
Match "photo1"
& $match $model --move $photo1 $photo2 2>&1 | Where-Object { $_ -match "move=|VERDICT|REASON" } | ForEach-Object { Write-Host "  $_" }

Write-Host ""
Write-Host "Pictures are in $work"
Write-Host "Expected: own face pass, another person fail, still picture fail, phone photo fail the movement check."
