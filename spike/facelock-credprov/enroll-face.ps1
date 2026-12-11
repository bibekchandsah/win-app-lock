# Enrolls the face for the Face Lock spike.
# Run it from PowerShell:  .\enroll-face.ps1   (it asks for administrator rights)

$ErrorActionPreference = "Continue"
$root  = $PSScriptRoot
$dir   = Join-Path $env:ProgramFiles "AppLock\FaceLock"
$data  = "C:\ProgramData\AppLock\FaceLock"
$work  = Join-Path $env:TEMP "facespike-enroll"
$probe = Join-Path $root "AppLock.FaceSpikeProbe\x64\Release\AppLock.FaceSpikeProbe.exe"
$match = Join-Path $dir "match\AppLock.FaceSpikeMatch.exe"
$model = Join-Path $dir "match\face_recognition_sface_2021dec.onnx"
$frame = "C:\Users\Public\facespike-frame.nv12"
$log   = Join-Path $data "enroll.log"

if (-not ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Write-Host "Administrator rights are required. Accept the Windows prompt."
    Start-Process powershell.exe -Verb runas -ArgumentList "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", "`"$PSCommandPath`""
    return
}

function Write-Log([string]$text) {
    Write-Host $text
    try { $text | Out-File -FilePath $log -Encoding UTF8 -Append } catch { }
}

Write-Log ""
Write-Log "=== registration run $(Get-Date -Format o) ==="
Write-Log "1. Look straight at the camera. 2. Keep your face in the middle. 3. Do not cover the camera."
Write-Log "The camera is busy while the test service runs, so this stops it for a moment."
Read-Host "Press Enter when you are ready"

& sc.exe stop AppLockFaceUnlock | Out-Null
Start-Sleep -Seconds 3

try {
    if (-not (Test-Path $probe)) { Write-Log "Missing probe: $probe"; throw }
    if (-not (Test-Path $match)) { Write-Log "Missing match tool: $match"; throw }
    if (-not (Test-Path $model)) { Write-Log "Missing model: $model"; throw }

    New-Item -ItemType Directory -Force -Path $work | Out-Null
    Remove-Item "$work\*.nv12" -ErrorAction SilentlyContinue

    $frames = @()
    for ($i = 1; $i -le 4; $i++) {
        Remove-Item $frame -ErrorAction SilentlyContinue
        $probeText = & $probe 2>&1
        Start-Sleep -Milliseconds 400
        if (Test-Path $frame) {
            $path = Join-Path $work "f$i.nv12"
            Copy-Item $frame $path -Force
            $frames += $path
            Write-Log ("picture {0} taken" -f $i)
        }
        else {
            Write-Log ("picture {0} failed: {1}" -f $i, (($probeText | Out-String).Trim() -replace "`r?`n", " | "))
        }
        Start-Sleep -Seconds 2
    }

    if ($frames.Count -eq 0) {
        Write-Log "No picture was taken. Close apps that use the camera, then run this again."
        throw
    }

    Write-Log "Building the face file from $($frames.Count) picture(s)..."
    Read-Host "Press Enter to close"
    $output = & $match $model --enroll (Join-Path $data "enroll.json") @frames 2>&1
    $output | ForEach-Object { Write-Log ("  " + "$_") }

    if (($output | Out-String) -match "RESULT enroll done") {
        Remove-Item (Join-Path $data "attempts.json") -ErrorAction SilentlyContinue
        Set-Content (Join-Path $data "armed.flag") "armed" -Encoding ASCII
        Write-Log "Your face is registered. The tile is ready. Lock the PC (Win+L) and click the tile."
        Read-Host "Press Enter to close"
    }
    else {
        Write-Log "The face was not registered. Look straight at the camera in good light, then run this again."
        Read-Host "Press Enter to close"
    }
}
catch {
    Write-Log ("Registration stopped: " + $_.Exception.Message)
}
finally {
    # The tile cannot work while the service is stopped.
    & sc.exe start AppLockFaceUnlock | Out-Null
    Start-Sleep -Seconds 2
    $state = (& sc.exe query AppLockFaceUnlock | Out-String)
    Write-Log ("service after registration: " + (($state -split "`n" | Where-Object { $_ -match "STATE" }) -join "" ).Trim())
    Read-Host "Press Enter to close"
}
