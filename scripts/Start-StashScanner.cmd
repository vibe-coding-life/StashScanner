@echo off
setlocal EnableExtensions DisableDelayedExpansion
set "DOTNET_DISABLE_GUI_ERRORS=1"
rem Optional diagnostic launcher. Never requests elevation or changes security.
set "STASHLENS_LOGDIR=%LOCALAPPDATA%\StashLens"
if not exist "%STASHLENS_LOGDIR%" mkdir "%STASHLENS_LOGDIR%"
set "STASHLENS_LAUNCH_LOG=%STASHLENS_LOGDIR%\last-launch.txt"
>"%STASHLENS_LAUNCH_LOG%" echo StashScanner launch: %date% %time%
>>"%STASHLENS_LAUNCH_LOG%" echo Program: "%~dp0StashScanner.exe"
if not exist "%~dp0StashScanner.exe" goto missing
echo Starting StashScanner as the current user. Administrator rights are not required.
"%~dp0StashScanner.exe" %* >>"%STASHLENS_LAUNCH_LOG%" 2>&1
set "STASHLENS_EXIT=%errorlevel%"
>>"%STASHLENS_LAUNCH_LOG%" echo Exit code: %STASHLENS_EXIT%
if "%STASHLENS_EXIT%"=="0" exit /b 0
echo.
echo StashScanner failed to start or stopped with an error.
echo Gathering recent Windows Code Integrity messages, where readable...
powershell.exe -NoLogo -NoProfile -Command "try { Get-WinEvent -FilterHashtable @{LogName='Microsoft-Windows-CodeIntegrity/Operational';StartTime=(Get-Date).AddMinutes(-5)} -MaxEvents 30 -ErrorAction Stop | Where-Object { $_.Message -match 'StashScanner|StashLens|TarkLens|tesseract|leptonica|SkiaSharp' } | Format-List TimeCreated,Id,Message | Out-String -Width 240 } catch { 'Code Integrity events unavailable: ' + $_.Exception.Message }" >>"%STASHLENS_LAUNCH_LOG%" 2>&1
type "%STASHLENS_LAUNCH_LOG%"
echo.
echo Log: "%STASHLENS_LAUNCH_LOG%"
echo If Windows blocked a publisher or DLL, administrator rights do not fix it.
echo Smart App Control requires trusted signing. See STARTUP_HELP.md.
if not defined STASHLENS_NO_PAUSE pause
exit /b %STASHLENS_EXIT%
:missing
>>"%STASHLENS_LAUNCH_LOG%" echo StashScanner.exe is missing. Extract the complete Windows ZIP into one folder.
type "%STASHLENS_LAUNCH_LOG%"
if not defined STASHLENS_NO_PAUSE pause
exit /b 2
