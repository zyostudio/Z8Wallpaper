# Z8Wall — User Guide

Welcome to **Z8Wall** by Zyo Studio. This guide walks through installing, using, and troubleshooting your live wallpapers.

## 1. Start Z8Wall

Run `Z8Wall.exe` from the extracted folder. The navy/cyan Z8Wall window opens on **Home**.

On first launch Z8Wall finds the bundled Anime wallpapers and applies your last-used wallpaper automatically (by default `Azure Blade 4K Live Wallpaper`). A moment later the status pill in the top-right and the card on Home turn green: **Live on desktop**.

The log file is at `%LOCALAPPDATA%\Zyo Studio\Z8Wall\Logs\z8wall.log` if you ever need to troubleshoot.

## 2. Browse and apply wallpapers

Open **Wallpaper Library** in the left sidebar.

- Use the search box to filter by name or category.
- Use category chips: **All**, **Anime**, **Nature**, **Space**, **Abstract**, **Gaming**, **Minimal**, **Imported**.
- Sort with the **Sort** menu (Name A–Z, Name Z–A, Newest, Oldest, By category).
- Click **Preview** to load a wallpaper in the Home live preview (the preview honors volume and mute).
- Click **Apply** on a card (or **Apply to Desktop** on Home) to put that wallpaper on your real desktop behind the icons.
- Click the star on a card to add/remove a favorite; favorites appear under **My Wallpapers**.

A wallpaper takes about a second to start because Z8Wall decodes it with Windows Media Foundation and attaches a native surface beneath the desktop icon view.

## 3. Import your own videos

Click **Import Video** on Home or Wallpaper Library and choose one or more `.mp4` files. Z8Wall copies them into `%LOCALAPPDATA%\Zyo Studio\Z8Wall\Wallpapers\Imported\` and adds them under the **Imported** category. Use **Refresh** in the library if a file was added or removed externally.

Only the imported copies are managed by Z8Wall — your original files are never modified or deleted.

## 4. Playback controls

- **Pause / Play** button on the preview freezes both the preview and the desktop wallpaper. While paused, the last desktop frame stays visible and decoding stops to save power.
- **Loop** toggle restarts the wallpaper automatically when it ends. Turn Loop off to stop on the final frame ("Desktop playback finished"); press Play to start it again.
- **Volume / Mute** affect the in-app Live Preview. The desktop surface is visual-only and plays silently.
- **Desktop host** card on Home and the sidebar show whether the wallpaper is live, paused, or has an error, with a plain-language detail line.

## 5. Tray behavior and quiet exits

Clicking the window's **Close (X)** button does **not** quit Z8Wall. It hides the window to the system tray and keeps your live wallpaper running. The first time, a tray balloon explains where Z8Wall went.

- **Reopen:** double-click the Z8Wall tray icon, or right-click it and choose **Open Z8Wall**.
- **Quit completely:** right-click the tray icon and choose **Exit Z8Wall**. Z8Wall removes the desktop surface (your normal static wallpaper reappears), removes the tray icon, and exits cleanly.
- The tray icon may live in the Windows 11 overflow popup (the `^` arrow on the taskbar). You can drag it onto the taskbar to keep it always visible.

If Windows signs out or shuts down, Z8Wall closes cleanly without waiting for the tray.

## 6. Start with Windows and auto-restore

Z8Wall ships with **Start with Windows** turned on by default.

- At sign-in, Windows launches Z8Wall from the per-user Run key (`HKCU\Software\Microsoft\Windows\CurrentVersion\Run`).
- Z8Wall immediately applies your last-applied wallpaper (or the remembered selection) to the desktop.
- Toggle it under **Settings → Start with Windows** if you prefer to launch manually.
- The Run entry is kept pointed at the current `Z8Wall.exe` location, so moving or updating the portable folder updates startup automatically the next time Z8Wall runs.

## 7. Multiple displays

Under **Settings → Monitor**, choose **All displays** (span) or a specific monitor. Changing this moves the live wallpaper right away. If a saved monitor is unplugged, Z8Wall falls back to All displays automatically and tells you.

## 8. Performance and auto-pause

Open **Performance** to choose a preset:

| Preset | Behavior |
| --- | --- |
| **Automatic** | Adapts to AC/battery and activity. |
| **Battery Saver** | Lower telemetry/render cadence. |
| **Balanced** | Middle ground. |
| **High Quality** | Smoothest playback. |

The Live system panel shows real CPU, RAM and network readings (about once per second) — Z8Wall deliberately does not display an FPS number.

Auto-pause options let Z8Wall pause the desktop wallpaper while you are in fullscreen apps, playing games, using maximized windows, or on battery. While auto-paused, the last frame remains visible and decoding stops.

## 9. Recovery behavior

- **Explorer restart:** if `explorer.exe` restarts, Z8Wall detects the new desktop windows (including `TaskbarCreated`) and reattaches the wallpaper automatically within a couple of seconds.
- **Display changes:** resolution/scale changes resize the render target and recrop with uniform-to-fill so the anime artwork is never stretched.
- **Other wallpaper apps:** Z8Wall keeps its surface directly below the icon view and above other desktop helper windows. If another app disturbs the z-order, Z8Wall restores it.
- **Renderer failure:** if the video stream faults, Z8Wall rebuilds the surface from scratch.
- **Missing file:** if the applied video was moved or deleted, Z8Wall reports a clear error and leaves your desktop untouched.

## 10. Settings and reset

**Settings** lets you adjust Start with Windows, Auto-restore last wallpaper, Loop, Volume/Mute, Monitor, telemetry display, and reset settings to defaults.

Settings are saved atomically to `%LOCALAPPDATA%\Zyo Studio\Z8Wall\settings.json`. If that file becomes corrupt, Z8Wall keeps a copy named `settings.corrupt-<date>-<time>.json`, restores safe defaults, and warns you with a toast instead of crashing.

## 11. Troubleshooting

| Symptom | What to check |
| --- | --- |
| No wallpaper on desktop | Make sure the wallpaper file still exists in the library. Check the status pill and `z8wall.log`. If Explorer's desktop is still loading at sign-in, Z8Wall retries automatically. |
| Wallpaper shows in preview only | The status card on Home shows the desktop host error. Try Apply again; some third-party desktop utilities can compete for z-order. |
| Video won't play | Use `.mp4` (H.264 works best). Windows must have the Media Foundation codecs installed; most Windows 10/11 systems already include them. |
| App seems gone after clicking X | It is in the system tray. Double-click the Z8 icon (check the `^` overflow on Windows 11). |
| It didn't start after sign-in | Open **Settings** and confirm **Start with Windows** is enabled, then check `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` has a `Z8Wall` value. |
| High CPU or fan noise | Pick **Battery Saver** on Performance, or turn on auto-pause for maximized/fullscreen apps. |

## 12. Uninstall

- **Portable zip:** right-click the tray icon → **Exit Z8Wall**, then delete the extracted folder. Turn off **Start with Windows** first (or delete the `Z8Wall` value from the Run key). Your library/settings live in `%LOCALAPPDATA%\Zyo Studio\Z8Wall\` and can be deleted separately.
- **Inno Setup installer:** use **Apps & features** in Windows Settings; the uninstaller removes the program and its startup entry.
