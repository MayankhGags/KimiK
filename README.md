# KimiK

A Windows 10/11 desktop app and live desktop wallpaper that turns your screen into a cozy vinyl listening room synced to whatever is playing.

Built with **C# / .NET 8**, **WPF**, **SkiaSharp**, **NAudio** (WASAPI loopback), and WinRT **GlobalSystemMediaTransportControls** (`GSMTC`).

## Features

- **4 Vinyl Room Scenes** — `Hygge` (walnut slat wall, glowing amber lamp, framed lyric poster, dual analog VU meters), `After Hours`, `Listening Room`, and `Turntable`.
- **Live Desktop Wallpaper Mode** — Renders directly behind desktop icons using a pure Win32 `CreateDIBSection` + `WM_PAINT` `BitBlt` host (`NativeWallpaperHost`), with Windows 11 Build 26300+ (`Progman` layered child behind `SHELLDLL_DefView`) and classic Windows 10 sibling `WorkerW` support.
- **Now Playing & Cover Art** — Pulls track title, artist, album, position, and artwork from Spotify, YouTube Music, Apple Music, and other GSMTC players, with play/pause, skip, `±15 s`, and click-to-seek. Automatically filters browser fallback icons and center-crops letterboxed 16:9 thumbnails.
- **Synced Lyrics** — Fetches and caches LRC lyrics from [lrclib.net](https://lrclib.net/) with `Wall`, `Vellum`, `Subtitles`, and `Off` placements per scene plus `±2500 ms` timing offset controls.
- **60 Hz & 144 Hz Optimized** — Automatically detects monitor refresh rate (`EnumDisplaySettings`), uses a deadline-based `FramePacer` (`Auto`, `60 Hz`, or `144 Hz`), bakes static warmth/vignette/grain layers once, reuses `SKPaint` and `SKMaskFilter` instances, and renders/blits only dirty rectangles via zero-copy `WriteableBitmap` (`CoverViewWindow`) and GDI `BitBlt` (`NativeWallpaperHost`).
- **Low Resource Usage** — Stops rendering when music is paused, when a full-screen game is running, or when maximized windows cover the desktop. Runs from the system tray with optional start-with-Windows.

## Requirements

- Windows 10 (19041+) or Windows 11
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)

## Build & Run

```powershell
dotnet build KimiK.sln -c Release
dotnet test tests\KimiK.Tests\KimiK.Tests.csproj -c Release --no-build
.\src\KimiK.App\bin\Release\net8.0-windows10.0.22621.0\KimiK.exe
```

## Keyboard Shortcuts

| Key | Action |
| --- | --- |
| `Space` | Play / Pause |
| `←` / `→` | Seek `-15 s` / `+15 s` |
| `1` – `4` | Switch scene |
| `L` | Cycle lyric placement |
| `C` | Toggle Listening room drawer |
| `F11` | Toggle fullscreen |
| `Esc` | Close drawer / exit fullscreen |
