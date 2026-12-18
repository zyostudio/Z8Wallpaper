# Z8Wall Brand Assets

**Brand:** Z8Wall  
**Studio:** Zyo Studio  
**Tagline:** Your Desktop. Your Motion. Your Style.

The Z8Wall mark is an original geometric **Z8** monogram: a sharp zig-zag Z paired
with a chamfered double-loop 8 inside a rounded navy glass tile with a cyan rim.
It is designed to stay recognizable from 16 px tray size up to installer and
store artwork.

## Palette

| Role | Hex |
| --- | --- |
| Deep space background | `#050B14` |
| Navy panel | `#0B1626` |
| Elevated panel | `#0F2035` |
| Glass border | `#1E3E5C` |
| Sky cyan (primary accent) | `#45C8FF` |
| Ice highlight | `#E8FAFF` |
| Electric blue | `#2388FF` |
| Soft violet | `#8B6DFF` |
| Success green | `#41D6A0` |
| Warning amber | `#FFB454` |
| Danger coral | `#FF5D7A` |
| Primary text | `#EAF6FF` |
| Secondary text | `#93ACC4` |
| Muted text | `#6D879F` |

## Files

| File | Purpose |
| --- | --- |
| `logo.svg` | Editable vector master of the app mark |
| `logo-1024.png` | Master transparent PNG |
| `logo-512.png`, `logo-256.png` | Store / documentation / About page |
| `logo-128.png`, `logo-64.png`, `logo-48.png` | Application surfaces, cards |
| `logo-32.png`, `logo-24.png`, `logo-16.png` | Small UI and tray usage |
| `z8wall.ico` | Multi-size Windows application icon (16–256 px) |
| `tray.ico` | Compact tray-size icon set |
| `installer.ico` | Setup / uninstaller icon |
| `brand-banner.png` | README and presentation banner |

Background graphics live in `Assets/Backgrounds/hero-glow.png`.

Regenerate the raster exports with:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\scripts\Generate-BrandAssets.ps1
```

All brand artwork is original work by Zyo Studio for Z8Wall.
