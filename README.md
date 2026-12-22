# BringBackWin7Volume

Makes a left-click on the Windows 11 taskbar speaker open the classic Volume Mixer,
the one from Windows 7 with a vertical slider for each app.

- The mixer opens right next to the speaker icon.
- Click the speaker again, or anywhere else, to close it.
- Right-click and all other taskbar buttons work as usual.
- It uses your existing speaker icon and installs nothing. The mixer is `sndvol.exe`,
  which is still part of Windows.

## Try it

```powershell
powershell -ExecutionPolicy Bypass -File .\speaker-click.ps1
```

It works for as long as that window stays open. Give it a few seconds to start.

## Start it at sign-in

Save the script somewhere permanent, set the path in the first line, and run this in
PowerShell:

```powershell
$script = "$HOME\Documents\SpeakerClick\speaker-click.ps1"

$action = New-ScheduledTaskAction -Execute "$env:SystemRoot\System32\conhost.exe" `
    -Argument "--headless powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File `"$script`""
$trigger = New-ScheduledTaskTrigger -AtLogOn -User "$env:USERDOMAIN\$env:USERNAME"
$settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries `
    -ExecutionTimeLimit ([TimeSpan]::Zero)
Register-ScheduledTask -TaskName "Speaker opens volume mixer" -Action $action -Trigger $trigger -Settings $settings
Start-ScheduledTask -TaskName "Speaker opens volume mixer"
```

It does not need administrator rights.

## Remove it

```powershell
Stop-ScheduledTask -TaskName "Speaker opens volume mixer"
Unregister-ScheduledTask -TaskName "Speaker opens volume mixer"
```

Then delete the script.

## Good to know

- **It watches mouse clicks** (a low-level mouse hook) to notice the ones on the speaker.
  Nothing is recorded or sent. It is written to stop watching while a full-screen app is
  running, but some games' anti-cheat may still object to it.
- **Windows not in English?** The script finds the speaker by its name, which starts with
  "Volume" in English. Change `$speakerName` at the top of the script to match yours.
- **It relies on how the Windows 11 taskbar is built**, so a Windows update could stop it
  working. The speaker then opens quick settings again.
- It handles the main taskbar only, not the ones on extra monitors.
