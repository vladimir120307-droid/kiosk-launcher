# KioskLauncher

Shows one web page fullscreen on a Windows PC and keeps it there: dashboards, menu boards, lobby screens. There's nothing to install, copy the folder and run the exe.

![The page, what happens when the process is killed, the link changes or the server goes away](docs/tested.png)

**[Download the latest release](https://github.com/vladimir120307-droid/kiosk-launcher/releases/latest)**, put your link into `url.txt` and start `KioskLauncher.exe`. Windows asks once whether you trust it, because the exe isn't code-signed.

## Files

| File | Purpose |
|---|---|
| `KioskLauncher.exe` | The app: 35 KB of C# for .NET Framework 4.7.2, which ships with Windows 10 and 11 |
| `Microsoft.Web.WebView2.*.dll`, `runtimes\` | Microsoft's WebView2 browser control, the Edge engine |
| `url.txt` | The link for this screen |
| `setup\` | Shell setup and undo scripts |

## Setting the link

Use either of these. They let the same exe run on every screen.

- **url.txt** next to the exe. The first line that doesn't start with `#` is the link. Save the file and the screen switches to the new link within a second, with no restart.
- **Command line**: `KioskLauncher.exe https://your-server/screen-7`. A command-line link wins over url.txt.

## What it does

- Shows the page fullscreen on the chosen monitor, with no borders, cursor, context menu, zoom, dev tools, popups or downloads.
- Runs as a supervisor plus a screen window. If the window is closed, crashes or stops responding for 30 seconds, it's back within two seconds.
- If the page doesn't load (network down at boot, server restarting, HTTP 5xx), it shows "Waiting for the network" and keeps retrying every 10 seconds.
- Keeps the display on and stops the PC from sleeping while it runs.
- Blocks the keys that leave fullscreen: Windows key, Alt+Tab, Alt+Esc, Alt+F4, Alt+Space and Ctrl+Esc.
- Writes a log to `%LOCALAPPDATA%\KioskLauncher\kiosk.log`.
- If the WebView2 runtime is missing (rare on Windows 10, built into Windows 11), it falls back to Microsoft Edge in fullscreen kiosk mode and supervises that instead.

## Set it as the Windows shell (no desktop, no taskbar)

1. Create a standard local user for the screen, for example `kiosk`. Don't use an administrator account.
2. Copy the KioskLauncher folder somewhere that user can read, for example `C:\Kiosk`, and put the link in `url.txt`.
3. Sign in as `kiosk` once and run `setup\set-kiosk-shell.cmd`. It needs no admin rights and affects only that user. It sets the user's shell to KioskLauncher.exe and turns off Task Manager and Lock for that user.
4. Turn on automatic sign-in for `kiosk`, so the screen comes back by itself after a power cut. Microsoft's Sysinternals **Autologon** tool stores the password encrypted. Or use `netplwiz`.
5. Optional: run `setup\power-always-on.cmd` as administrator.
6. Restart. The PC signs in and goes straight to the page. There's no desktop, no taskbar and no Start menu.

**Blocking Chrome and other apps.** With KioskLauncher as the shell, Explorer never starts. The kiosk user has no Start menu, taskbar, desktop, Run box or file browser, so there's nothing to launch Chrome or any other app from. The blocked keys and the disabled Task Manager close the remaining gaps. Administrators sign in with their own accounts and keep the normal desktop.

**Maintenance.** On a screen with a keyboard, Ctrl+Alt+Shift+F12 closes the kiosk and opens Explorer for that session. To turn this off, add `--no-maintenance-key`. To go back to the normal desktop, run `setup\restore-normal-shell.cmd` as the kiosk user.

## Options

```
KioskLauncher.exe [URL] [--monitor N] [--reload-minutes N] [--retry-seconds N]
                  [--show-cursor] [--no-lockdown] [--no-maintenance-key] [--edge]
                  [--data-dir DIR] [--log FILE]
```

| Option | Meaning |
|---|---|
| `--monitor N` | Show on monitor N (1 = primary) |
| `--reload-minutes N` | Reload the page every N minutes (default off) |
| `--retry-seconds N` | How often to retry when the page fails to load (default 10) |
| `--show-cursor` | Keep the mouse cursor visible (touch screens usually don't need it) |
| `--no-lockdown` | Don't block keys (for testing on a normal desktop) |
| `--edge` | Use Edge kiosk mode instead of WebView2 |

## Build and test

You need Windows and the [.NET SDK](https://dotnet.microsoft.com/download).

```powershell
dotnet build src -c Release
powershell -ExecutionPolicy Bypass -File tools\test-kiosk.ps1
```

The test puts the folder together in `dist\KioskLauncher` and then does to it what happens to a screen in a lobby. It takes about a minute and opens fullscreen windows. On my PC with Windows 11 Pro:

| What happens | Back on screen after |
|---|---|
| The screen process is killed | 1.5 to 1.7 s |
| Its window is closed | 1.5 to 1.7 s |
| `url.txt` gets another link | half a second |
| The server is down at the start and comes up later | 1.4 s after it's up |
| WebView2 is missing (forced with `--edge`) | Edge takes over and is supervised too |

## What it doesn't do

- The test runs with the key blocking off and doesn't replace the shell, because both would lock the PC it runs on. Try them on the real screen before you leave.
- Ctrl+Alt+Del belongs to Windows and no app can block it. The setup script takes Task Manager, Lock and Change password off that page, Sign out stays.
- I ran it on Windows 11. Windows 10 has the same parts, but I haven't tried it there.
- One link per screen. Playlists, schedules and remote control are the job of the page or of the server behind it.

## License

MIT. WebView2 is Microsoft's and comes with its own terms.
