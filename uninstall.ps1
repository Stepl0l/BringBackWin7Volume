# Removes BringBackWin7Volume for the current user.
#
#   irm https://raw.githubusercontent.com/Stepl0l/BringBackWin7Volume/main/uninstall.ps1 | iex

& {
    $ErrorActionPreference = 'Stop'
    $task = 'Speaker opens volume mixer'
    $folder = Join-Path $env:LOCALAPPDATA 'Programs\BringBackWin7Volume'
    $target = Join-Path $folder 'SpeakerClick.exe'

    if (Get-ScheduledTask -TaskName $task -ErrorAction SilentlyContinue) {
        Stop-ScheduledTask -TaskName $task
        Unregister-ScheduledTask -TaskName $task -Confirm:$false
    }
    Get-Process -Name 'SpeakerClick' -ErrorAction SilentlyContinue | ForEach-Object { $_.Kill(); [void]$_.WaitForExit(5000) }

    if (Test-Path -LiteralPath $target) { Remove-Item -LiteralPath $target -Force }
    # Only remove the folder if nothing else was put in it.
    if ((Test-Path -LiteralPath $folder) -and -not (Get-ChildItem -LiteralPath $folder -Force)) { Remove-Item -LiteralPath $folder }

    Write-Host 'Removed. The speaker opens quick settings again.' -ForegroundColor Green
}
