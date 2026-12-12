# WorkPlatform management for Windows (current user). ASCII only: Windows PowerShell 5.1 reads scripts as ANSI.
#   manage.ps1 -Action secrets    : enter CRM user name + password (DPAPI-encrypted) and Zalo token (User Secrets, never in the repo)
#   manage.ps1 -Action check      : build + check config, CRM (read-only) and Zalo (getMe)
#   manage.ps1 -Action install    : publish to %LOCALAPPDATA%\WorkPlatform\service and start at Windows logon (hidden)
#   manage.ps1 -Action uninstall  : stop and remove the logon task (keeps database, logs, reports, secrets)
#   manage.ps1 -Action status     : task state + last log lines
#   manage.ps1 -Action link       : print a new 6-digit Zalo link code
param(
    [Parameter(Mandatory = $true)][ValidateSet('secrets', 'check', 'install', 'uninstall', 'status', 'link')][string]$Action,
    [switch]$Visible
)
$ErrorActionPreference = 'Stop'
# Always use the real configuration (appsettings.json). launchSettings.json would switch to Development = fake CRM on localhost.
$env:DOTNET_ENVIRONMENT = 'Production'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$project = Join-Path $root 'src\WorkPlatform.Service\WorkPlatform.Service.csproj'
$target = Join-Path $env:LOCALAPPDATA 'WorkPlatform\service'
$exe = Join-Path $target 'WorkPlatform.Service.exe'
$taskName = 'WorkPlatform'
$secretsFile = Join-Path $env:APPDATA 'Microsoft\UserSecrets\WorkPlatform-local\secrets.json'
$logDir = Join-Path $env:ProgramData 'WorkPlatform\logs'

function Stop-WorkPlatform {
    if (Get-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue) {
        Stop-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue
    }
    Get-Process -Name 'WorkPlatform.Service' -ErrorAction SilentlyContinue | Stop-Process -Force
    Start-Sleep -Seconds 1
}

function Publish-WorkPlatform {
    Write-Host "== Publish to $target =="
    dotnet publish $project -c Release -r win-x64 --self-contained false -o $target -v minimal
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed ($LASTEXITCODE)" }
}

function Read-Plain([string]$prompt) {
    $secure = Read-Host -Prompt $prompt -AsSecureString
    $bstr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($secure)
    try { return [Runtime.InteropServices.Marshal]::PtrToStringBSTR($bstr) }
    finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr) }
}

