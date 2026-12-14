# StashScanner Windows x64 package

Extract the complete ZIP and open `StashScanner.exe` from that folder. The **Microsoft .NET 10 Desktop Runtime (x64)** is included in `runtimes`. Keep that folder beside the EXE. The app runs with standard user privileges.

Native OCR also uses Microsoft's Visual C++ 2015–2022 x64 Redistributable:
https://aka.ms/vs/17/release/vc_redist.x64.exe

Keep the complete package. `libSkiaSharp.dll` decodes images; `OpenCvSharpExtern.dll` runs full-resolution item recognition; `x64` contains the two
native OCR libraries; `tessdata` contains English OCR data. `Assets/library.zip`
holds the original model, provenance and full-resolution artwork without lossy
recompression. It is verified and cached under `%LOCALAPPDATA%\StashLens\asset-cache`
on first use. User settings remain under `%LOCALAPPDATA%\StashLens`.

Unused x86 OCR binaries, debug symbols and application language packs are omitted.
The app UI is English. No misleading language selector is supplied for untranslated UI.
Windows publisher/security policy is unchanged; see STARTUP_HELP.md if it blocks a file.

Item Values downloads the checksum-verified full-resolution item image data once (97 MiB), or uses an existing item-image folder selected in Recognition data & setup. Images stay in the per-user cache, outside the app package. Inspection-name scanning remains available without this download. Windows 10 version 2004 or later is required for capture exclusion without hiding the control window.

Preview22 enables detailed testing logs, including full-resolution captured game screens, under `%LOCALAPPDATA%\StashLens\diagnostics\item-scans`. The rolling history retains 40 scan logs and up to 24 MiB of recent screenshots (the newest full-quality image is always retained). Use Item Values → Save last scan for support to export recent attempts. No upload occurs automatically; logging can be turned off under Recognition data & setup.
