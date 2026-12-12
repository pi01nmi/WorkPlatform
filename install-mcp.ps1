# Install WorkPlatform MCP server for Claude Desktop (Windows, current user).
#  - publishes src/WorkPlatform.Mcp to %LOCALAPPDATA%\WorkPlatform\mcp
#  - adds/updates "workplatform" in claude_desktop_config.json (backup first)
# Usage:  install-mcp.cmd            (install / update)
#         install-mcp.cmd -Uninstall (remove the config entry only)
# ASCII only: Windows PowerShell 5.1 reads scripts as ANSI.
param([switch]$Uninstall)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$target = Join-Path $env:LOCALAPPDATA 'WorkPlatform\mcp'
$exe = Join-Path $target 'WorkPlatform.Mcp.exe'
$serverName = 'workplatform'

# Claude Desktop config location (verified on the user's PC 12/12/2026):
#  - current builds: %LOCALAPPDATA%\Claude-Data\claude_<id>\claude_desktop_config.json (also holds "preferences")
#  - older MSIX/Store builds: %LOCALAPPDATA%\Packages\Claude_*\LocalCache\Roaming\Claude
#  - classic installer: %APPDATA%\Claude
# Use the Claude-Data location when it exists (older locations are no longer read); otherwise fall back.
$configDirs = @()
Get-ChildItem (Join-Path $env:LOCALAPPDATA 'Claude-Data') -Directory -Filter 'claude_*' -ErrorAction SilentlyContinue |
    Where-Object { Test-Path (Join-Path $_.FullName 'claude_desktop_config.json') } |
    ForEach-Object { $configDirs += $_.FullName }
if ($configDirs.Count -eq 0) {
    Get-ChildItem (Join-Path $env:LOCALAPPDATA 'Packages') -Directory -Filter 'Claude_*' -ErrorAction SilentlyContinue |
        ForEach-Object {
            $d = Join-Path $_.FullName 'LocalCache\Roaming\Claude'
            if (Test-Path $d) { $configDirs += $d }
        }
    $classic = Join-Path $env:APPDATA 'Claude'
    if ((Test-Path $classic) -or $configDirs.Count -eq 0) { $configDirs += $classic }
}
Write-Host ('Claude Desktop config: ' + ($configDirs -join '; '))
Write-Host 'Tip: Claude Desktop > Settings > Developer > Edit Config opens the file the app really uses.'

if (-not $Uninstall) {
    Write-Host '== Stop running WorkPlatform.Mcp (if Claude Desktop is open) =='
    # Claude Desktop keeps WorkPlatform.Mcp.exe running; it must be gone before publish can overwrite it.
    $running = @(Get-Process -Name 'WorkPlatform.Mcp' -ErrorAction SilentlyContinue)
    foreach ($proc in $running) {
        try { Stop-Process -Id $proc.Id -Force -ErrorAction Stop } catch { Write-Warning "Cannot stop WorkPlatform.Mcp (PID $($proc.Id)): $($_.Exception.Message)" }
    }
    if ($running.Count -gt 0) { $running | Wait-Process -Timeout 15 -ErrorAction SilentlyContinue }
    Write-Host "== Publish MCP server to $target =="
    $project = Join-Path $root 'src\WorkPlatform.Mcp\WorkPlatform.Mcp.csproj'
    dotnet publish $project -c Release -r win-x64 --self-contained false -o $target -v minimal
    if ($LASTEXITCODE -ne 0) {
        # Usually a file lock: Claude Desktop restarted the MCP server meanwhile. Stop it again and retry once.
        Write-Warning 'Publish failed, retrying in 3 s (close Claude Desktop if this keeps failing)...'
        Get-Process -Name 'WorkPlatform.Mcp' -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
        Start-Sleep -Seconds 3
        dotnet publish $project -c Release -r win-x64 --self-contained false -o $target -v minimal
        if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed ($LASTEXITCODE). Quit Claude Desktop (tray icon > Quit) and run install-mcp.cmd again." }
    }
    if (-not (Test-Path $exe)) { throw "Not found: $exe" }
}

foreach ($dir in $configDirs) {
    New-Item -ItemType Directory -Force -Path $dir | Out-Null
    $file = Join-Path $dir 'claude_desktop_config.json'
    if (Test-Path $file) {
        $raw = [IO.File]::ReadAllText($file)
        Copy-Item $file "$file.bak-$(Get-Date -Format yyyyMMdd-HHmmss)"
        if ([string]::IsNullOrWhiteSpace($raw)) { $cfg = New-Object PSObject } else { $cfg = $raw | ConvertFrom-Json }
    } else {
        $cfg = New-Object PSObject
    }
    if (-not ($cfg.PSObject.Properties.Name -contains 'mcpServers')) {
        $cfg | Add-Member -NotePropertyName mcpServers -NotePropertyValue (New-Object PSObject)
    }
    if ($cfg.mcpServers.PSObject.Properties.Name -contains $serverName) {
        $cfg.mcpServers.PSObject.Properties.Remove($serverName)
    }
    if (-not $Uninstall) {
        $entry = [ordered]@{ command = $exe; args = @(); env = [ordered]@{ DOTNET_ENVIRONMENT = 'Production' } }
        $cfg.mcpServers | Add-Member -NotePropertyName $serverName -NotePropertyValue $entry
    }
    $json = $cfg | ConvertTo-Json -Depth 20
    [IO.File]::WriteAllText($file, $json, (New-Object Text.UTF8Encoding $false))
    Write-Host "Updated: $file"
}

Write-Host ''
if ($Uninstall) {
    Write-Host 'Removed "workplatform" from Claude Desktop config. Quit Claude Desktop completely (tray icon > Quit) and reopen.'
} else {
    Write-Host 'Done. Next steps:'
    Write-Host '  1. Make sure the WorkPlatform service has synced at least once (same database, same Owner:CrmUserName).'
    Write-Host '  2. Quit Claude Desktop completely (tray icon > Quit), then open it again.'
    Write-Host '  3. In a new chat, check the tools menu for "workplatform", then ask: "Hom nay toi co viec gi?"'
}
