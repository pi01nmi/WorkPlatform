@echo off
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0install-mcp.ps1" %*
pause
