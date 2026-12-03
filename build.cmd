@echo off
rem Runs build.ps1 (double-click this file), which builds the player from source and then runs
rem setup.ps1: with the execution policy bypassed for this run only, and the window kept open to
rem read the result.
if not exist "%~dp0build.ps1" (
    echo build: extract the whole zip first ^(right-click it -^> Extract All^), then run build.cmd from the extracted folder
    pause
    exit /b 1
)
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0build.ps1" %*
set status=%errorlevel%
pause
exit /b %status%
