# Starting StashScanner as a normal user

StashScanner requests `asInvoker` with `uiAccess=false`. Settings and diagnostics use the existing `%LOCALAPPDATA%\StashLens` data directory. Extract the complete runtime ZIP into a folder you own, such as `%LOCALAPPDATA%\Programs\StashScanner`, and run `StashScanner.exe` normally.

The app loads .NET from the `runtimes` folder beside the EXE. If Windows reports a missing .NET runtime, extract the complete ZIP again and launch the EXE from the extracted folder.

## Windows says a publisher or DLL was blocked

“Part of this app has been blocked … can't confirm who published StashLens.dll” is a Windows code-trust restriction, consistent with Smart App Control. It can prevent loading the main assembly before any app error handler can run. Administrator rights do not supply publisher trust. A missing `last-error.txt` in this case is expected.

The user's events3033/3077 identify policy`{0283ac0f-fff1-49ae-ada1-8a933130cad6}`. Microsoft's inbox-policy list identifies this exact GUID as **VerifiedAndReputableDesktop**, active when Smart App Control is on. This confirms the reported cause. “Enterprise signing level” is internal policy wording and does not by itself imply an enterprise-managed PC.

https://learn.microsoft.com/en-us/windows/security/application-security/application-control/app-control-for-business/operations/inbox-appcontrol-policies

Microsoft documents trusted code signing as the developer remedy. Smart App Control does not offer a per-app exception. An unsigned preview is not guaranteed to run on a device enforcing that policy. Unsigned apps can also be accepted through reputation. Earlier builds are now blocked on the reported PC too. Self-signed certificates, .NET strong names, ZIP checksums and GitHub build success do not establish a publicly trusted publisher. StashScanner runs under the device’s existing security policy.

Developer distribution needs a publicly trusted code-signing certificate or signing service for `StashScanner.exe` and its native dependencies. `scripts/sign-windows.ps1` can use an existing **CurrentUser** certificate. `scripts/audit-windows-signatures.ps1 -RequireValidSignatures` rejects unsigned or invalid PE files. Smart App Control and enterprise policy determine whether a signed build can run on a device.

Official references:

- https://learn.microsoft.com/en-us/windows/apps/develop/smart-app-control/code-signing-for-smart-app-control
- https://support.microsoft.com/en-us/windows/what-is-smart-app-control-285ea03d-fa88-4d56-882e-6698afdb7003

## Capture a launch failure

Run `Start-StashScanner.cmd` from the extracted runtime folder as a normal user. It captures application error output and the exit code, then checks for recent Code Integrity events after a failure. The console stays open on failure and shows the path to `last-launch.txt`.

If the main assembly starts, `last-startup.txt` records Starting, Ready or Failed. Managed startup/runtime failures additionally write `last-error.txt` and show a readable message before closing. A failure before the main assembly loads can only be observed outside the app.

## Build locally and diagnose

Use an ordinary PowerShell window with the .NET10 SDK10.0.401/newer10.0.4xx:

```powershell
Set-Location C:\TarkLens
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\build-windows.ps1 -Run
```

This builds from the included source on your computer; it does **not** create a trusted publisher signature or guarantee acceptance by an enforcing policy. `-ExecutionPolicy Bypass` affects only that build-script process, not Smart App Control; the script does not change system execution policy. The Windows build now checks actual WPF window initialization, offline model loading, Skia decoding and native OCR initialization before reporting success. These checks cannot reproduce your machine's security policy.

Recognition, saved F9/F10, `=>` cutoff and preferences are unchanged by this startup update.
