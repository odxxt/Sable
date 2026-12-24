# Run after a clean publish. Both archives must correspond to the same commit.
param(
    [string]$PublishDirectory = "$PSScriptRoot\..\artifacts\Sable-portable",
    [string]$OutputDirectory = "$PSScriptRoot\..\artifacts\release",
    [string]$Packages = $env:NUGET_PACKAGES
)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path "$PSScriptRoot\..").Path
$pin = [regex]::Match([IO.File]::ReadAllText("$root\install.ps1"), '(?m)^    \$releasePublicKey = ''([A-Za-z0-9+/]{96})''\r?$')
if (!$pin.Success) {
    throw 'Enroll the dedicated P-256 release public key first. See docs/RELEASE-TRUST.md.'
}
$blob = [Convert]::FromBase64String($pin.Groups[1].Value)
if ([BitConverter]::ToString($blob,0,8) -cne '45-43-53-31-20-00-00-00') { throw 'Expected a P-256 public key.' }
$public = [Security.Cryptography.CngKey]::Import($blob, [Security.Cryptography.CngKeyBlobFormat]::EccPublicBlob)
$public.Dispose()
if (!$Packages) { $Packages = Join-Path $env:USERPROFILE '.nuget\packages' }
$publish = (Resolve-Path -LiteralPath $PublishDirectory).Path
$version = [Diagnostics.FileVersionInfo]::GetVersionInfo("$publish\Sable.exe").FileVersion
$tag = 'v' + ([version]$version).ToString(3)
$commit = git -C $root rev-parse HEAD
if ($LASTEXITCODE -or !$commit) { throw 'A source checkout is required.' }
if (git -C $root status --porcelain) { throw 'Commit the release source before packaging.' }
if ([Diagnostics.FileVersionInfo]::GetVersionInfo("$publish\Sable.dll").ProductVersion -ne "$($tag.Substring(1))+$commit") {
    throw 'Rebuild from the release commit before packaging.'
}
$runtime = Get-Content -LiteralPath "$publish\Sable.runtimeconfig.json" -Raw | ConvertFrom-Json
$frameworks = $runtime.runtimeOptions.includedFrameworks
$core = ($frameworks | Where-Object name -eq 'Microsoft.NETCore.App').version
$desktop = ($frameworks | Where-Object name -eq 'Microsoft.WindowsDesktop.App').version
if (!$core -or !$desktop) { throw 'Expected a self-contained desktop publish.' }
foreach ($file in 'install.ps1','Sable.cmd') {
    if ((Get-FileHash "$publish\$file").Hash -ne (Get-FileHash "$root\$file").Hash) { throw "Rebuild $file." }
}
$documents = @{
    'LICENSE' = "$root\LICENSE"
    'CHANGELOG.md' = "$root\CHANGELOG.md"
    'THIRD-PARTY.md' = "$root\THIRD-PARTY.md"
    'INSTALL.md' = "$root\docs\INSTALL.md"
    'OFFLINE-SECURITY.md' = "$root\docs\OFFLINE-SECURITY.md"
    'ANGLESHARP-LICENSE.txt' = "$root\docs\ANGLESHARP-LICENSE.txt"
    'DOTNET-LICENSE.txt' = "$Packages\microsoft.netcore.app.runtime.win-x64\$core\LICENSE.TXT"
    'DOTNET-THIRD-PARTY-NOTICES.txt' = "$Packages\microsoft.netcore.app.runtime.win-x64\$core\THIRD-PARTY-NOTICES.TXT"
    'WINDOWSDESKTOP-LICENSE.txt' = "$Packages\microsoft.windowsdesktop.app.runtime.win-x64\$desktop\LICENSE"
}
$rootFiles = Get-ChildItem -LiteralPath $publish -File -Force
$files = @{}
foreach ($file in $rootFiles) {
    if ($file.Extension -ne '.dll' -and $file.Name -notin 'Sable.exe','createdump.exe','BOUNCYCASTLE-LICENSE.md',
        'Sable.deps.json','Sable.runtimeconfig.json','install.ps1','Sable.cmd') { throw "Unexpected publish file $file" }
    $files[$file.Name] = $file.FullName
}
foreach ($preset in 'Languages/en.json','Themes/Graphite.json','Themes/Slate.json','Themes/Obsidian.json') {
    $files[$preset] = Join-Path $publish $preset
}
$files += $documents
$output = [IO.Directory]::CreateDirectory($ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)).FullName
$portable = "Sable-$tag-win-x64.zip"
$source = "Sable-$tag-source.zip"
$checksums = "SHA256SUMS-$tag.txt"
foreach ($name in $portable,$source,$checksums,'install.ps1',"$portable.sig","$checksums.sig") {
    if (Test-Path -LiteralPath "$output\$name") { throw "Use an empty output directory. $name exists." }
}
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = [IO.Compression.ZipFile]::Open("$output\$portable", 'Create')
try {
    foreach ($name in ($files.Keys | Sort-Object)) {
        [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $files[$name], $name)
    }
} finally { $zip.Dispose() }
git -C $root archive --format=zip "--output=$output\$source" $commit
if ($LASTEXITCODE) { throw 'Source archive failed.' }
[IO.File]::Copy("$publish\install.ps1", "$output\install.ps1")
$lines = foreach ($name in $portable,$source,'install.ps1') {
    $hash = (Get-FileHash -LiteralPath "$output\$name" -Algorithm SHA256).Hash.ToLowerInvariant()
    "$hash  $name"
}
[IO.File]::WriteAllText("$output\$checksums", ($lines -join "`n") + "`n", [Text.Encoding]::ASCII)
$lines
Write-Warning "Unsigned output. Sign $portable with -Bundle and version $version before publication."
