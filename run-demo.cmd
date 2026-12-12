@echo off
REM Double-click to run the demo. Bypasses the execution policy for this script only.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0run-demo.ps1"
pause
