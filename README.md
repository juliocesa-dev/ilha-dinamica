# Ilha Dinâmica

A Dynamic Island for Windows: a small black pill at the top of the screen that shows what your PC is doing. It is light, needs no runtime, and starts with Windows.

> The island speaks Portuguese when Windows is in Portuguese, and English in any other language.

## Install

**Option 1: one line in PowerShell** (no browser download, no SmartScreen prompt)

```powershell
irm https://github.com/juliocesa-dev/ilha-dinamica/releases/latest/download/IlhaDinamica.exe -OutFile "$env:TEMP\IlhaDinamica.exe"; & "$env:TEMP\IlhaDinamica.exe"
```

**Option 2:** download [`IlhaDinamica.exe`](https://github.com/juliocesa-dev/ilha-dinamica/releases/latest/download/IlhaDinamica.exe) and run it.

The exe installs itself after you confirm. You don't need admin rights or a .NET install, because it uses the .NET Framework 4.8 that ships with Windows 10 and 11. It is copied to `%LOCALAPPDATA%\Programs\IlhaDinamica`, starts with Windows (through a Task Scheduler logon task for your user) and gets a Start Menu shortcut, so you can open it again after **Quit**. To uninstall it, use **Settings → Apps**.

The exe is not signed. If Windows SmartScreen warns you, click **More info → Run anyway**.

**Settings:** right-click the island. The menu is grouped into **Appearance**, **Content** and **System**, and its switches keep the menu open so you can change several things at once.

**Update:** right-click the open island → **Check for updates**. If there is a newer release, the island downloads it, installs it and restarts on its own. It never checks in the background.

## What it does

- **Media:** shows what is playing in Spotify, YouTube or Spotify in the browser, or any app in the Windows media controls. Closed, the island stays small, with only the cover and a moving equalizer. Open, it has the cover, the title, a seek bar and play/pause, previous/next and skip back/forward buttons (10 s and 30 s by default). Right-click the open island → **Player** to pick the skip times (5 to 60 s) and the layout: **Full**, **Half, with a calendar** (a compact player with the month's calendar beside it), or **Cover as background** (the cover fills the island behind the title and buttons). When more than one app is playing (for example the Spotify app and YouTube in a browser), the app name becomes a **⇄** button: click it to switch to the next app, and the island stays on your choice. Tabs in the same browser reach Windows as a single media session, so they can't be switched apart.
- **Screenshot bubble:** when you take a screenshot, a small bubble with its thumbnail splits off the island for 5 seconds (it stays while the mouse is over it). Drag it into any app, or click it to open the screenshot. To turn it off, right-click → **Sections** → **Bubble when taking a screenshot**.
- **Microphone and camera:** an orange dot (mic) or green dot (camera) appears while an app uses them, with a short notice naming the app.
- **Notifications:** the island bumps and keeps a white dot until you look.
- **Games and fullscreen:** the island slides up and hides, then slides back down when you leave.
- **Stays out of the way:** after a few idle seconds it fades to 50% opacity. With the mouse over it, it is almost invisible, so you can still see and click the browser tabs behind it.

### Sections

To open the island, rest the mouse on the **top edge of the screen**, over the island. Scroll the mouse wheel to switch sections. The wheel wraps around from the last section to the first. To turn sections on or off, right-click the open island and choose **Sections**.

| Section | What it shows |
|---|---|
| **Now** | the media player, or a clock with mic/camera use and new notifications |
| **Clipboard** | your last copied texts and images, and your screenshots. Click an item to copy it again, or drag it into any app. Dragging works like File Explorer: hold it over an app's taskbar button and that app's window comes to the front. Also has a **Record screen** button. |
| **System** | CPU, RAM, GPU usage and GPU temperature for any GPU brand, plus battery levels for Bluetooth devices and some USB receivers (off by default) |
| **Timer** | timer and stopwatch. While running, the time shows in the closed island. |
| **Terminal** | a tiny PowerShell prompt. Click it and type a command, then press Enter. `cd` carries over between commands, ↑/↓ browse the history, Ctrl+C stops a command, Esc closes. Select output or typed text with the mouse (double-click a word, triple-click a line) and copy it with Ctrl+C or a right-click. The button in the corner continues in Windows Terminal: same folder, the island's output on top and your commands in the PowerShell history. |

**Screen recording** opens the Windows 11 Snipping Tool recorder (Win+Shift+R), where you pick an area or the whole screen. When the video is saved, it appears in Clipboard, ready to drag. On Windows 10, the island uses the Xbox Game Bar (Win+Alt+R) instead, which records the window in front, and it tells you so when you turn the option on.

## Light by design

- **Idle:** about 5 MB of RAM and no CPU use. Frames are only drawn while something moves, in sync with the monitor's refresh rate.
- **Events, not polling:** media, microphone, notifications and clipboard updates all come from Windows events. The island does not check them in a loop.
- **Terminal:** each command runs in its own `powershell.exe`, which exits when the command ends. No shell keeps running in the background.
- **Only while open:** the System section reads its counters only while it is open. They are closed again 5 s after you leave the section.
- **Recording:** the island never records anything itself. It only starts the Windows recorder.
- **Privacy:** copied items stay in memory and are cleared on exit. Items that password managers mark as private are skipped.

## Build from source

```powershell
.\build.cmd
```

The build uses the C# compiler that already ships with Windows (`csc.exe` from .NET Framework 4.8), so there are no SDKs or packages to install. The output is `dist\IlhaDinamica.exe`.

### Command line

| Command | Effect |
|---|---|
| `IlhaDinamica.exe` | install or update |
| `IlhaDinamica.exe --silencioso` | install without asking |
| `IlhaDinamica.exe --portatil` | run without installing |
| `IlhaDinamica.exe --desinstalar [--silencioso]` | uninstall |
| `IlhaDinamica.exe --retratos <folder>` | save a PNG of every visual state (for checking the design) |

### Code map

| File | Purpose |
|---|---|
| `src/Program.cs` | single exe that installs, runs and uninstalls itself (single instance) |
| `src/Ilha.cs` | the window: layered rendering, spring animations, mouse handling, sections, menu |
| `src/Midia.cs` | now playing, through `GlobalSystemMediaTransportControlsSessionManager` (WinRT) |
| `src/Sensores.cs` | mic/camera use (`CapabilityAccessManager` registry), toast notifications, foreground changes |
| `src/Copiados.cs` | clipboard listener, screenshot folder, recorded videos and File Explorer–style dragging |
| `src/Gravador.cs` | opens the Windows recorder and makes video thumbnails |
| `src/Sistema.cs` | CPU/RAM, GPU through Windows performance counters and `D3DKMTQueryAdapterInfo`, device batteries |
| `src/Crono.cs` | timer and stopwatch |
| `src/Terminal.cs` | runs each Terminal command in a short-lived PowerShell |
| `src/Atualizador.cs` | checks GitHub for a newer release and installs it |
| `src/Faixa.cs` | optional reserved strip at the top of the screen (an app bar, like the taskbar) |
| `src/Util.cs`, `src/Nativo.cs` | helpers, settings, Win32 interop |

## Requirements

Windows 10 (version 1809 or later) or Windows 11. Screen recording with area selection needs Windows 11.

## License

[GPL-3.0](LICENSE)
