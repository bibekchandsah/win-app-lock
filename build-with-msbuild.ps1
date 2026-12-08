# Build script using Visual Studio's MSBuild
# This imports the VS Developer environment which includes all required build tools

try {
    # $evt = [System.Threading.EventWaitHandle]::OpenExisting("Local\AppLock_DevShutdown")
    # $evt.Set()
    # Start-Sleep -Milliseconds 800
    
    Write-Host "`Close the AppLock manually" -ForegroundColor Red
    Write-Host "`nPress Enter to continue..."
    Read-Host
} catch {}

if (Get-Process "AppLock" -ErrorAction SilentlyContinue) {
    # & taskkill.exe /F /IM "AppLock.exe" 2>$null
    # Start-Sleep -Milliseconds 600
}



# Move any locked output files aside so the build can write fresh copies cleanly
$outDir = "src\AppLock\bin\x64\Release\net8.0-windows10.0.19041.0"
if (Test-Path $outDir) {
    foreach ($file in @("AppLock.exe", "AppLock.dll", "AppLock.pdb", "AppLockHook.dll", "resources.pri")) {
        $filePath = Join-Path $outDir $file
        if (Test-Path $filePath) {
            $tempPath = Join-Path $outDir "$file.old.$([Guid]::NewGuid().ToString('N').Substring(0,8))"
            Move-Item -Path $filePath -Destination $tempPath -Force -ErrorAction SilentlyContinue
        }
    }
}

# Import VS Developer PowerShell environment
$vsPath = & "C:\Program Files (x86)\Microsoft Visual Studio\Installer\vswhere.exe" -latest -property installationPath
if ($vsPath) {
    Import-Module "$vsPath\Common7\Tools\Microsoft.VisualStudio.DevShell.dll"
    Enter-VsDevShell -VsInstallPath $vsPath -SkipAutomaticLocation

    Write-Host "Building Virtual Camera native DLL (Release|x64)..." -ForegroundColor Green
    msbuild "src\AppLock.VirtualCam\AppLock.VirtualCam.vcxproj" /p:Configuration=Release /p:Platform=x64 /v:minimal /nologo
    if ($LASTEXITCODE -ne 0) { Write-Host "`nAppLock.VirtualCam build failed" -ForegroundColor Red; exit $LASTEXITCODE }

    Write-Host "Building CameraSetup elevated helper (Release|win-x64)..." -ForegroundColor Green
    dotnet build "src\AppLock.CameraSetup\AppLock.CameraSetup.csproj" -c Release -r win-x64 --no-self-contained -v q
    if ($LASTEXITCODE -ne 0) { Write-Host "`nAppLock.CameraSetup build failed" -ForegroundColor Red; exit $LASTEXITCODE }

    Write-Host "Building with MSBuild..." -ForegroundColor Green
    msbuild AppLock.sln /p:Configuration=Release /p:Platform=x64 /t:Restore,Build /v:minimal /nologo $args

    if ($LASTEXITCODE -eq 0) {
        & icacls.exe "$outDir\AppLockHook.dll" /grant "*S-1-15-2-1:(RX)" 2>$null | Out-Null
        Write-Host "`nBuild succeeded!" -ForegroundColor Green
        Write-Host "`nTo run the app, execute:" -ForegroundColor Cyan
        Write-Host ".\src\AppLock\bin\x64\Release\net8.0-windows10.0.19041.0\AppLock.exe" -ForegroundColor Yellow
        Write-Host "`nTo run the app as administrator, execute:" -ForegroundColor Cyan
        Write-Host 'Start-Process ".\src\AppLock\bin\x64\Release\net8.0-windows10.0.19041.0\AppLock.exe" -Verb RunAs' -ForegroundColor Yellow
        if (Test-Path ".\src\AppLock\bin\x64\Release\net8.0-windows10.0.19041.0\AppLock.exe") {
            try {
                Start-Process ".\src\AppLock\bin\x64\Release\net8.0-windows10.0.19041.0\AppLock.exe" -Verb RunAs
            } catch {
                Start-Process ".\src\AppLock\bin\x64\Release\net8.0-windows10.0.19041.0\AppLock.exe" -ErrorAction SilentlyContinue
            }
        }
    } else {
        Write-Host "`nBuild failed with exit code $LASTEXITCODE" -ForegroundColor Red
    }
} else {
    Write-Host "Visual Studio not found. Please build from Developer Command Prompt." -ForegroundColor Red
    Write-Host "Or run: dotnet build -c Release" -ForegroundColor Yellow
}