switch ($Action) {
    'secrets' {
        # Writes %APPDATA%\Microsoft\UserSecrets\WorkPlatform-local\secrets.json directly (no secret on any command line).
        $dir = Split-Path -Parent $secretsFile
        New-Item -ItemType Directory -Force -Path $dir | Out-Null
        $data = @{}
        if (Test-Path $secretsFile) {
            $json = [IO.File]::ReadAllText($secretsFile) | ConvertFrom-Json
            foreach ($p in $json.PSObject.Properties) { $data[$p.Name] = $p.Value }
        }
        Write-Host 'Leave a field empty to keep the current value. Password and token input is hidden.'
        $user = Read-Host -Prompt 'CRM user name (the account you use on crm.nmi.vn)'
        if ($user) { $data['Owner:CrmUserName'] = $user.Trim(); $data['Crm:UserName'] = $user.Trim() }
        elseif ($data.ContainsKey('Owner:CrmUserName') -and -not $data.ContainsKey('Crm:UserName')) { $data['Crm:UserName'] = $data['Owner:CrmUserName'] }
        # CRM has no API key (observed 12/12/2026): the app signs in with the account and refreshes the session itself.
        # The password is encrypted with Windows DPAPI for the current Windows user (ConvertFrom-SecureString without -Key),
        # so only this Windows account on this PC can decrypt it. It is never shown or written in plain text.
        $crmPassword = Read-Host -Prompt 'CRM password (hidden, encrypted for this Windows user)' -AsSecureString
        if ($crmPassword.Length -gt 0) { $data['Crm:PasswordProtected'] = ConvertFrom-SecureString -SecureString $crmPassword }
        $data['Crm:AuthMode'] = 'Login'
        foreach ($old in @('Crm:ApiKey', 'Crm:ApiKeyHeaderName', 'Crm:Password')) { if ($data.ContainsKey($old)) { $data.Remove($old) } }
        $token = Read-Plain 'Zalo Bot token (Zalo:BotToken)'
        if ($token) { $data['Zalo:BotToken'] = $token.Trim() }
        $out = New-Object PSObject
        foreach ($k in ($data.Keys | Sort-Object)) { $out | Add-Member -NotePropertyName $k -NotePropertyValue $data[$k] }
        [IO.File]::WriteAllText($secretsFile, ($out | ConvertTo-Json), (New-Object Text.UTF8Encoding $false))
        Write-Host "Saved to $secretsFile"
        Write-Host ('Keys set: ' + (($data.Keys | Sort-Object) -join ', '))
        Write-Host 'Next: run check.cmd'
    }
    'check' {
        Write-Host '== Build =='
        dotnet build $project -c Release -v minimal
        if ($LASTEXITCODE -ne 0) { throw "build failed ($LASTEXITCODE)" }
        Write-Host '== Check =='
        dotnet run --project $project -c Release --no-build --no-launch-profile -- check
    }
    'install' {
        Stop-WorkPlatform
        Publish-WorkPlatform
        Write-Host '== Check before install =='
        & $exe check
        if ($LASTEXITCODE -ne 0) {
            $answer = Read-Host 'Check reported errors. Install anyway? (y/N)'
            if ($answer -ne 'y') { Write-Host 'Cancelled.'; return }
        }
        # Run at logon as the current user (reads this user's User Secrets; no admin, no stored password).
        # conhost --headless hides the console window (Windows 10 1809+/11). Use -Visible to see the console instead.
        if ($Visible) {
            $taskAction = New-ScheduledTaskAction -Execute $exe -WorkingDirectory $target
        } else {
            $taskAction = New-ScheduledTaskAction -Execute 'conhost.exe' -Argument "--headless `"$exe`"" -WorkingDirectory $target
        }
        $trigger = New-ScheduledTaskTrigger -AtLogOn -User "$env:USERDOMAIN\$env:USERNAME"
        $settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -StartWhenAvailable `
            -ExecutionTimeLimit ([TimeSpan]::Zero) -RestartCount 3 -RestartInterval (New-TimeSpan -Minutes 1) -MultipleInstances IgnoreNew
        $principal = New-ScheduledTaskPrincipal -UserId "$env:USERDOMAIN\$env:USERNAME" -LogonType Interactive -RunLevel Limited
        Register-ScheduledTask -TaskName $taskName -Action $taskAction -Trigger $trigger -Settings $settings -Principal $principal `
            -Description 'WorkPlatform: CRM sync, Zalo bot, reminders' -Force | Out-Null
        Start-ScheduledTask -TaskName $taskName
        Start-Sleep -Seconds 5
        $proc = Get-Process -Name 'WorkPlatform.Service' -ErrorAction SilentlyContinue
        if ($proc) { Write-Host "Installed and running (PID $($proc.Id)). It starts automatically at each Windows logon." }
        else { Write-Host "Task registered but process not found yet. Run status.cmd, logs: $logDir" }
        Write-Host 'If Zalo is not linked yet: run link.cmd and send the code to the bot.'
    }
    'uninstall' {
        Stop-WorkPlatform
        if (Get-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue) {
            Unregister-ScheduledTask -TaskName $taskName -Confirm:$false
            Write-Host 'Logon task removed.'
        } else { Write-Host 'No logon task found.' }
        Write-Host "Kept: database and logs in $env:ProgramData\WorkPlatform, secrets in $secretsFile, files in $target."
    }
    'status' {
        $task = Get-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue
        if ($task) {
            $info = Get-ScheduledTaskInfo -TaskName $taskName
            Write-Host "Task: $($task.State), last run $($info.LastRunTime), last result $($info.LastTaskResult)"
        } else { Write-Host 'Task: not installed' }
        $proc = Get-Process -Name 'WorkPlatform.Service' -ErrorAction SilentlyContinue
        if ($proc) { Write-Host "Process: running (PID $($proc.Id), started $($proc.StartTime))" } else { Write-Host 'Process: not running' }
        $log = Get-ChildItem $logDir -Filter 'service-*.log' -ErrorAction SilentlyContinue | Sort-Object LastWriteTime -Descending | Select-Object -First 1
        if ($log) {
            Write-Host "== Last 25 lines of $($log.FullName) =="
            Get-Content $log.FullName -Tail 25 -Encoding UTF8
        } else { Write-Host "No log yet in $logDir" }
    }
    'link' {
        if (Test-Path $exe) { & $exe link } else { dotnet run --project $project -c Release --no-launch-profile -- link }
    }
}
