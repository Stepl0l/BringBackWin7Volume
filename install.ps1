# Installs BringBackWin7Volume for the current user and starts it at every sign-in.
# No administrator rights needed. Run it again at any time to update.
#
#   irm https://raw.githubusercontent.com/Stepl0l/BringBackWin7Volume/main/install.ps1 | iex

& {
    $ErrorActionPreference = 'Stop'
    $ProgressPreference = 'SilentlyContinue'
    $file = 'SpeakerClick.exe'
    $task = 'Speaker opens volume mixer'
    $source = 'https://raw.githubusercontent.com/Stepl0l/BringBackWin7Volume/main'
    $folder = Join-Path $env:LOCALAPPDATA 'Programs\BringBackWin7Volume'
    $target = Join-Path $folder $file

    # Stop a copy that is already running, so its file can be replaced.
    if (Get-ScheduledTask -TaskName $task -ErrorAction SilentlyContinue) { Stop-ScheduledTask -TaskName $task }
    Get-Process -Name 'SpeakerClick' -ErrorAction SilentlyContinue | ForEach-Object { $_.Kill(); [void]$_.WaitForExit(5000) }

    New-Item -ItemType Directory -Force $folder | Out-Null
    $local = if ($PSScriptRoot) { Join-Path $PSScriptRoot $file }
    if ($local -and (Test-Path -LiteralPath $local)) {
        Copy-Item -LiteralPath $local $target -Force
    } else {
        [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
        Invoke-WebRequest "$source/$file" -OutFile $target -UseBasicParsing
    }
    Unblock-File -LiteralPath $target

    $action = New-ScheduledTaskAction -Execute "`"$target`""
    $triggers = New-ScheduledTaskTrigger -AtLogOn -User "$env:USERDOMAIN\$env:USERNAME"
    $settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit ([TimeSpan]::Zero)
    Register-ScheduledTask -TaskName $task -Action $action -Trigger $triggers -Settings $settings -Description 'Left-clicking the taskbar speaker opens the classic Volume Mixer. Starts at sign-in.' -Force | Out-Null
    Start-ScheduledTask -TaskName $task

    Write-Host 'Done. Left-click the taskbar speaker to open the classic Volume Mixer.' -ForegroundColor Green
    Write-Host "Installed in $folder"
}
