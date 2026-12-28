# KimiK

A free, open-source cozy vinyl listening room and live desktop wallpaper for **Windows 10 and Windows 11**. All rendering and beat detection run locally on your PC — no servers, no accounts, no telemetry. Only synced lyrics are fetched from [lrclib.net](https://lrclib.net/) and cached locally.

Built with **C# / .NET 8**, **WPF**, **SkiaSharp**, **NAudio** (WASAPI loopback), and WinRT **GlobalSystemMediaTransportControls** (`GSMTC`).

## Features
- **4 Vinyl Room Scenes:** `Hygge` (walnut slat wall, glowing amber lamp, framed lyric poster, live stereo analog VU meters), `After Hours`, `Listening Room`, and `Turntable`, each with `Wide / Mid / Close` framing and a 5-sleeve recently played stack.
- **Live Desktop Wallpaper Mode:** Renders behind desktop icons via a pure Win32 `CreateDIBSection` + `WM_PAINT` `BitBlt` host (`NativeWallpaperHost`), supporting Windows 11 Build 26300+ (`Progman` layered child behind `SHELLDLL_DefView`) and classic Windows 10 sibling `WorkerW` setups.
- **Now Playing & Cover Art:** Reads title, artist, album, position, and cover art from Spotify, YouTube Music, Apple Music, and other GSMTC players, with play/pause, skip, `±15 s`, and click-to-seek. Filters browser fallback icons and center-crops letterboxed 16:9 thumbnails.
- **Synced Lyrics:** Fetches and caches LRC lyrics from `lrclib.net` with per-scene `Wall`, `Vellum`, `Subtitles`, and `Off` placements plus a `±2500 ms` timing offset slider and `±100 ms` nudges.
- **60 Hz & 144 Hz Optimized:** Detects monitor refresh rate (`EnumDisplaySettings`), uses a deadline-based `FramePacer` (`Auto`, `60 Hz`, or `144 Hz`), bakes static warmth/vignette/grain once, reuses `SKPaint` and `SKMaskFilter` instances, and renders/blits only dirty rectangles via zero-copy `WriteableBitmap` (`CoverViewWindow`) and GDI `BitBlt` (`NativeWallpaperHost`).
- **Low Resource Usage:** Pauses rendering when music is paused, during full-screen games, or when maximized windows cover the desktop. Runs quietly from the system tray with optional launch-with-Windows.

## Requirements
- **OS:** Windows 10 (19041+) or Windows 11
- **Build:** [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)

## Build & Run

```powershell
git clone https://github.com/MayankhGags/KimiK.git
cd KimiK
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

## Project Structure
- `KimiK.sln` — .NET 8 solution
- `src/KimiK.App/` — WPF shell, pure Win32 wallpaper host, SkiaSharp vinyl renderer, WASAPI loopback audio, GSMTC media service, monitor/refresh-rate detection, tray integration, and embedded scene plates
- `src/KimiK.Core/` — Settings storage, LRC client/parser/cache, word timing estimator, beat detector, and `FramePacer`
- `tests/KimiK.Tests/` — xUnit tests for `FramePacer`, `SettingsStore`, `LrcParser`, `LyricCache`, `BeatDetector`, `ColorExtractor`, and `WordTimingEstimator`

## Limitations
- Windows 10/11 only (relies on WinRT `GSMTC`, WASAPI loopback, and Win32 `Progman`/`WorkerW` desktop APIs).
- Synced lyrics depend on `lrclib.net` availability; tracks without synced lyrics show a clear status message.
- Live wallpaper layering works with standard Windows desktops; third-party desktop shells may behave differently.

## Contributing
Issues and pull requests are welcome. Run `dotnet build KimiK.sln -c Release` and `dotnet test` before opening a PR.

Not affiliated with Spotify, YouTube Music, or Apple Music. MIT License — Copyright (c) 2026 MAYANKH GOGOI.
