# Z8Wall

**Z8Wall** is a Windows live-wallpaper app by **Zyo Studio**. It puts animated MP4 wallpapers on your real Windows desktop — behind your desktop icons — and keeps them running in the system tray.

![Platform](https://img.shields.io/badge/platform-Windows%2010%2F11%20x64-1f6feb)
![.NET](https://img.shields.io/badge/.NET-10-512bd4)

## What's new in this build

- **Real native desktop playback** — wallpapers render inside Explorer's desktop with Media Foundation + DXGI instead of an off-screen WPF preview window, so they appear on Windows 11 behind icons and stay above the static wallpaper.
- **Close to tray** — clicking the window's Close button hides Z8Wall to the system tray; the live wallpaper keeps playing. Double-click the tray icon to reopen, or right-click it and choose **Exit Z8Wall** to quit completely.
- **Start with Windows** — enabled by default. At sign-in Z8Wall starts automatically and immediately applies your last wallpaper to the desktop.
- **Bundled Anime wallpapers** — six hand-picked 1080p Anime MP4 wallpapers, plus import for your own videos.

## Features

- Library with categories, search, sort, favorites, preview and one-click **Apply to Desktop**.
- Import your own MP4 videos (copied into your Z8Wall library).
- Apply/restore last wallpaper, pause/resume, loop, monitor selection.
- Recovery when Explorer restarts or displays change; clear host status messages.
- Performance presets: Automatic, Battery Saver, Balanced, High Quality.
- Auto-pause options: fullscreen apps, games, maximized windows, battery.
- Live CPU/RAM/network telemetry (never FPS) and persisted settings with corrupt-file recovery.

## Run the portable app

1. Extract the zip to any folder (for example `C:\Users\<you>\Apps\Z8Wall`).
2. Run **Z8Wall.exe**.
3. Requirements: 64-bit Windows 10 (1809+) or Windows 11 with [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) (or the .NET 10 SDK).

The portable folder includes the six Anime wallpapers in `Wallpapers\Anime\`, so nothing else needs to be downloaded. User settings, imported wallpapers, thumbnails and logs are stored per-user in:

```
%LOCALAPPDATA%\Zyo Studio\Z8Wall\
  settings.json
  Logs\z8wall.log
  Thumbnails\
  Wallpapers\Anime\...
  Wallpapers\Imported\...
```

## System tray & startup

- **Close button** → hides Z8Wall to the tray and keeps the wallpaper live. The first time, a tray balloon explains how to reopen or exit.
- **Tray icon double-click** (or **Open Z8Wall** in its right-click menu) → restores the window.
- **Tray menu → Exit Z8Wall** → stops the wallpaper, releases the desktop surface, removes the tray icon and exits.
- **Start with Windows** is on by default and shown under **Settings → Start with Windows**. Z8Wall keeps the per-user registry entry (`HKCU\Software\Microsoft\Windows\CurrentVersion\Run\Z8Wall`) pointed at the current executable, even if you move the portable folder.

> Desktop playback is visual-only (no audio on the desktop surface). The in-app **Live Preview** honors the volume and mute controls.

## Build from source

```powershell
# Debug build
dotnet build -c Debug

# Portable Release publish (framework-dependent)
powershell -ExecutionPolicy Bypass -File scripts\Publish.ps1

# Publish and create the release zip in release\Z8Wall-1.0.0-win-x64.zip
powershell -ExecutionPolicy Bypass -File scripts\Publish.ps1 -Zip
```

Requirements: .NET 10 SDK for Windows. No third-party NuGet packages — the app uses WPF, Win32 P/Invoke, Media Foundation and DXGI directly.

## Windows installer (optional)

`installer\Z8Wall.iss` is an [Inno Setup 6](https://jrsoftware.org/isinfo.php) script that packages the published folder into `Z8Wall-1.0.0-Setup.exe` with Start-menu/desktop shortcuts and clean uninstall.

```powershell
powershell -ExecutionPolicy Bypass -File scripts\Publish.ps1
iscc installer\Z8Wall.iss
```

If Inno Setup is not installed, use the portable zip instead.

## Project layout

| Path | Purpose |
| --- | --- |
| `Services\DxgiVideoSurface.cs` | Native desktop window + DXGI swap chain + Media Foundation video decode/upload/present. |
| `Services\DesktopWallpaperHost.cs` | Parents the surface under Explorer's desktop (`SHELLDLL_DefView`), manages z-order, display changes, Explorer restarts, pause/loop/fault recovery. |
| `ViewModels\MainViewModel.cs` | Library/filter/apply/settings/telemetry orchestration and startup restore. |
| `App.xaml.cs` | System tray icon, hide-to-tray, tray Open/Exit and exit cleanup. |
| `MainWindow.xaml.cs` | Custom chrome window; Close hides to tray unless a real exit is requested. |
| `Services\StartupService.cs` | Per-user Windows Run key read/write and path validation. |
| `Wallpapers\Anime\` | Bundled Anime live wallpapers. |
| `scripts\Publish.ps1` | Release publish + optional zip. |
| `installer\Z8Wall.iss` | Optional Inno Setup installer script. |
| `docs\UserGuide.md` | End-user guide. |

See `docs\UserGuide.md` for a full walkthrough.
