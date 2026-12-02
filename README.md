# ETS2 Save Guard

A lightweight Windows desktop utility for protecting **Euro Truck Simulator 2** profiles and saves from power cuts, sudden crashes, and reset-to-zero failures.

## Features

- **Two-Moment Session Protection (Near-Zero Idle CPU)**: Instead of constantly backing up every autosave tick while you drive, ETS2 Save Guard scans and backs up at two key moments—when Euro Truck Simulator 2 **starts** and when it **stops** (with optional continuous file watching in Settings).
- **Steam & TruckersMP Support**: Launch directly through **Steam** or **TruckersMP**, or let ETS2 Save Guard automatically protect your saves whenever `eurotrucks2.exe` starts and exits from either launcher.
- **Corruption & Reset-to-Zero Detection**: Verifies SII headers (`ScsC`, `BSII`, `3nK`, `SiiNunit`), detects `0x00` null-byte power-loss corruption, truncated files, and sudden save-size collapses before touching backups.
- **Two-Tier Power-Safe Backups**: Keeps an immutable user-locked `Master` copy and an atomically swapped `Latest` copy, plus a `Quarantine` copy before restoring.
- **Pre-Launch & Startup Quick Scan**: Checks saves on app startup, when `eurotrucks2.exe` starts, or via **Quick Scan & Launch ETS2**.
- **Built-In Dependency Checker**: Detects missing prerequisites (such as `.NET 8 Desktop Runtime (x64)` or ETS2 save directories) with one-click download and installation.
- **GitHub Updates**: Check for newer releases directly from GitHub and apply updates cleanly from the app.

## Getting Started

1. Download the latest `ETS2SaveGuard.exe` from [Releases](https://github.com/theGodspeed1999/ETS2SaveGuard/releases).
2. Run `ETS2SaveGuard.exe`.
3. Select your ETS2 profile and choose **Set / Import Master Copy** -> **Lock Current Profile as Master**.
4. Leave **Auto-Watch** enabled—ETS2 Save Guard runs quietly in the System Tray with minimal RAM and CPU usage.

## Build from Source

Requires the .NET 8+ SDK on Windows:

```powershell
dotnet test ETS2SaveGuard.sln -c Release
dotnet publish src\ETS2SaveGuard.App\ETS2SaveGuard.App.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish\win-x64-standalone
```

---

Created by **theGodspeed1999** (built with AI-assisted tooling).
