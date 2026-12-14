param(
    [string]$PackagePath = (Join-Path $PSScriptRoot '..\dist\StashScanner'),
    [switch]$RequireValidSignatures
)
$ErrorActionPreference = 'Stop'
if ($env:OS -ne 'Windows_NT') { throw 'Authenticode auditing requires Windows.' }
$package = (Resolve-Path -LiteralPath $PackagePath).Path
$files = @(Get-ChildItem -LiteralPath $package -File -Recurse | Where-Object { $_.Extension -in '.exe', '.dll' })
if ($files.Count -eq 0) { throw 'The package contains no executable or DLL files.' }
$results = @($files | ForEach-Object {
    $signature = Get-AuthenticodeSignature -LiteralPath $_.FullName
    [pscustomobject]@{
        Path = $_.FullName.Substring($package.Length).TrimStart([char[]]@(92, 47))
        Status = $signature.Status.ToString()
        Publisher = if ($signature.SignerCertificate) { $signature.SignerCertificate.Subject } else { $null }
    }
})
$results | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $package 'signature-status.json') -Encoding UTF8
$unverified = @($results | Where-Object Status -ne 'Valid')
Write-Host "Authenticode: $($results.Count - $unverified.Count)/$($results.Count) PE files verify. See signature-status.json."
if ($unverified.Count -gt 0) {
    Write-Warning 'This is an unsigned or partially signed preview. Smart App Control may block it; administrator rights do not fix publisher trust.'
    if ($RequireValidSignatures) { throw 'Signed distribution rejected: one or more PE files do not have a valid Authenticode signature.' }
}
Write-Host 'Local signature verification is not a guarantee of Smart App Control reputation or enterprise-policy approval.'
