# Offline acceptance checks against a real release ZIP and a previous portable build.
param(
    [Parameter(Mandatory)][string]$Package,
    [Parameter(Mandatory)][string]$Previous
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem
$installer = (Resolve-Path -LiteralPath "$PSScriptRoot\..\install.ps1").Path
$packagePath = (Resolve-Path -LiteralPath $Package).Path
$oldPackage = (Resolve-Path -LiteralPath $Previous).Path
$testRoot = Join-Path ([IO.Path]::GetTempPath()) ('Sable test ' + [guid]::NewGuid().ToString('N'))
$target = Join-Path $testRoot 'Existing copy'
$fresh = Join-Path $testRoot 'Sable'
$launches = [Collections.Generic.List[string]]::new()
$asset = [pscustomobject]@{
    label = 'Sable build 1'
    name = [IO.Path]::GetFileName($packagePath)
    digest = 'sha256:' + (Get-FileHash -LiteralPath $packagePath).Hash
    size = [IO.FileInfo]::new($packagePath).Length
}
$tag = $asset.name.Replace('Sable-', '').Replace('-win-x64.zip', '')
$fixture = [pscustomobject]@{ tag_name = $tag; draft = $false; prerelease = $false; assets = @($asset) }
function Invoke-RestMethod {
    param($Uri,$Headers,$TimeoutSec,[switch]$UseBasicParsing)
    if ($Uri -cne 'https://api.github.com/repos/odxxt/Sable/releases/latest') { throw "Unexpected metadata URL $Uri" }
    return $fixture
}
function Invoke-WebRequest {
    param($Uri,$OutFile,$TimeoutSec,[switch]$UseBasicParsing)
    if ($Uri -cne "https://github.com/odxxt/Sable/releases/download/$tag/$($asset.name)") { throw "Unexpected asset URL $Uri" }
    [IO.File]::Copy($packagePath, $OutFile)
}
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
    [IO.Compression.ZipFile]::ExtractToDirectory($oldPackage, $target)
    $canaries = @('Sable-data/vault.sable','Sable-data/attachments/a.sableblob','Sable-data/modules/example/manifest.json',
        'SableLatch-data/vault.sable','SableLatch-data/host.json','personal.txt','backups/old.sablebackup','update-notifications.enabled')
    foreach ($name in $canaries) {
        $path = Join-Path $target $name
        [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($path))
        [IO.File]::WriteAllText($path, "preserve $name")
    }
    $original = (Get-FileHash -LiteralPath "$target\Sable.exe").Hash
    $fixture.prerelease = $true
    Assert-Rejection { & $installer -InstallDir $target } 'invalid stable release'
    $fixture.prerelease = $false
    $correctHash = $asset.digest
    $asset.digest = 'sha256:' + ('0' * 64)
    Assert-Rejection { & $installer -InstallDir $target } 'failed SHA-256'
    $asset.digest = $correctHash
    Assert-Rejection { & $installer -InstallDir $testRoot } 'unrelated files'
    $held = [IO.File]::Open("$target\Sable.exe", 'Open', 'Read', 'Read')
    try { Assert-Rejection { & $installer -InstallDir $target } 'Exit Sable' }
    finally { $held.Dispose() }
    $held = [IO.File]::Open("$target\Sable.dll", 'Open', 'Read', 'Read')
    try { Assert-Rejection { & $installer -InstallDir $target } 'used by another process|being used|access|Move' }
    finally { $held.Dispose() }
    Assert-Installer ((Get-FileHash -LiteralPath "$target\Sable.exe").Hash -eq $original) 'old executable restored after a failed file replacement'
    & $installer -InstallDir $target -SableAction update -NoLaunch
    foreach ($name in $canaries) {
        Assert-Installer ([IO.File]::ReadAllText((Join-Path $target $name)) -ceq "preserve $name") "preserved $name"
    }
    Assert-Installer ((& $installer -InstallDir $target -SableAction version) -eq "Sable $tag (build 1)") 'version after update'
    $same = & $installer -InstallDir $target
    Assert-Installer ($same -match 'already up to date' -and !$launches.Count) 'repeat installation is a no-op'
    # Exercise the pasted one-liner in an isolated scope using a disposable Documents location.
    $text = [IO.File]::ReadAllText($installer).Replace("[Environment]::GetFolderPath('MyDocuments')", '$testRoot')
    $text = $text.Replace("[Environment]::GetFolderPath('LocalApplicationData')", '$testRoot')
    function Get-Process { param($Name,$ErrorAction) }
    function Get-ItemProperty { param($LiteralPath,$Name,$ErrorAction) }
    & { $text | Invoke-Expression }
    Assert-Installer (($launches -join ',') -eq 'explorer.exe,Sable.exe') 'first install opens Explorer and Sable exactly once'
    Assert-Installer (![IO.File]::Exists("$fresh\update-notifications.enabled")) 'notifications default to off'
    Push-Location $target
    try {
        Assert-Rejection { & { $text | Invoke-Expression } } 'multiple Sable folders'
        $other = $text.Replace('$testRoot', '(Join-Path $testRoot "other")')
        $detected = & { $other | Invoke-Expression }
        Assert-Installer ($detected -match 'already up to date' -and $detected -match [regex]::Escape($target)) "detect portable copy in current folder ($detected)"
    } finally { Pop-Location }
    & $installer -InstallDir $fresh -SableAction notify-on
    Assert-Installer ([IO.File]::Exists("$fresh\update-notifications.enabled")) 'opt in'
    & $installer -InstallDir $fresh -SableAction notify-off
    Assert-Installer (![IO.File]::Exists("$fresh\update-notifications.enabled")) 'opt out'
    $unsafePackage = Join-Path $testRoot 'unsafe.zip'
    $bad = [IO.Compression.ZipFile]::Open($unsafePackage,'Create')
    try { [void]$bad.CreateEntry('Sable-data/vault.sable') } finally { $bad.Dispose() }
    $packagePath = $unsafePackage
    $asset.digest = 'sha256:' + (Get-FileHash -LiteralPath $packagePath).Hash
    $asset.size = [IO.FileInfo]::new($packagePath).Length
    Assert-Rejection { & $installer -InstallDir (Join-Path $testRoot 'bad') } 'Unexpected release entry'
} finally {
    if ([IO.Directory]::Exists($testRoot)) { [IO.Directory]::Delete($testRoot, $true) }
}
