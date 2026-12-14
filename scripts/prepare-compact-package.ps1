param([Parameter(Mandatory=$true)][string]$PackagePath)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
$package = (Resolve-Path -LiteralPath $PackagePath).Path
$assets = Join-Path $package 'Assets'
$archive = Join-Path $assets 'library.zip'
$stream = [System.IO.File]::Open($archive, [System.IO.FileMode]::Create)
$zip = New-Object System.IO.Compression.ZipArchive($stream, [System.IO.Compression.ZipArchiveMode]::Create, $false)
try {
    foreach ($folder in @('AmmoLibrary','AmmoArtwork')) {
        $directory = Join-Path $assets $folder
        foreach ($file in (Get-ChildItem -LiteralPath $directory -File -Recurse | Sort-Object FullName)) {
            $relative = $file.FullName.Substring($assets.Length + 1).Replace('\','/')
            $entry = $zip.CreateEntry($relative, [System.IO.Compression.CompressionLevel]::Optimal)
            $entry.LastWriteTime = [DateTimeOffset]::new(1980,1,1,0,0,0,[TimeSpan]::Zero)
            $input = [System.IO.File]::OpenRead($file.FullName)
            $output = $entry.Open()
            try { $input.CopyTo($output) } finally { $output.Dispose(); $input.Dispose() }
        }
    }
} finally { $zip.Dispose(); $stream.Dispose() }
# Re-read every archived byte before removing generated loose copies.
$read = [System.IO.Compression.ZipFile]::OpenRead($archive)
try {
    foreach ($entry in $read.Entries) {
        $source = Join-Path $assets $entry.FullName
        $input = $entry.Open()
        $sha = [System.Security.Cryptography.SHA256]::Create()
        try { $digest = [BitConverter]::ToString($sha.ComputeHash($input)).Replace('-','') }
        finally { $sha.Dispose(); $input.Dispose() }
        if ($digest -ne (Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash) { throw "Archive differs from source: $($entry.FullName)" }
    }
} finally { $read.Dispose() }
foreach ($folder in @('AmmoLibrary','AmmoArtwork')) { Remove-Item -LiteralPath (Join-Path $assets $folder) -Recurse -Force }
# Target is win-x64. These are generated debug symbols / unused x86 binaries.
$x86 = Join-Path $package 'x86'
if (Test-Path -LiteralPath $x86) { Remove-Item -LiteralPath $x86 -Recurse -Force }
Get-ChildItem -LiteralPath $package -Filter '*.pdb' -File -Recurse | Remove-Item -Force
# Item recognition uses OpenCV image processing only; video decoding is unused.
Get-ChildItem -LiteralPath $package -Filter 'opencv_videoio_ffmpeg*.dll' -File -Recurse | Remove-Item -Force
$rootDlls = @(Get-ChildItem -LiteralPath $package -Filter '*.dll' -File)
if ($rootDlls.Count -ne 2 -or ($rootDlls.Name | Where-Object { $_ -notin @('libSkiaSharp.dll','OpenCvSharpExtern.dll') }).Count -gt 0) { throw 'Unexpected managed/runtime DLLs remain beside the single-file app.' }
if ((Get-ChildItem -LiteralPath $package -Directory | Where-Object Name -NotIn @('Assets','tessdata','x64')).Count -gt 0) {
    throw 'Unexpected runtime/language directory in compact package.'
}
Write-Host "Compact package prepared: $((Get-ChildItem -LiteralPath $package -File -Recurse).Count) files; all original model/artwork bytes preserved."
