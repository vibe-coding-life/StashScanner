<p align="center">
  <img src="StashLens/Assets/app-logo.png" alt="StashScanner logo" width="160" height="160">
</p>

# StashScanner

StashScanner is a Windows companion for Escape from Tarkov. It reads your game screen locally to flag ammo to keep or sell, show item values, and read trader restock timers. Track Collector items and Kappa tasks in separate PvP and PvE checklists, and use a hotkey to see which items you still need while in raid.

## Downloads

| Download | Contents |
| --- | --- |
| [Windows x64 ZIP](https://github.com/vibe-coding-life/StashScanner/releases/download/v0.3.0-preview.40/StashScanner-Windows-x64.zip) | Latest build, v0.3.0-preview.40. Includes the executable, its DLLs and the .NET Desktop Runtime. |
| [Source ZIP](https://github.com/vibe-coding-life/StashScanner/archive/refs/tags/v0.3.0-preview.40.zip) | Source files for the same version, available for inspection. |
| [Release notes and SHA-256 checksum](https://github.com/vibe-coding-life/StashScanner/releases/tag/v0.3.0-preview.40) | Build details and the checksum for verifying the Windows ZIP. |

Extract the entire Windows ZIP, then run `StashScanner.exe` from the extracted folder. Keep the `runtimes` folder and DLLs beside it. The app runs as a normal Windows user. [Windows setup](https://stashscanner.com/windows-setup.html) · [Startup help](STARTUP_HELP.md)

## Build from source

You need permission to build or reuse the source. Once you have permission, extract the source ZIP on a Windows x64 machine and install the x64 .NET 10 SDK specified in `global.json`. Native OCR also uses the Microsoft Visual C++ x64 Redistributable. [Source terms](LICENSE) · [SDK version](global.json) · [.NET 10 downloads](https://dotnet.microsoft.com/download/dotnet/10.0) · [Visual C++ Redistributable](https://aka.ms/vs/17/release/vc_redist.x64.exe)

From the source folder, run these commands in PowerShell.

```powershell
dotnet restore .\StashLens\StashLens.csproj -r win-x64 --locked-mode
dotnet publish .\StashLens\StashLens.csproj -c Release -r win-x64 --self-contained false --no-restore -o .\dist\StashScanner
```

Open `dist\StashScanner\StashScanner.exe`. The local build uses the installed .NET Desktop Runtime. [Full build and startup-check guide](BUILDING.md)

## Source terms

StashScanner is source-available. You can inspect the code and download and use the official compiled app. Copying, compiling, modifying or reusing the original source requires written permission, subject to GitHub’s terms and applicable law. [Source terms](LICENSE) · [Request permission](mailto:contact@stashscanner.com)

## Data and privacy

Screen recognition runs on the captured pixels on your PC. Settings, progress, caches, and diagnostic exports are local. The desktop app requests item and ammunition metadata from tarkov.dev, Goons reports from the Goons tracker, and update metadata from stashscanner.com. Optional full-resolution item recognition downloads a versioned, checksum-verified image archive. [Third-party credits](StashLens/Assets/ThirdParty/NOTICES.md)
