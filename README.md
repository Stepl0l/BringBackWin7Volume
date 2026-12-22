# BringBackWin7Volume

Makes a left-click on the Windows 11 taskbar speaker open the classic Volume Mixer,
the one from Windows 7 with a vertical slider for each app.

- The mixer opens right next to the speaker icon.
- Click the speaker again, or anywhere else, to close it.
- Right-click and all other taskbar buttons work as usual.
- It uses your existing speaker icon. The mixer is `sndvol.exe`, which is still part of
  Windows.
- It uses about 14 MB of memory.

## Usage

Download `SpeakerClick.exe` and run it. There is no installer and no window: it just
starts working after a few seconds.

The app isn't code-signed, so Windows may show a SmartScreen warning the first time you
run it.

## Start it at sign-in

Save `SpeakerClick.exe` somewhere permanent, set the path in the first line, and run this
in PowerShell:

```powershell
$app = "$HOME\Documents\SpeakerClick\SpeakerClick.exe"

$action = New-ScheduledTaskAction -Execute "`"$app`""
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

Then delete the file. If you started it by hand, end `SpeakerClick.exe` in Task Manager.

## Build from source

Run `build.bat`. It uses the C# compiler that comes with .NET Framework, so there is
nothing else to install. The app is a single file, `SpeakerClick.cs`.

## Script version

`speaker-click.ps1` does the same thing as a PowerShell script, if you would rather not
run an `.exe`. It uses about 73 MB of memory instead of 14.

```powershell
powershell -ExecutionPolicy Bypass -File .\speaker-click.ps1
```

## Good to know

- **It watches mouse clicks** (a low-level mouse hook) to notice the ones on the speaker.
  Nothing is recorded or sent. It is written to stop watching while a full-screen app is
  running, but some games' anti-cheat may still object to it.
- **Windows not in English?** It finds the speaker by its name, which starts with "Volume"
  in English. Change `SpeakerName` at the top of `SpeakerClick.cs` and build it again.
- **It relies on how the Windows 11 taskbar is built**, so a Windows update could stop it
  working. The speaker then opens quick settings again.
- It handles the main taskbar only, not the ones on extra monitors.
