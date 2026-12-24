# Offline acceptance checks against a real release ZIP and a previous portable build.
param(
    [Parameter(Mandatory)][string]$Package,
    [Parameter(Mandatory)][string]$Previous
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem
$source = [IO.File]::ReadAllText((Resolve-Path -LiteralPath "$PSScriptRoot\..\install.ps1").Path)
$packagePath = (Resolve-Path -LiteralPath $Package).Path
$oldPackage = (Resolve-Path -LiteralPath $Previous).Path
$testRoot = Join-Path ([IO.Path]::GetTempPath()) ('Sable test ' + [guid]::NewGuid().ToString('N'))
$target = Join-Path $testRoot 'Existing copy'
$fresh = Join-Path $testRoot 'fresh custom'
$shortcutRoot = Join-Path $testRoot 'shortcuts'
$settingsRoot = Join-Path $testRoot 'settings'
$launches = [Collections.Generic.List[string]]::new()
$asset = [pscustomobject]@{
    label = 'Sable build 0'
    name = [IO.Path]::GetFileName($packagePath)
    digest = 'sha256:' + (Get-FileHash -LiteralPath $packagePath).Hash
    size = [IO.FileInfo]::new($packagePath).Length
}
$tag = $asset.name.Replace('Sable-', '').Replace('-win-x64.zip', '')
$updated = Join-Path $testRoot "Sable $tag"
$signatureAsset = [pscustomobject]@{ name = "$($asset.name).sig"; size = 64 }
$fixture = [pscustomobject]@{ tag_name = $tag; draft = $false; prerelease = $false; assets = @($asset,$signatureAsset) }
# Replace the source pin only in an isolated copy of the script. Never write a private key.
$signingKey = [Security.Cryptography.ECDsaCng]::new(256)
$signer = "$PSScriptRoot\..\tools\Sign-Release.ps1"
$testPin = & $signer -SigningKey $signingKey -ShowPublicKey
$pinLine = [regex]::Match($source, '(?m)^    \$releasePublicKey = ''[^'']*''').Value
if (!$pinLine) { throw 'Missing release key declaration.' }
$source = $source.Replace($pinLine, "    `$releasePublicKey = '$testPin'")
$versionToSign = [version]($tag.Substring(1) + '.0')
$downloads = [Collections.Generic.List[string]]::new()
function Invoke-RestMethod {
    param($Uri,$Headers,$TimeoutSec,[switch]$UseBasicParsing)
    if ($Uri -cne 'https://api.github.com/repos/odxxt/Sable/releases/latest') { throw "Unexpected metadata URL $Uri" }
    return $fixture
}
$text = $source.Replace("[Environment]::GetFolderPath('MyDocuments')", '$documentsRoot').
    Replace("[Environment]::GetFolderPath('LocalApplicationData')", '$settingsRoot').
    Replace('function Get-SableShortcutRoots {', 'function Get-SableShortcutRoots { $shortcutRoot; return;').
    Replace('function Save-SableDownload($Release, [string]$Path) {', @'
function Save-SableDownload($Release, [string]$Path) {
        $downloads.Add($Release.Url)
        if ($Release.Url -ceq "https://github.com/odxxt/Sable/releases/download/$tag/$($asset.name).sig" -and $Release.Size -eq 64) {
            [IO.File]::WriteAllBytes($Path, $testSignature)
            return
        }
        if ($Release.Url -cne "https://github.com/odxxt/Sable/releases/download/$tag/$($asset.name)") { throw 'Unexpected package URL' }
        [IO.File]::Copy($packagePath, $Path)
        return
'@)
$installer = [scriptblock]::Create($text)
function Get-Process { param($Name,$ErrorAction) }
function Get-ItemProperty { param($LiteralPath,$Name,$ErrorAction) @{SableLatch=$script:startup} }
function Set-ItemProperty { param($LiteralPath,$Name,$Value) $script:startup=$Value }
function Start-Process {
    param($FilePath,$ArgumentList,$WorkingDirectory)
    if ([IO.Path]::GetFileName($FilePath) -eq 'explorer.exe' -and $ArgumentList -ne ('"' + $fresh + '"')) { throw 'Explorer opened the wrong folder.' }
    if ([IO.Path]::GetFileName($FilePath) -eq 'Sable.exe' -and $WorkingDirectory -ne $fresh) { throw 'Unexpected launch folder.' }
    $launches.Add([IO.Path]::GetFileName($FilePath))
}
function Assert-Installer([bool]$Ok,[string]$Label) {
    if (!$Ok) { throw "FAIL $Label" }
    Write-Output "PASS $Label"
}
function Assert-Rejection([scriptblock]$Operation,[string]$Expected) {
    try { & $Operation | Out-Null }
    catch {
        if ($_.Exception.Message -notmatch $Expected) { throw }
        Write-Output "PASS rejected $Expected"
        return
    }
    throw "FAIL accepted $Expected"
}
try {
    [void][IO.Directory]::CreateDirectory($testRoot)
    $localPackage = Join-Path $testRoot $asset.name
    [IO.File]::Copy($packagePath, $localPackage)
    & $signer -SigningKey $signingKey -Package $localPackage -Version $versionToSign
    $testSignature = [IO.File]::ReadAllBytes("$localPackage.sig")
    $originalSignature = $testSignature.Clone()
    [void][IO.Directory]::CreateDirectory($shortcutRoot)
    $documentsRoot = Join-Path $testRoot 'Documents'
    [void][IO.Directory]::CreateDirectory($documentsRoot)
    $trusted = Join-Path $testRoot 'trusted.ps1'
    [IO.File]::WriteAllText($trusted, $source)
    Assert-Rejection { & $trusted -SableAction verify -Package $localPackage -PackageVersion $versionToSign } 'Packaged installer differs'
    $zip = [IO.Compression.ZipFile]::Open($localPackage, 'Update')
    try {
        $zip.GetEntry('install.ps1').Delete()
        [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $trusted, 'install.ps1')
    } finally { $zip.Dispose() }
    [IO.File]::Delete("$localPackage.sig")
    $standalone = Join-Path $testRoot 'install.ps1'
    [IO.File]::Copy($trusted,$standalone)
    $sourceArchive = Join-Path $testRoot "Sable-$tag-source.zip"
    [IO.File]::WriteAllText($sourceArchive,'synthetic source bytes')
    $sums = Join-Path $testRoot "SHA256SUMS-$tag.txt"
    $lines = foreach ($path in $localPackage,$sourceArchive,$standalone) {
        (Get-FileHash -LiteralPath $path).Hash.ToLowerInvariant() + '  ' + [IO.Path]::GetFileName($path)
    }
    [IO.File]::WriteAllText($sums, ($lines -join "`n") + "`n", [Text.Encoding]::ASCII)
    [void][IO.Directory]::CreateDirectory("$sums.sig")
    Assert-Rejection { & $signer -SigningKey $signingKey -Package $localPackage -Version $versionToSign -Bundle } 'denied|exists|access'
    Assert-Installer (![IO.File]::Exists("$localPackage.sig")) 'failed bundle signing removed only the partial signature'
    [IO.Directory]::Delete("$sums.sig")
    & $signer -SigningKey $signingKey -Package $localPackage -Version $versionToSign -Bundle
    $verified = & $trusted -SableAction verify -Package $localPackage -PackageVersion $versionToSign -VerifyBundle
    Assert-Installer ($verified -like "Verified Sable $versionToSign.*") 'offline release verification uses the pinned key, packaged helper and executable version'
    Assert-Rejection { & $trusted -VerifyBundle } 'require -SableAction verify'
    $goodSig = [IO.File]::ReadAllBytes("$sums.sig")
    [IO.File]::WriteAllBytes("$sums.sig", [byte[]]::new(63))
    Assert-Rejection { & $trusted -SableAction verify -Package $localPackage -PackageVersion $versionToSign -VerifyBundle } 'Invalid checksum manifest size'
    [IO.File]::WriteAllBytes("$sums.sig", $originalSignature)
    Assert-Rejection { & $trusted -SableAction verify -Package $localPackage -PackageVersion $versionToSign -VerifyBundle } 'Invalid release signature'
    [IO.File]::WriteAllBytes("$sums.sig", $goodSig)
    [IO.File]::AppendAllText($sourceArchive,'changed')
    Assert-Rejection { & $trusted -SableAction verify -Package $localPackage -PackageVersion $versionToSign -VerifyBundle } 'do not match signed checksums'
    [IO.File]::WriteAllText($sourceArchive,'synthetic source bytes')
    [IO.File]::AppendAllText($standalone,'changed')
    Assert-Rejection { & $trusted -SableAction verify -Package $localPackage -PackageVersion $versionToSign -VerifyBundle } 'do not match signed checksums'
    [IO.File]::Copy($trusted,$standalone,$true)
    [IO.File]::AppendAllText($sums,'changed')
    Assert-Rejection { & $trusted -SableAction verify -Package $localPackage -PackageVersion $versionToSign -VerifyBundle } 'Invalid release signature'
    $otherBuild = [version]($tag.Substring(1) + '.1')
    Assert-Rejection { & $trusted -SableAction verify -Package $localPackage -PackageVersion $otherBuild } 'Invalid release signature'
    [IO.File]::Delete("$localPackage.sig")
    & $signer -SigningKey $signingKey -Package $localPackage -Version $otherBuild
    Assert-Rejection { & $trusted -SableAction verify -Package $localPackage -PackageVersion $otherBuild } 'Executable version does not match'
    [IO.Compression.ZipFile]::ExtractToDirectory($oldPackage, $target)
    $canaries = @('Sable-data/vault.sable','Sable-data/attachments/a.sableblob','Sable-data/modules/example/manifest.json',
        'SableLatch-data/vault.sable','SableLatch-data/host.json','personal.txt','backups/old.sablebackup','update-notifications.enabled')
    foreach ($name in $canaries) {
        $path = Join-Path $target $name
        [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($path))
        [IO.File]::WriteAllText($path, "preserve $name")
    }
    $original = (Get-FileHash -LiteralPath "$target\Sable.exe").Hash
    $script:startup = '"' + "$target\Sable.exe" + '" --tray --data-dir "' + "$target\SableLatch-data" + '"'
    $oldStartup = $script:startup
    $shell = New-Object -ComObject WScript.Shell
    $linkPath = Join-Path $shortcutRoot 'My Sable.lnk'
    $link = $shell.CreateShortcut($linkPath)
    $link.TargetPath = "$target\Sable.exe"
    $link.WorkingDirectory = $target
    $link.Arguments = '--tray --data-dir "' + "$target\SableLatch-data" + '"'
    $link.Save()
    $fixture.prerelease = $true
    Assert-Rejection { & $installer -InstallDir $target } 'invalid stable release'
    $fixture.prerelease = $false
    $fixture.tag_name = 'v9.9.1'
    Assert-Rejection { & $installer -InstallDir $target } 'predates'
    $fixture.tag_name = $tag
    $fixture.assets = @($asset)
    Assert-Rejection { & $installer -InstallDir $target } 'Missing or invalid release signature'
    $fixture.assets = @($asset,$signatureAsset,$signatureAsset)
    Assert-Rejection { & $installer -InstallDir $target } 'Missing or invalid release signature'
    $fixture.assets = @($asset,$signatureAsset)
    $noKey = [scriptblock]::Create($text.Replace($testPin,''))
    Assert-Rejection { & $noKey -InstallDir $target } 'No release key enrolled'
    $wrongKey = [Security.Cryptography.ECDsaCng]::new(256)
    try {
        $otherPin = & $signer -SigningKey $wrongKey -ShowPublicKey
        $incorrect = [scriptblock]::Create($text.Replace($testPin,$otherPin))
        Assert-Rejection { & $incorrect -InstallDir $target } 'Invalid release signature'
    } finally { $wrongKey.Dispose() }
    $testSignature[0] = $testSignature[0] -bxor 1
    Assert-Rejection { & $installer -InstallDir $target } 'Invalid release signature'
    $testSignature = [byte[]]::new(63)
    Assert-Rejection { & $installer -InstallDir $target } 'Invalid release signature size'
    $testSignature = [byte[]]::new(65)
    Assert-Rejection { & $installer -InstallDir $target } 'Invalid release signature size'
    $testSignature = $originalSignature
    $asset.label = 'Sable build 1'
    Assert-Rejection { & $installer -InstallDir $target } 'Invalid release signature'
    $asset.label = $null # GitHub shows the real filename when build zero has no label.
    $oldHash = $env:SABLE_UPDATE_HASH
    $oldVersion = $env:SABLE_UPDATE_VERSION
    try {
        $env:SABLE_UPDATE_HASH = $asset.digest.Substring(7)
        $env:SABLE_UPDATE_VERSION = $otherBuild.ToString()
        Assert-Rejection { & $installer -InstallDir $target -SableAction about-update } 'Release changed'
    } finally {
        $env:SABLE_UPDATE_HASH = $oldHash
        $env:SABLE_UPDATE_VERSION = $oldVersion
    }
    $asset.size++
    Assert-Rejection { & $installer -InstallDir $target } 'Invalid release signature'
    $asset.size--
    $correctHash = $asset.digest
    $asset.digest = 'sha256:' + ('0' * 64)
    Assert-Rejection { & $installer -InstallDir $target } 'Invalid release signature'
    $asset.digest = $correctHash
    Assert-Installer (!@($downloads | Where-Object { !$_.EndsWith('.sig') }).Count) 'invalid signatures stop before ZIP download'
    $validPackage = $packagePath
    $packagePath = Join-Path $testRoot 'mismatch.zip'
    [IO.File]::WriteAllText($packagePath, 'mismatch')
    Assert-Rejection { & $installer -InstallDir $target } 'failed SHA-256'
    $packagePath = $validPackage
    Assert-Installer ((Get-FileHash -LiteralPath "$target\Sable.exe").Hash -eq $original -and !$launches.Count) 'signature failures preserve existing app and launch nothing'
    Assert-Rejection { & $installer -InstallDir $testRoot } 'unrelated files'
    $held = [IO.File]::Open("$target\Sable.exe", 'Open', 'Read', 'Read')
    try { Assert-Rejection { & $installer -InstallDir $target } 'Exit Sable' }
    finally { $held.Dispose() }
    $held = [IO.File]::Open("$target\Sable.dll", 'Open', 'Read', 'Read')
    try { Assert-Rejection { & $installer -InstallDir $target } 'used by another process|being used|access|Move' }
    finally { $held.Dispose() }
    Assert-Installer ((Get-FileHash -LiteralPath "$target\Sable.exe").Hash -eq $original) 'old executable restored after a failed file replacement'
    Assert-Installer ($script:startup -ceq $oldStartup -and $shell.CreateShortcut($linkPath).TargetPath -eq "$target\Sable.exe") 'startup and shortcut restored'
    [void][IO.Directory]::CreateDirectory($updated)
    Assert-Rejection { & $installer -InstallDir $target -SableAction update -NoLaunch } 'already exists'
    [IO.Directory]::Delete($updated)
    & $installer -InstallDir $target -SableAction update -NoLaunch
    Assert-Installer (![IO.Directory]::Exists($target)) 'old application folder moved'
    foreach ($name in $canaries) {
        Assert-Installer ([IO.File]::ReadAllText((Join-Path $updated $name)) -ceq "preserve $name") "preserved $name"
    }
    Assert-Installer ($shell.CreateShortcut($linkPath).TargetPath -eq "$updated\Sable.exe" -and
        $shell.CreateShortcut($linkPath).Arguments -like "*$updated\SableLatch-data*" -and
        $script:startup -like "*$updated\SableLatch-data*") 'migrated shortcut, startup and data arguments'
    Assert-Installer ((& $installer -InstallDir $updated -SableAction version) -eq "Sable $tag (build 0)") 'version after update'
    $same = & $installer -InstallDir $updated
    Assert-Installer ($same -match 'already up to date' -and !$launches.Count) 'repeat installation is a no-op'
    $interrupted = Join-Path $testRoot 'interrupted'
    $old = Join-Path $interrupted 'Sable v9.9.1'
    $new = Join-Path $interrupted "Sable $tag"
    $stage = Join-Path $interrupted ('.sable-stage-' + [guid]::NewGuid().ToString('N'))
    [void][IO.Directory]::CreateDirectory((Join-Path $stage 'previous'))
    [IO.Compression.ZipFile]::ExtractToDirectory($oldPackage, $new)
    [IO.File]::Copy("$new\Sable.exe", "$stage\previous\Sable.exe")
    [IO.File]::WriteAllText("$new\Sable.exe", 'interrupted replacement')
    [IO.File]::WriteAllText("$new\untouched.txt", 'keep this file')
    $journal = Join-Path $stage 'migration.bin'
    $plan = @{ Old=$old; New=$new; Original=@('Sable.exe'); Files=@('Sable.exe'); Links=@() }
    if ($PSVersionTable.PSEdition -eq 'Desktop') { Add-Type -AssemblyName System.Security }
    [IO.File]::WriteAllBytes($journal, [Security.Cryptography.ProtectedData]::Protect(
        [Text.Encoding]::UTF8.GetBytes(($plan | ConvertTo-Json)),
        [Text.Encoding]::UTF8.GetBytes($journal.ToUpperInvariant()),
        [Security.Cryptography.DataProtectionScope]::CurrentUser))
    $recovered = & $installer -InstallDir $old -SableAction version
    $previousVersion = [version][Diagnostics.FileVersionInfo]::GetVersionInfo("$old\Sable.exe").FileVersion
    Assert-Installer ($recovered -like "Sable v$($previousVersion.ToString(3))*" -and ![IO.Directory]::Exists($new) -and
        [IO.File]::ReadAllText("$old\untouched.txt") -eq 'keep this file') 'recovered an interrupted folder move and partial replacement'
    # Exercise the pasted one-liner in an isolated scope using a disposable Documents location.
    $script:startup = $null
    [IO.File]::Delete((Join-Path $settingsRoot 'Sable\last-installation'))
    $fresh = Join-Path $documentsRoot "Sable $tag"
    & { $text | Invoke-Expression }
    Assert-Installer (($launches -join ',') -eq 'explorer.exe,Sable.exe') 'first install opens Explorer and Sable exactly once'
    Assert-Installer (![IO.File]::Exists("$fresh\update-notifications.disabled")) 'automatic checks default to on'
    Push-Location $updated
    try {
        Assert-Rejection { & { $text | Invoke-Expression } } 'multiple Sable folders'
        [IO.File]::Delete((Join-Path $settingsRoot 'Sable\last-installation'))
        $other = $text.Replace('$documentsRoot', '(Join-Path $testRoot "other")')
        $detected = & { $other | Invoke-Expression }
        Assert-Installer ($detected -match 'already up to date' -and $detected -match [regex]::Escape($updated)) 'detect portable copy in current folder'
    } finally { Pop-Location }
    & $installer -InstallDir $fresh -SableAction notify-off
    Assert-Installer ([IO.File]::Exists("$fresh\update-notifications.disabled")) 'opt out'
    & $installer -InstallDir $fresh -SableAction notify-on
    Assert-Installer (![IO.File]::Exists("$fresh\update-notifications.disabled")) 'opt in again'
    $unsafePackage = Join-Path $testRoot 'unsafe.zip'
    $bad = [IO.Compression.ZipFile]::Open($unsafePackage,'Create')
    try { [void]$bad.CreateEntry('Sable-data/vault.sable') } finally { $bad.Dispose() }
    $packagePath = $unsafePackage
    $asset.digest = 'sha256:' + (Get-FileHash -LiteralPath $packagePath).Hash
    $asset.size = [IO.FileInfo]::new($packagePath).Length
    [IO.File]::Delete("$localPackage.sig")
    [IO.File]::Copy($packagePath, $localPackage, $true)
    & $signer -SigningKey $signingKey -Package $localPackage -Version $versionToSign
    $testSignature = [IO.File]::ReadAllBytes("$localPackage.sig")
    Assert-Rejection { & $installer -InstallDir (Join-Path $testRoot 'bad') } 'Unexpected release entry'
} finally {
    $signingKey.Dispose()
    if ([IO.Directory]::Exists($testRoot)) { [IO.Directory]::Delete($testRoot, $true) }
}
