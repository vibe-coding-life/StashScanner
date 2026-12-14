# Build StashScanner on Windows

Get written permission before compiling the original source. [Source terms](LICENSE) · [Request permission](mailto:contact@stashscanner.com)

Use a Windows x64 machine and install the x64 .NET 10 SDK specified in `global.json`. Download and extract the source ZIP for the release you want to build. [SDK version](global.json) · [.NET 10 downloads](https://dotnet.microsoft.com/download/dotnet/10.0) · [Releases](https://github.com/vibe-coding-life/StashScanner/releases) The SDK includes the desktop runtime used to run a framework-dependent build. Native OCR also uses the [Microsoft Visual C++ x64 Redistributable](https://aka.ms/vs/17/release/vc_redist.x64.exe).

## Compile and run

From the repository root in PowerShell, restore the locked dependencies and publish the desktop project.

```powershell
dotnet restore .\StashLens\StashLens.csproj -r win-x64 --locked-mode
dotnet publish .\StashLens\StashLens.csproj -c Release -r win-x64 --self-contained false --no-restore -o .\dist\StashScanner
```

Keep the full output directory together. Run `.\dist\StashScanner\StashScanner.exe` or use the `Start-StashScanner.cmd` launcher beside it. The launcher writes startup diagnostics under `%LOCALAPPDATA%\StashLens`. [Startup help](STARTUP_HELP.md)

## Verify the build

Run the startup check from the repository root after publishing.

```powershell
.\scripts\test-windows-startup.ps1 -PackagePath .\dist\StashScanner
```

The check starts WPF, opens the bundled asset library and loads native image decoding and OCR. GitHub Actions runs the same steps on Windows. To try inventory capture and overlays, launch the app on Windows with Tarkov open and use the controls in each tool.

## Project layout

- `StashLens` holds the WPF interface, screen capture, overlays, and native OCR and image matching.
- `StashLens.Core` holds the catalogue, recognition rules, and data and update handling.
- `StashLens/Assets` and `StashLens/tessdata` supply the bundled runtime data. The optional full-resolution item library downloads on first use. [Third-party credits](StashLens/Assets/ThirdParty/NOTICES.md)
