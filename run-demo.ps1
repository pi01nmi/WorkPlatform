# Run WorkPlatform demo with FAKE CRM + FAKE Zalo Bot (no real keys, no real Zalo messages).
# Usage: double-click run-demo.cmd, or:
#   powershell -ExecutionPolicy Bypass -File .\run-demo.ps1
$ErrorActionPreference = "Stop"
Set-Location $PSScriptRoot

function Stop-Leftovers {
    Get-Process -ErrorAction SilentlyContinue |
        Where-Object { $_.ProcessName -in @("WorkPlatform.FakeCrm", "WorkPlatform.FakeZalo", "WorkPlatform.Service") } |
        Stop-Process -Force -ErrorAction SilentlyContinue
}
Stop-Leftovers   # processes left from a previous run lock DLLs and ports 5080/5090

$sdks = & dotnet --list-sdks 2>$null
if (-not ($sdks -match "^10\.")) {
    Write-Host "Need .NET SDK 10: https://dotnet.microsoft.com/download/dotnet/10.0" -ForegroundColor Red
    Read-Host "Press Enter to exit"; exit 1
}

Write-Host "Building..." -ForegroundColor Cyan
& dotnet build WorkPlatform.slnx -v minimal
if ($LASTEXITCODE -ne 0) { Write-Host "Build failed (see errors above)." -ForegroundColor Red; Read-Host "Press Enter to exit"; exit 1 }

Write-Host "Starting fake CRM (http://localhost:5080) and fake Zalo Bot (http://localhost:5090) ..." -ForegroundColor Cyan
$crm  = Start-Process dotnet -ArgumentList @("run","--no-build","--launch-profile","http","--project","tools/WorkPlatform.FakeCrm") -PassThru -WindowStyle Minimized
$zalo = Start-Process dotnet -ArgumentList @("run","--no-build","--launch-profile","http","--project","tools/WorkPlatform.FakeZalo") -PassThru -WindowStyle Minimized
Start-Sleep -Seconds 8
if ($crm.HasExited -or $zalo.HasExited) { Write-Host "A fake server exited. Are ports 5080/5090 in use?" -ForegroundColor Red; Stop-Leftovers; Read-Host "Press Enter to exit"; exit 1 }

Start-Process "http://localhost:5090/"   # chat page of the fake Zalo Bot

try {
    Write-Host ""
    Write-Host "1) In the log below, find the yellow WRN line containing '/lienket <6-digit code>'." -ForegroundColor Yellow
    Write-Host "2) In the browser chat page, send: /lienket <code>   then try /homnay /quahan /trangthai" -ForegroundColor Yellow
    Write-Host "Press Ctrl+C to stop." -ForegroundColor Cyan
    $env:DOTNET_ENVIRONMENT = "Development"
    $env:WorkPlatform__Crm__ApiKey = "local-dev-key"          # FAKE key of the fake CRM
    $env:WorkPlatform__Zalo__BotToken = "123456:fake-token"   # FAKE token of the fake Zalo Bot
    & dotnet run --no-build --project src/WorkPlatform.Service
}
finally {
    Stop-Leftovers
    Read-Host "Press Enter to exit"
}
