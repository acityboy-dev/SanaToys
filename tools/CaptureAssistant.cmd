@echo off
setlocal
rem CaptureAssistant launcher -- re-launches itself elevated, because USBPcap
rem requires administrator rights to attach its filter to a USB root hub.
rem
rem Usage:  CaptureAssistant.cmd check
rem         CaptureAssistant.cmd trofeo
rem         CaptureAssistant.cmd us88

set "SCRIPT=%~dp0capture_assistant.py"
set "ARGS=%*"
if "%ARGS%"=="" set "ARGS=check"

net session >nul 2>&1
if %errorlevel%==0 goto :run

echo Requesting administrator rights...
powershell -NoProfile -Command "Start-Process -Verb RunAs -FilePath '%ComSpec%' -ArgumentList '/k','\"%~f0\" %ARGS%'"
exit /b 0

:run
where py >nul 2>&1
if %errorlevel%==0 (
    py -3 "%SCRIPT%" %ARGS%
) else (
    python "%SCRIPT%" %ARGS%
)
echo.
echo [CaptureAssistant exited with code %errorlevel%]
endlocal
