param(
    [string]$PackagePath = (Join-Path $PSScriptRoot '..\dist\StashScanner'),
    [switch]$IncludeFailureCases,
    [switch]$RequireBundledRuntime
)
$ErrorActionPreference = 'Stop'
if ($env:OS -ne 'Windows_NT') { throw 'The startup smoke test requires Windows.' }
$package = (Resolve-Path -LiteralPath $PackagePath).Path
$data = Join-Path $env:LOCALAPPDATA 'StashLens'
$evidence = Join-Path $PSScriptRoot '..\artifacts\startup'
New-Item -ItemType Directory -Path $evidence -Force | Out-Null
$exe = Join-Path $package 'StashScanner.exe'
if ([Diagnostics.FileVersionInfo]::GetVersionInfo($exe).ProductName -ne 'StashScanner') { throw 'Incorrect app product name' }
$manifestBytes = [System.Text.Encoding]::UTF8.GetString([System.IO.File]::ReadAllBytes($exe))
if ($manifestBytes -notmatch 'requestedExecutionLevel[^>]+level="asInvoker"' -or $manifestBytes -notmatch 'uiAccess="false"') {
    throw 'The published executable must request asInvoker and uiAccess=false.'
}

function Invoke-StartupCheck([string]$name, [bool]$expectSuccess, [switch]$Launcher) {
    $start = [DateTime]::UtcNow
    $arguments = @{
        WorkingDirectory = $env:TEMP
        PassThru = $true
        RedirectStandardOutput = (Join-Path $evidence "$name-stdout.txt")
        RedirectStandardError = (Join-Path $evidence "$name-stderr.txt")
    }
    if ($Launcher) {
        $arguments.FilePath = $env:ComSpec
        $arguments.ArgumentList = '/d /c call "' + (Join-Path $package 'Start-StashScanner.cmd') + '" --startup-check'
    } else {
        $arguments.FilePath = $exe
        $arguments.ArgumentList = '--startup-check'
    }
    $process = Start-Process @arguments
    if (!$process.WaitForExit(45000)) { $process.Kill(); throw "Startup check timed out: $name" }
    $process.Refresh()
    if (($process.ExitCode -eq 0) -ne $expectSuccess) { throw "Unexpected exit $($process.ExitCode): $name. See $evidence" }
    $report = Join-Path $data $(if ($Launcher) { 'last-launch.txt' } elseif ($expectSuccess) { 'last-startup.txt' } else { 'last-error.txt' })
    if (!(Test-Path -LiteralPath $report) -or (Get-Item -LiteralPath $report).LastWriteTimeUtc -lt $start) {
        throw "No new diagnostic report was written: $name"
    }
    $content = Get-Content -LiteralPath $report -Raw
    if ($expectSuccess -and $content -notmatch 'Startup check passed') { throw "No ready result: $name" }
    if ($expectSuccess -and $RequireBundledRuntime -and !$Launcher) {
        $core = Join-Path $package 'runtimes\shared\Microsoft.NETCore.App\'
        $desktop = Join-Path $package 'runtimes\shared\Microsoft.WindowsDesktop.App\'
        if ($content.IndexOf("Core runtime: $core", [StringComparison]::OrdinalIgnoreCase) -lt 0 -or
            $content.IndexOf("Desktop runtime: $desktop", [StringComparison]::OrdinalIgnoreCase) -lt 0) {
            throw "Startup did not load the packaged .NET Core and Desktop runtimes: $name"
        }
        Write-Host "PASS startup: $name loaded both .NET frameworks from runtimes"
    }
    Copy-Item -LiteralPath $report -Destination (Join-Path $evidence "$name-report.txt") -Force
    Write-Host "PASS startup: $name (exit $($process.ExitCode))"
}

$saved = @{}
foreach ($name in @('last-error.txt', 'last-startup.txt', 'last-launch.txt')) {
    $path = Join-Path $data $name
    $saved[$path] = if (Test-Path -LiteralPath $path) { [System.IO.File]::ReadAllBytes($path) } else { $null }
}
$oldNoPause = $env:STASHLENS_NO_PAUSE
$oldGuiErrors = $env:DOTNET_DISABLE_GUI_ERRORS
try {
    $env:STASHLENS_NO_PAUSE = '1'
    $env:DOTNET_DISABLE_GUI_ERRORS = '1'
    Invoke-StartupCheck 'healthy' $true
    if ($IncludeFailureCases) {
        $rejectedUnsigned = $false
        try { & (Join-Path $PSScriptRoot 'audit-windows-signatures.ps1') -PackagePath $package -RequireValidSignatures }
        catch {
            if ($_.Exception.Message -notmatch 'Signed distribution rejected') { throw }
            $rejectedUnsigned = $true
        }
        $ownSignature = Get-AuthenticodeSignature -LiteralPath (Join-Path $package 'StashScanner.exe')
        if ($ownSignature.Status -ne 'Valid' -and !$rejectedUnsigned) { throw 'The release gate accepted unsigned app code.' }
        Write-Host 'PASS startup: strict signature gate reports unsigned distribution honestly'
        foreach ($relative in @('Assets\ammo-data.json', 'Assets\library.zip', 'libSkiaSharp.dll', 'OpenCvSharpExtern.dll', 'x64\tesseract50.dll', 'tessdata\eng.traineddata', 'StashScanner.exe')) {
            $file = Join-Path $package $relative
            $backup = "$file.startup-test-backup"
            if (Test-Path -LiteralPath $backup) { throw "An earlier backup needs recovery: $backup" }
            Move-Item -LiteralPath $file -Destination $backup
            try {
                $label = [System.IO.Path]::GetFileName($relative)
                Invoke-StartupCheck "missing-$label" $false -Launcher:($relative -eq 'StashScanner.exe')
            } finally { Move-Item -LiteralPath $backup -Destination $file }
        }
        Invoke-StartupCheck 'healthy-after-failures' $true
    }
} finally {
    $env:STASHLENS_NO_PAUSE = $oldNoPause
    $env:DOTNET_DISABLE_GUI_ERRORS = $oldGuiErrors
    foreach ($path in $saved.Keys) {
        if ($null -ne $saved[$path]) { [System.IO.File]::WriteAllBytes($path, $saved[$path]) }
        elseif (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path }
    }
}
Write-Host 'Windows startup checks passed. This does not test Smart App Control enforcement or game overlays.'
