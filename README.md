# BringBackWin7Volume

Makes a left-click on the Windows 11 taskbar speaker open the classic Volume Mixer,
the one from Windows 7 with a vertical slider for each app.

- The mixer opens right next to the speaker icon.
- Click the speaker again, or anywhere else, to close it.
- Right-click and all other taskbar buttons work as usual.
- It uses your existing speaker icon. The mixer is `sndvol.exe`, which is still part of
  Windows.
- It uses about 14 MB of memory.

![Before and after](before-after.png)

## Install

Open PowerShell (press Start and type `powershell`), paste this line and press Enter:

```powershell
irm https://raw.githubusercontent.com/Stepl0l/BringBackWin7Volume/main/install.ps1 | iex
```

That's it. It starts right away, and again every time you sign in. It does not need administrator rights. Run the same line again to update.

The line downloads [install.ps1](install.ps1) from this repo and runs it, so you can read
it first. It puts `SpeakerClick.exe` in `%LOCALAPPDATA%\Programs\BringBackWin7Volume` and adds a
scheduled task that starts it.

If you downloaded this repo as a ZIP instead, extract it, open PowerShell in that folder
and run `powershell -ExecutionPolicy Bypass -File .\install.ps1`.

## Uninstall

```powershell
irm https://raw.githubusercontent.com/Stepl0l/BringBackWin7Volume/main/uninstall.ps1 | iex
```

## Run it without installing

Download `SpeakerClick.exe` and run it. There is no window: it just starts working after a few
seconds. To stop it, end it in Task Manager.

The app isn't code-signed, so Windows may show a SmartScreen warning.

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
