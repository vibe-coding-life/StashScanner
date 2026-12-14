param(
    [Parameter(Mandatory=$true)][string]$SourceRoot,
    [Parameter(Mandatory=$true)][string]$OutputDirectory,
    [Parameter(Mandatory=$true)][string]$Tag
)
$ErrorActionPreference = 'Stop'
if ($env:OS -ne 'Windows_NT') { throw 'Run this script with the Windows x64 .NET SDK.' }
if ($Tag -cnotmatch '^v\d+\.\d+\.\d+(-preview\.\d+)?$') { throw "Unexpected release tag: $Tag" }

$source = (Resolve-Path -LiteralPath $SourceRoot).Path
$outputRoot = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
$destination = Join-Path $outputRoot 'StashScanner'
if (Test-Path -LiteralPath $outputRoot) { throw 'Choose a new package output directory.' }
New-Item -ItemType Directory -Path $destination | Out-Null

Push-Location -LiteralPath $source
try {
    $project = Join-Path $source 'StashLens\StashLens.csproj'
    $sdk = (Get-Command dotnet -CommandType Application).Source
    $sdkVersion = & $sdk --version
    if ($LASTEXITCODE -ne 0) { throw 'The .NET SDK is unavailable.' }
    $dotnetRoot = Split-Path -Parent $sdk
    $runtimeConfig = Get-Content -LiteralPath (Join-Path $dotnetRoot "sdk\$sdkVersion\dotnet.runtimeconfig.json") -Raw | ConvertFrom-Json
    $runtime = $runtimeConfig.runtimeOptions.framework.version
    dotnet restore $project -r win-x64 --locked-mode
    if ($LASTEXITCODE -ne 0) { throw 'Dependency restore failed.' }
    dotnet publish $project -c Release -r win-x64 --self-contained false --no-restore -p:PublishSingleFile=true -p:AppHostRelativeDotNet=runtimes -p:DebugType=none -p:DebugSymbols=false -p:SatelliteResourceLanguages=en -o $destination
    if ($LASTEXITCODE -ne 0) { throw 'Publishing failed.' }

    & (Join-Path $source 'scripts\prepare-compact-package.ps1') -PackagePath $destination
    $runtimeRoot = Join-Path $destination 'runtimes'
    foreach ($relative in @(
        "host\fxr\$runtime\hostfxr.dll",
        "shared\Microsoft.NETCore.App\$runtime",
        "shared\Microsoft.WindowsDesktop.App\$runtime",
        'LICENSE.txt',
        'ThirdPartyNotices.txt'
    )) {
        $target = Join-Path $runtimeRoot $relative
        New-Item -ItemType Directory -Path (Split-Path -Parent $target) -Force | Out-Null
        Copy-Item -LiteralPath (Join-Path $dotnetRoot $relative) -Destination $target -Recurse
    }
    Copy-Item -LiteralPath (Join-Path $source 'LICENSE') -Destination (Join-Path $destination 'STASHSCANNER-TERMS.txt')

    $executable = Join-Path $destination 'StashScanner.exe'
    $version = ([Diagnostics.FileVersionInfo]::GetVersionInfo($executable).ProductVersion -split '\+')[0]
    if ("v$version" -cne $Tag) { throw "Package version $version does not match $Tag." }
    Set-Content -LiteralPath (Join-Path $destination 'build-version.txt') -Value $version -Encoding ascii -NoNewline
    & (Join-Path $source 'scripts\test-windows-startup.ps1') -PackagePath $destination -RequireBundledRuntime

    $archiveName = 'StashScanner-Windows-x64.zip'
    $archive = Join-Path $outputRoot $archiveName
    Compress-Archive -Path (Join-Path $destination '*') -DestinationPath $archive -CompressionLevel Fastest
    if ((Get-Item -LiteralPath $archive).Length -gt 256MB) { throw 'The download exceeds the updater size limit.' }
    $digest = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash.ToLowerInvariant()
    Set-Content -LiteralPath "$archive.sha256" -Value "$digest  $archiveName" -Encoding ascii
}
finally {
    Pop-Location
}
