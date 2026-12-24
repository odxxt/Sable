# Windows PowerShell 5.1 or PowerShell 7 on Windows x64.
# Use a previously authenticated copy. See docs/RELEASE-TRUST.md.
param(
    [ValidateSet('install', 'update', 'check', 'verify', 'version', 'notify-on', 'notify-off', 'about-update', 'finish-update')]
    [string]$SableAction = 'install',
    [string]$InstallDir,
    [switch]$NoLaunch,
    [string]$DataDir,
    [string]$Package,
    [version]$PackageVersion,
    [switch]$VerifyBundle
)

# Local scope also keeps functions and preferences out of an interactive iex session.
& {
    $ErrorActionPreference = 'Stop'
    $ProgressPreference = 'Continue'
    $repository = 'odxxt/Sable'
    $minimum = [version]'9.9.2'
    # Dedicated ECDSA P-256 CNG public blob. Clients verify with software, including on PCs without a TPM.
    # No environment variable, command-line switch or network response can supply this pin.
    $releasePublicKey = 'RUNTMSAAAAAQb6YxjdcJHwlsElFLQZm0a5Tb3pqTmzQ78fczcRPPU1XHnsFwQbjqxdSsYw7jLUBV7dszau2hHYsAOQXZf4JP'

    function Get-SableVersion([string]$Folder) {
        $exe = Join-Path $Folder 'Sable.exe'
        if (![IO.File]::Exists($exe)) { return }
        $info = [Diagnostics.FileVersionInfo]::GetVersionInfo($exe)
        if ($info.ProductName -ne 'Sable' -or $info.OriginalFilename -ne 'Sable.dll' -or
            $info.FileVersion -notmatch '^\d+\.\d+\.\d+\.\d+$') {
            throw "Cannot identify the Sable installation at $Folder."
        }
        return [version]$info.FileVersion
    }

    $documents = [Environment]::GetFolderPath('MyDocuments')
    $local = [Environment]::GetFolderPath('LocalApplicationData')
    $settings = Join-Path $local 'Sable'
    $runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'

    function Find-SableFolder {
        $paths = @()
        foreach ($root in @($documents, $local) | Where-Object { $_ } | Select-Object -Unique) {
            Recover-SableUpdate $root
            $paths += Join-Path $root 'Sable'
            $paths += @(Get-ChildItem -LiteralPath $root -Directory -Filter 'Sable v*' -ErrorAction SilentlyContinue |
                Where-Object Name -Match '^Sable v\d+\.\d+\.\d+$' | ForEach-Object FullName)
        }
        $lastPath = Join-Path $settings 'last-installation'
        if ([IO.File]::Exists($lastPath)) {
            $last = [IO.File]::ReadAllText($lastPath)
            if ([IO.Path]::IsPathRooted($last)) {
                Recover-SableUpdate ([IO.Path]::GetDirectoryName($last))
                $paths += $last
            }
        }
        if ($PWD.Provider.Name -eq 'FileSystem') { $paths += $PWD.Path }
        foreach ($app in Get-Process -Name Sable -ErrorAction SilentlyContinue) {
            if ($app.Path) { $paths += [IO.Path]::GetDirectoryName($app.Path) }
        }
        $startup = Get-ItemProperty -LiteralPath $runKey -Name SableLatch -ErrorAction SilentlyContinue
        if ($startup.SableLatch -match '^"([A-Z]:\\[^"]+\\Sable\.exe)"\s+--tray\b') {
            $paths += [IO.Path]::GetDirectoryName($Matches[1])
        }
        $found = @($paths | Sort-Object -Unique | Where-Object { Get-SableVersion $_ })
        if ($found.Count -gt 1) {
            throw "Found multiple Sable folders. Choose one with -InstallDir: $($found -join ', ')"
        }
        if ($found.Count -eq 1) { return $found[0] }
    }

    function Write-SableStatus([string]$Message, [long]$Received = -1, [long]$Total = -1, [long]$Speed = 0) {
        if ($fromApp) {
            $progress = @{ message = $Message; received = $Received; total = $Total; speed = $Speed }
            [Console]::WriteLine('SABLE_PROGRESS_V1 ' + ($progress | ConvertTo-Json -Compress))
        } elseif ($Received -lt 0) {
            Write-Host $Message
        } elseif ($Total -gt 0) {
            $percent = [int][Math]::Floor(100 * $Received / $Total)
            $status = '{0:N1} / {1:N1} MiB - {2:N1} MiB/s' -f ($Received / 1MB), ($Total / 1MB), ($Speed / 1MB)
            Write-Progress -Id 991 -Activity $Message -Status $status -PercentComplete $percent
        }
    }

    function Save-SableDownload($Release, [string]$Path) {
        Add-Type -AssemblyName System.Net.Http
        $client = [Net.Http.HttpClient]::new()
        $timeout = [Threading.CancellationTokenSource]::new([TimeSpan]::FromMinutes(5))
        $file = $stream = $response = $null
        $received = 0L
        $clock = [Diagnostics.Stopwatch]::StartNew()
        $last = 0L
        $message = "Downloading Sable v$($Release.Version.ToString(3)) - Windows x64"
        if ($Release.Url.EndsWith('.sig', [StringComparison]::Ordinal)) { $message = 'Downloading release signature...' }
        Write-SableStatus $message
        try {
            $headers = $client.GetAsync($Release.Url, [Net.Http.HttpCompletionOption]::ResponseHeadersRead, $timeout.Token)
            while (!$headers.Wait(250)) { Assert-SableUpdateActive }
            $response = $headers.GetAwaiter().GetResult()
            [void]$response.EnsureSuccessStatusCode()
            if ($response.RequestMessage.RequestUri.Scheme -ne 'https' -or
                ($null -ne $response.Content.Headers.ContentLength -and $response.Content.Headers.ContentLength -ne $Release.Size)) {
                throw 'The release response does not match the expected size or protocol.'
            }
            $stream = $response.Content.ReadAsStreamAsync().GetAwaiter().GetResult()
            $file = [IO.File]::Open($Path, 'CreateNew')
            $buffer = [byte[]]::new(128KB)
            while ($true) {
                $pending = $stream.ReadAsync($buffer, 0, $buffer.Length, $timeout.Token)
                while (!$pending.Wait(250)) {
                    $timeout.Token.ThrowIfCancellationRequested()
                    Assert-SableUpdateActive
                    Write-SableStatus $message $received $Release.Size 0
                }
                $count = $pending.GetAwaiter().GetResult()
                if (!$count) { break }
                $received += $count
                if ($received -gt $Release.Size) { throw 'The release download exceeds its expected size.' }
                $file.Write($buffer, 0, $count)
                if ($clock.ElapsedMilliseconds - $last -ge 250) {
                    Write-SableStatus $message $received $Release.Size ([long]($received / [Math]::Max(1, $clock.Elapsed.TotalSeconds)))
                    $last = $clock.ElapsedMilliseconds
                }
            }
            Write-SableStatus $message $received $Release.Size 0
        } finally {
            foreach ($resource in $file,$stream,$response,$client,$timeout) { if ($resource) { $resource.Dispose() } }
            if (!$fromApp) { Write-Progress -Id 991 -Activity $message -Completed }
        }
    }

    function Assert-SableUpdateActive {
        if ($cancelSignal -and $cancelSignal.WaitOne(0)) { throw 'Update cancelled.' }
    }

    function Get-SableRelease {
        $headers = @{ Accept = 'application/vnd.github+json'; 'User-Agent' = 'Sable-Portable-Installer' }
        $release = Invoke-RestMethod -UseBasicParsing -Uri "https://api.github.com/repos/$repository/releases/latest" -Headers $headers -TimeoutSec 30
        $tag = $release.tag_name
        if ($release.draft -isnot [bool] -or $release.prerelease -isnot [bool] -or
            $release.draft -or $release.prerelease -or $tag -isnot [string] -or
            $tag -cnotmatch '\Av(0|[1-9][0-9]{0,4})\.(0|[1-9][0-9]{0,4})\.(0|[1-9][0-9]{0,4})\z') {
            throw 'GitHub returned an invalid stable release.'
        }
        $version = [version]$tag.Substring(1)
        if ($version -lt $minimum) { throw "Latest release $tag predates the standalone updater. Try again later." }
        $name = "Sable-$tag-win-x64.zip"
        $assets = @($release.assets | Where-Object { $_.name -ceq $name })
        if ($assets.Count -ne 1 -or $assets[0].digest -isnot [string] -or $assets[0].digest -cnotmatch '\Asha256:[a-fA-F0-9]{64}\z' -or
            ($assets[0].size -isnot [int] -and $assets[0].size -isnot [long]) -or
            $assets[0].size -le 0 -or $assets[0].size -gt 256MB) {
            throw "Missing or invalid Windows package or SHA-256 digest for $tag."
        }
        $build = 0
        if ($assets[0].label -cmatch '\ASable build (0|[1-9][0-9]{0,4})\z') { $build = [int]$Matches[1] }
        elseif ($assets[0].label) { throw 'Invalid Sable build label.' }
        if ([Math]::Max([Math]::Max($version.Major,$version.Minor),[Math]::Max($version.Build,$build)) -gt 65535) {
            throw 'Invalid Windows version.'
        }
        $signatures = @($release.assets | Where-Object { $_.name -ceq "$name.sig" })
        return [pscustomobject]@{
            Version = [version]"$version.$build"
            Url = "https://github.com/$repository/releases/download/$tag/$name"
            Hash = $assets[0].digest.Substring(7).ToLowerInvariant()
            Size = [long]$assets[0].size
            HasSignature = $signatures.Count -eq 1 -and $signatures[0].size -eq 64
        }
    }

    function Assert-SableSignature($Release, [byte[]]$Signature) {
        $file = "Sable-v$($Release.Version.ToString(3))-win-x64.zip"
        $size = $Release.Size.ToString([Globalization.CultureInfo]::InvariantCulture)
        $message = "Sable/release/v1`nstable`n$file`n$($Release.Version)`n$size`n$($Release.Hash)`n"
        Assert-SableSignedBytes ([Text.Encoding]::ASCII.GetBytes($message)) $Signature
    }

    function Assert-SableSignedBytes([byte[]]$MessageBytes, [byte[]]$Signature) {
        if (!$releasePublicKey) { throw 'No release key enrolled. This preview cannot install updates.' }
        if ($Signature.Length -ne 64) { throw 'Invalid release signature size.' }
        $blob = [Convert]::FromBase64String($releasePublicKey)
        if ($blob.Length -ne 72 -or [BitConverter]::ToString($blob,0,8) -cne '45-43-53-31-20-00-00-00') {
            throw 'Invalid pinned release key.'
        }
        $key = [Security.Cryptography.CngKey]::Import($blob, [Security.Cryptography.CngKeyBlobFormat]::EccPublicBlob,
            [Security.Cryptography.CngProvider]::MicrosoftSoftwareKeyStorageProvider)
        $verifier = $null
        try {
            $verifier = [Security.Cryptography.ECDsaCng]::new($key)
            $verifier.HashAlgorithm = [Security.Cryptography.CngAlgorithm]::Sha256
            if (!$verifier.VerifyData($MessageBytes, $Signature)) {
                throw 'Invalid release signature. No update was installed.'
            }
        } finally {
            if ($verifier) { $verifier.Dispose() }
            $key.Dispose()
        }
    }

    function Assert-SablePath([string]$Path) {
        if (Test-Path -LiteralPath $Path) {
            $item = Get-Item -LiteralPath $Path -Force
            if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) {
                throw "Refusing to replace a linked path: $Path"
            }
        }
    }

    function Expand-SableRelease([IO.Stream]$Archive, [string]$Stage, [version]$Version) {
        Add-Type -AssemblyName System.IO.Compression
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        $zip = [IO.Compression.ZipArchive]::new($Archive, [IO.Compression.ZipArchiveMode]::Read, $true)
        $files = [Collections.Generic.List[string]]::new()
        $size = 0L
        try {
            foreach ($entry in $zip.Entries) {
                Assert-SableUpdateActive
                $name = $entry.FullName.Replace('\', '/')
                if ($name -in 'Themes/', 'Languages/') { continue }
                # Only flat application files and known shipped presets. No vault paths,
                # links, arbitrary subtrees, alternate streams or relative components.
                if (!(Test-SablePackageFile $name)) {
                    throw "Unexpected release entry: $name"
                }
                $size += $entry.Length
                if ($size -gt 768MB -or $files.Count -ge 1024 -or $name -in $files) {
                    throw 'Duplicate or oversized release entry.'
                }
                $target = Join-Path $Stage $name
                [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target))
                [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $target)
                $files.Add($name)
            }
        } finally { $zip.Dispose() }
        foreach ($required in 'Sable.exe','Sable.dll','SableLatch.Core.dll','Sable.deps.json',
                'Sable.runtimeconfig.json','hostfxr.dll','coreclr.dll','PresentationFramework.dll',
                'Languages/en.json','Themes/Graphite.json','install.ps1','Sable.cmd') {
            if ($required -notin $files) { throw "Incomplete release, missing $required." }
        }
        if ((Get-SableVersion $Stage) -ne $Version) { throw 'Executable version does not match the release.' }
        return $files
    }

    function Test-SablePackageFile([string]$Name) {
        return $Name -match '^[A-Za-z0-9_][A-Za-z0-9_.-]*\.dll$' -or
            $Name -in @('Sable.exe','createdump.exe','Sable.deps.json','Sable.runtimeconfig.json',
                'Sable.cmd','install.ps1','Themes/Graphite.json','Themes/Obsidian.json',
                'Themes/Slate.json','Languages/en.json','LICENSE','README.md','CHANGELOG.md',
                'THIRD-PARTY.md','OFFLINE-SECURITY.md','INSTALL.md','START-HERE.txt',
                'ANGLESHARP-LICENSE.txt','BOUNCYCASTLE-LICENSE.md','DOTNET-LICENSE.txt',
                'DOTNET-THIRD-PARTY-NOTICES.txt','WINDOWSDESKTOP-LICENSE.txt')
    }

    function Install-SableFiles([string]$Stage, [string]$Backup, [string[]]$Files) {
        # Keep the executable unavailable during replacement. Restore it last on failure.
        $ordered = @('Sable.exe') + @($Files | Where-Object { $_ -ne 'Sable.exe' })
        $saved = [Collections.Generic.List[string]]::new()
        $installed = [Collections.Generic.List[string]]::new()
        foreach ($folder in 'Themes','Languages') { Assert-SablePath (Join-Path $destination $folder) }
        foreach ($name in $ordered) {
            $target = Join-Path $destination $name
            Assert-SablePath $target
            if ([IO.Directory]::Exists($target)) { throw "An existing folder conflicts with $name." }
        }
        try {
            foreach ($name in $ordered) {
                $target = Join-Path $destination $name
                if (![IO.File]::Exists($target)) { continue }
                $old = Join-Path $Backup $name
                [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($old))
                [IO.File]::Move($target, $old)
                $saved.Add($name)
            }
            [array]::Reverse($ordered)
            foreach ($name in $ordered) {
                $target = Join-Path $destination $name
                [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target))
                [IO.File]::Move((Join-Path $Stage $name), $target)
                $installed.Add($name)
            }
        } catch {
            $problem = $_
            try {
                $installed.Reverse()
                foreach ($name in $installed) {
                    [IO.File]::Move((Join-Path $destination $name), (Join-Path $Stage $name))
                }
                $saved.Reverse()
                foreach ($name in $saved) {
                    [IO.File]::Move((Join-Path $Backup $name), (Join-Path $destination $name))
                }
            } catch {
                throw "Could not finish restoring the old application. Keep $Backup for recovery. $($_.Exception.Message)"
            }
            throw $problem
        }
    }

    function Move-SablePath([string]$Path, [string]$Old, [string]$New) {
        if ($Path -eq $Old) { return $New }
        if ($Path.StartsWith($Old + '\', [StringComparison]::OrdinalIgnoreCase)) {
            return $New + $Path.Substring($Old.Length)
        }
        return $Path
    }

    function Move-SableArguments([string]$Arguments, [string]$Old, [string]$New) {
        [regex]::Replace($Arguments, '(?i)(^|\s)(--data-dir\s+)(?:"([^"]*)"|(\S+))', {
            param($match)
            $raw = if ($match.Groups[3].Success) { $match.Groups[3].Value } else { $match.Groups[4].Value }
            $rebased = Move-SablePath $raw $Old $New
            if ($rebased -eq $raw) { return $match.Value }
            return $match.Groups[1].Value + $match.Groups[2].Value + '"' + $rebased + '"'
        })
    }

    function Get-SableShortcutRoots {
        foreach ($name in 'DesktopDirectory','StartMenu','Startup') {
            $root = [Environment]::GetFolderPath($name)
            if ($root -and [IO.Directory]::Exists($root)) { $root }
        }
    }

    function Get-SableShortcuts([string]$Old, [string]$New, [string]$Scratch) {
        $shell = New-Object -ComObject WScript.Shell
        $seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
        $paths = [Collections.Generic.Queue[string]]::new()
        foreach ($root in Get-SableShortcutRoots) { $paths.Enqueue($root) }
        $startMenu = [Environment]::GetFolderPath('StartMenu')
        $index = 0
        while ($paths.Count) {
            $dir = $paths.Dequeue()
            if (!$seen.Add($dir)) { continue }
            if (([IO.File]::GetAttributes($dir) -band [IO.FileAttributes]::ReparsePoint) -or
                (Move-SablePath $dir $Old '') -ne $dir) { continue }
            foreach ($item in Get-ChildItem -LiteralPath $dir -ErrorAction Stop) {
                if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { continue }
                if ($item.PSIsContainer) {
                    if ($startMenu -and ($dir -eq $startMenu -or
                        $dir.StartsWith($startMenu + '\', [StringComparison]::OrdinalIgnoreCase))) { $paths.Enqueue($item.FullName) }
                    continue
                }
                if ($item.Extension -ne '.lnk') { continue }
                $link = $shell.CreateShortcut($item.FullName)
                if ($link.TargetPath -ne (Join-Path $Old 'Sable.exe')) { continue }
                $index++
                $original = "link-$index-old.lnk"
                $changed = "link-$index-new.lnk"
                [IO.File]::Copy($item.FullName, (Join-Path $Scratch $original))
                [IO.File]::Copy($item.FullName, (Join-Path $Scratch $changed))
                $copy = $shell.CreateShortcut((Join-Path $Scratch $changed))
                $copy.TargetPath = Join-Path $New 'Sable.exe'
                $copy.Arguments = Move-SableArguments $link.Arguments $Old $New
                $copy.WorkingDirectory = Move-SablePath $link.WorkingDirectory $Old $New
                $copy.IconLocation = Move-SablePath $link.IconLocation $Old $New
                $copy.Save()
                [pscustomobject]@{ Path = $item.FullName; Old = $original; New = $changed }
            }
        }
    }

    function Set-SableLinks($Plan, [string]$Scratch, [bool]$Restore) {
        $roots = @(Get-SableShortcutRoots)
        foreach ($link in $Plan.Links) {
            $path = $link.Path
            $inside = $roots | Where-Object { $path.StartsWith($_ + '\', [StringComparison]::OrdinalIgnoreCase) }
            if (!$inside -or $path -ne [IO.Path]::GetFullPath($path) -or $path -notlike '*.lnk' -or
                $link.Old -notmatch '^link-\d+-old\.lnk$' -or $link.New -notmatch '^link-\d+-new\.lnk$') {
                throw "Invalid shortcut record in $Scratch."
            }
            Assert-SablePath $path
            for ($dir = [IO.DirectoryInfo]::new([IO.Path]::GetDirectoryName($path)); $dir; $dir = $dir.Parent) {
                Assert-SablePath $dir.FullName
                if ($dir.FullName -in $roots) { break }
            }
            $source = Join-Path $Scratch $(if ($Restore) { $link.Old } else { $link.New })
            $previous = Join-Path $Scratch $(if ($Restore) { $link.New } else { $link.Old })
            Assert-SablePath $source
            Assert-SablePath $previous
            if (![IO.File]::Exists($path)) {
                if ($Restore) { Write-Warning "Shortcut was removed during the update: $path"; continue }
                throw "Shortcut disappeared during update: $path"
            }
            $currentHash = (Get-FileHash -LiteralPath $path).Hash
            $wantedHash = (Get-FileHash -LiteralPath $source).Hash
            if ($currentHash -eq $wantedHash) { continue }
            if ($currentHash -ne (Get-FileHash -LiteralPath $previous).Hash) {
                if ($Restore) { Write-Warning "Kept a shortcut edited during the update: $path"; continue }
                throw "Shortcut changed during update: $path"
            }
            $temporary = Join-Path ([IO.Path]::GetDirectoryName($path)) ('.sable-' + [guid]::NewGuid().ToString('N') + '.tmp')
            $backupLink = "$temporary.backup"
            try {
                [IO.File]::Copy($source, $temporary)
                [IO.File]::Replace($temporary, $path, $backupLink)
                if ((Get-FileHash -LiteralPath $path).Hash -ne $wantedHash) { throw "Could not verify shortcut: $path" }
            } finally {
                [IO.File]::Delete($temporary)
                [IO.File]::Delete($backupLink)
            }
        }
        if ($Plan.StartupOld) {
            $current = (Get-ItemProperty -LiteralPath $runKey -Name SableLatch -ErrorAction SilentlyContinue).SableLatch
            $wanted = if ($Restore) { $Plan.StartupOld } else { $Plan.StartupNew }
            $previous = if ($Restore) { $Plan.StartupNew } else { $Plan.StartupOld }
            if ($current -eq $wanted) { return }
            if ($current -ne $previous) {
                if ($Restore) { Write-Warning 'Kept the startup setting edited during the update.'; return }
                throw 'Sable startup settings changed during the update.'
            }
            Set-ItemProperty -LiteralPath $runKey -Name SableLatch -Value $wanted
        }
    }

    function Restore-SableUpdate($Plan, [string]$Scratch) {
        # Restore the directory before the files. Each action can be repeated after an interruption.
        Assert-SablePath $Plan.Old
        Assert-SablePath $Plan.New
        if ($Plan.Old -ne $Plan.New -and [IO.Directory]::Exists($Plan.New)) {
            if ([IO.Directory]::Exists($Plan.Old)) { throw "Both installation paths exist. Keep $Scratch for recovery." }
            [IO.Directory]::Move($Plan.New, $Plan.Old)
        }
        if (![IO.Directory]::Exists($Plan.Old)) { throw "Installation folder missing. Keep $Scratch for recovery." }
        $previous = Join-Path $Scratch 'previous'
        $staged = Join-Path $Scratch 'new'
        Assert-SablePath $previous
        Assert-SablePath $staged
        foreach ($name in $Plan.Files | Sort-Object { $_ -eq 'Sable.exe' }) {
            if (!(Test-SablePackageFile $name)) { throw "Invalid file record in $Scratch." }
            $path = Join-Path $Plan.Old $name
            $saved = Join-Path $previous $name
            Assert-SablePath ([IO.Path]::GetDirectoryName($path))
            Assert-SablePath ([IO.Path]::GetDirectoryName($saved))
            Assert-SablePath $path
            if ([IO.File]::Exists($saved)) {
                Assert-SablePath $saved
                [IO.File]::Delete($path)
                [IO.File]::Move($saved, $path)
            } elseif ($name -notin $Plan.Original -and ![IO.File]::Exists((Join-Path $staged $name))) {
                [IO.File]::Delete($path)
            }
        }
        Set-SableLinks $Plan $Scratch $true
    }

    function Recover-SableUpdate([string]$Root) {
        if (!$Root -or ![IO.Directory]::Exists($Root)) { return }
        $pending = @(Get-ChildItem -LiteralPath $Root -Directory -Force -Filter '.sable-stage-*' |
            Where-Object { $_.Name -match '^\.sable-stage-[a-f0-9]{32}$' -and
                [IO.File]::Exists((Join-Path $_.FullName 'migration.bin')) })
        foreach ($entry in $pending) {
            Assert-SablePath $entry.FullName
            $record = Join-Path $entry.FullName 'migration.bin'
            Assert-SablePath $record
            $hold = Open-SableUpdateLock $Root
            try {
                if (![IO.File]::Exists($record)) { continue }
                if ([IO.FileInfo]::new($record).Length -gt 1MB) { throw "Invalid Sable recovery record at $record." }
                $plan = (Get-SableJournal $record) | ConvertFrom-Json
                foreach ($path in $plan.Old,$plan.New) {
                    if (!$path -or $path -ne [IO.Path]::GetFullPath($path) -or [IO.Path]::GetDirectoryName($path) -ne $Root) {
                        throw "Invalid Sable recovery record at $record."
                    }
                }
                if ($plan.New -ne $plan.Old -and [IO.Path]::GetFileName($plan.New) -notmatch '^Sable v\d+\.\d+\.\d+$') {
                    throw "Invalid target at $record."
                }
                if (![IO.File]::Exists((Join-Path $entry.FullName 'committed'))) {
                    Write-Host "Recovering the interrupted Sable update in $($plan.Old)"
                    Restore-SableUpdate $plan $entry.FullName
                }
                [IO.File]::Delete($record)
                try { [IO.Directory]::Delete($entry.FullName, $true) }
                catch { Write-Warning "Temporary Sable files remain in $($entry.FullName)." }
            } finally { $hold.Dispose() }
        }
    }

    function Get-SableJournal([string]$Path) {
        if ($PSVersionTable.PSEdition -eq 'Desktop') { Add-Type -AssemblyName System.Security }
        $entropy = [Text.Encoding]::UTF8.GetBytes($Path.ToUpperInvariant())
        $bytes = [Security.Cryptography.ProtectedData]::Unprotect(
            [IO.File]::ReadAllBytes($Path), $entropy, [Security.Cryptography.DataProtectionScope]::CurrentUser)
        return [Text.Encoding]::UTF8.GetString($bytes)
    }

    function Write-SableJournal($Plan, [string]$Path) {
        if ($PSVersionTable.PSEdition -eq 'Desktop') { Add-Type -AssemblyName System.Security }
        $entropy = [Text.Encoding]::UTF8.GetBytes($Path.ToUpperInvariant())
        $bytes = [Text.Encoding]::UTF8.GetBytes(($Plan | ConvertTo-Json -Depth 6))
        $record = [Security.Cryptography.ProtectedData]::Protect($bytes, $entropy, [Security.Cryptography.DataProtectionScope]::CurrentUser)
        $file = [IO.File]::Open("$Path.tmp", 'CreateNew')
        try { $file.Write($record, 0, $record.Length); $file.Flush($true) }
        finally { $file.Dispose() }
        [IO.File]::Move("$Path.tmp", $Path)
    }

    function Open-SableUpdateLock([string]$Root) {
        $lock = Join-Path $Root '.sable-update.lock'
        Assert-SablePath $lock
        try {
            return [IO.FileStream]::new($lock, [IO.FileMode]::OpenOrCreate, [IO.FileAccess]::ReadWrite,
                [IO.FileShare]::None, 4096, [IO.FileOptions]::DeleteOnClose)
        } catch { throw "Another Sable update is active in $Root. Retry when it finishes." }
    }

    if ([Environment]::OSVersion.Platform -ne 'Win32NT' -or ![Environment]::Is64BitOperatingSystem) {
        throw 'Sable requires 64-bit Windows.'
    }
    if ($SableAction -eq 'verify') {
        # Offline release preflight. Run this exact, independently trusted release script from disk.
        if (!$PSCommandPath -or !$Package -or !$PackageVersion -or $PackageVersion.Revision -lt 0) {
            throw 'Run a trusted installer file with -Package and the full four-part -PackageVersion.'
        }
        $path = (Resolve-Path -LiteralPath $Package).Path
        if ([IO.Path]::GetFileName($path) -cne "Sable-v$($PackageVersion.ToString(3))-win-x64.zip") {
            throw 'Unexpected release package name.'
        }
        if ([IO.FileInfo]::new("$path.sig").Length -ne 64) { throw 'Invalid release signature size.' }
        $stage = Join-Path ([IO.Path]::GetTempPath()) ('sable-verify-' + [guid]::NewGuid().ToString('N'))
        $cancelSignal = $null
        $archive = [IO.File]::Open($path, 'Open', 'Read', 'Read')
        try {
            if (!$archive.Length -or $archive.Length -gt 256MB) { throw 'Invalid package size.' }
            $hash = (Get-FileHash -InputStream $archive -Algorithm SHA256).Hash.ToLowerInvariant()
            $candidate = [pscustomobject]@{ Version = $PackageVersion; Size = $archive.Length; Hash = $hash }
            Assert-SableSignature $candidate ([IO.File]::ReadAllBytes("$path.sig"))
            if ($VerifyBundle) {
                $folder = [IO.Path]::GetDirectoryName($path)
                $tag = "v$($PackageVersion.ToString(3))"
                $manifest = Join-Path $folder "SHA256SUMS-$tag.txt"
                if ([IO.FileInfo]::new($manifest).Length -gt 1024 -or [IO.FileInfo]::new("$manifest.sig").Length -ne 64) {
                    throw 'Invalid checksum manifest size.'
                }
                $bytes = [IO.File]::ReadAllBytes($manifest)
                $domain = [Text.Encoding]::ASCII.GetBytes("Sable/checksums/v1`n$PackageVersion`n")
                Assert-SableSignedBytes ([byte[]]($domain + $bytes)) ([IO.File]::ReadAllBytes("$manifest.sig"))
                $lines = @("$hash  Sable-$tag-win-x64.zip")
                foreach ($name in "Sable-$tag-source.zip",'install.ps1') {
                    $digest = (Get-FileHash -LiteralPath (Join-Path $folder $name) -Algorithm SHA256).Hash.ToLowerInvariant()
                    $lines += "$digest  $name"
                }
                if (![string]::Equals([Text.Encoding]::ASCII.GetString($bytes), ($lines -join "`n") + "`n", [StringComparison]::Ordinal)) {
                    throw 'Distribution files do not match signed checksums.'
                }
            }
            $archive.Position = 0
            [void](Expand-SableRelease $archive $stage $PackageVersion)
            if ((Get-FileHash -LiteralPath $PSCommandPath).Hash -ne (Get-FileHash -LiteralPath "$stage\install.ps1").Hash) {
                throw 'Packaged installer differs from the trusted release script.'
            }
            $scope = if ($VerifyBundle) { 'full bundle' } else { 'Windows package only' }
            Write-Output "Verified Sable $PackageVersion. Scope $scope. Asset label 'Sable build $($PackageVersion.Revision)'. SHA-256 $hash"
        } finally {
            $archive.Dispose()
            if ([IO.Directory]::Exists($stage)) { [IO.Directory]::Delete($stage, $true) }
        }
        return
    }
    if ($Package -or $PackageVersion -or $VerifyBundle) { throw 'Package arguments require -SableAction verify.' }
    $fromApp = $SableAction -in 'about-update','finish-update'
    $finish = $SableAction -eq 'finish-update'
    $release = $null
    if (!$InstallDir) {
        Write-SableStatus 'Looking for Sable installations...'
        $InstallDir = Find-SableFolder
    }
    if (!$InstallDir) {
        if (!$documents) { throw 'Cannot locate Documents. Specify -InstallDir.' }
        Write-SableStatus 'Checking GitHub for Sable updates...'
        $release = Get-SableRelease
        $InstallDir = Join-Path $documents ("Sable v" + $release.Version.ToString(3))
    }
    $destination = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($InstallDir).TrimEnd([char]'\')
    if ($destination -match '^[A-Za-z]:$') { throw 'Choose a dedicated Sable folder.' }
    $parent = [IO.DirectoryInfo]::new($destination).Parent
    if (!$parent) { throw 'Choose a dedicated Sable folder.' }
    Recover-SableUpdate $parent.FullName
    Assert-SablePath $destination
    $current = Get-SableVersion $destination
    if (!$current -and $SableAction -ne 'install') { throw "Sable is not installed in $destination." }
    if ($SableAction -eq 'version') { Write-Output "Sable v$($current.ToString(3)) (build $($current.Revision))"; return }
    if ($SableAction -in 'notify-on','notify-off') {
        $flag = Join-Path $destination 'update-notifications.disabled'
        Assert-SablePath $flag
        if ($SableAction -eq 'notify-off') {
            if (![IO.File]::Exists($flag)) { [IO.File]::Create($flag).Dispose() }
            Write-Output 'Automatic update checks disabled.'
        } else {
            [IO.File]::Delete($flag)
            Write-Output 'Automatic update checks enabled after full-password unlock.'
        }
        return
    }
    if (!$current -and [IO.Directory]::Exists($destination) -and
        [IO.Directory]::GetFileSystemEntries($destination).Length -gt 0) {
        throw "Choose an empty directory or an existing Sable installation. Found unrelated files in $destination."
    }
    if (!$finish -and !$release) {
        Write-SableStatus 'Checking GitHub for Sable updates...'
        $release = Get-SableRelease
    }
    $version = if ($finish) { $current } else { $release.Version }
    if ($SableAction -eq 'check') {
        Write-Output "Installed v$($current.ToString(3)) (build $($current.Revision)). Latest stable v$($version.ToString(3)) (build $($version.Revision))."
        if ($current -lt $version) { Write-Output 'Exit Sable and run .\Sable.cmd update.' }
        return
    }
    if (!$finish -and $current -and $current -ge $version) {
        Write-Output "Sable v$($current.ToString(3)) is already up to date in $destination."
        return
    }
    $target = $destination
    if ($current -and ($finish -or $current.ToString(3) -ne $version.ToString(3))) {
        $target = Join-Path $parent.FullName "Sable v$($version.ToString(3))"
    }
    if ($finish -and $target -eq $destination) { return }
    if ($target -ne $destination) {
        if (Test-Path -LiteralPath $target) { throw "The versioned folder already exists: $target. Choose the intended copy before updating." }
        $protected = @($documents,$local,$env:USERPROFILE,$env:WINDIR,$env:ProgramFiles,
            [Environment]::GetFolderPath('DesktopDirectory'),[Environment]::GetFolderPath('Personal'))
        if ($destination -in $protected -or ![IO.File]::Exists((Join-Path $destination 'Sable.dll')) -or
            ![IO.File]::Exists((Join-Path $destination 'Sable.runtimeconfig.json'))) {
            throw "Sable needs its own folder before it can move $destination."
        }
        Write-SableStatus "Folder after update: $target"
    }
    $executable = Join-Path $destination 'Sable.exe'
    $owner = $cancelSignal = $null
    $confirmed = $false
    if ($fromApp) {
        if ((!$finish -and ($env:SABLE_UPDATE_HASH -ne $release.Hash -or $env:SABLE_UPDATE_VERSION -cne $version.ToString())) -or !$env:SABLE_UPDATE_DATA) {
            throw 'Release changed. Check for updates again.'
        }
        $owner = [Diagnostics.Process]::GetProcessById([int]$env:SABLE_UPDATE_PID)
        if ($owner.MainModule.FileName -ne $executable) { throw 'Unexpected Sable process.' }
        if ($env:SABLE_UPDATE_CANCEL -match '^Local\\SableCancel-[a-f0-9]{32}$') {
            $cancelSignal = [Threading.EventWaitHandle]::OpenExisting($env:SABLE_UPDATE_CANCEL)
        }
        $DataDir = $env:SABLE_UPDATE_DATA
    } elseif ($current) {
        try { [IO.File]::Open($executable, 'Open', 'ReadWrite', 'None').Dispose() }
        catch { throw "Exit Sable from its tray icon, then retry: $destination" }
        if (!$DataDir) {
            $entry = (Get-ItemProperty -LiteralPath $runKey -Name SableLatch -ErrorAction SilentlyContinue).SableLatch
            if ($entry -match '^"([^"]+)"\s+--tray\s+--data-dir\s+"([^"]+)"\s*$' -and $Matches[1] -eq $executable) {
                $DataDir = $Matches[2]
            }
        }
    }
    if (!$DataDir -and $current) {
        $legacy = Join-Path $destination 'SableLatch-data'
        $DataDir = if ([IO.Directory]::Exists($legacy)) { $legacy } else { Join-Path $destination 'Sable-data' }
    }
    if ($DataDir) { $DataDir = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($DataDir) }
    $vaultExists = $DataDir -and [IO.File]::Exists((Join-Path $DataDir 'vault.sable'))
    if ($current -and !$fromApp -and !$NoLaunch -and !$vaultExists) {
        Write-Warning 'No vault was found in the expected folder. After updating, reopen Sable with your usual shortcut, or specify -DataDir.'
        $NoLaunch = $true
    }
    $nextData = if ($DataDir) { Move-SablePath $DataDir $destination $target }
    if ($current) {
        Write-SableStatus "Installed v$($current.ToString(3)). Target v$($version.ToString(3))."
    }
    [void][IO.Directory]::CreateDirectory($parent.FullName)
    $scratch = Join-Path $parent.FullName ('.sable-stage-' + [guid]::NewGuid().ToString('N'))
    $zipFile = Join-Path $scratch 'release.zip'
    $stage = Join-Path $scratch 'new'
    $backup = Join-Path $scratch 'previous'
    $journal = Join-Path $scratch 'migration.bin'
    [void][IO.Directory]::CreateDirectory($scratch)
    $lease = $process = $ready = $null
    $plan = $null
    $launched = $false
    try {
        $files = @()
        if (!$finish) {
            if (!$releasePublicKey) { throw 'No release key enrolled. This preview cannot install updates.' }
            if (!$release.HasSignature) { throw 'Missing or invalid release signature asset.' }
            $signaturePath = "$zipFile.sig"
            Save-SableDownload ([pscustomobject]@{ Url = "$($release.Url).sig"; Size = 64L; Version = $version }) $signaturePath
            Assert-SableUpdateActive
            if ([IO.FileInfo]::new($signaturePath).Length -ne 64) { throw 'Invalid release signature size.' }
            Assert-SableSignature $release ([IO.File]::ReadAllBytes($signaturePath))
            Save-SableDownload $release $zipFile
            Assert-SableUpdateActive
            Write-SableStatus 'Verifying package...'
            # Hash and extract the same handle, denying writers and replacements until extraction ends.
            $archive = [IO.File]::Open($zipFile, 'Open', 'Read', 'Read')
            try {
                if ($archive.Length -ne $release.Size -or
                    (Get-FileHash -InputStream $archive -Algorithm SHA256).Hash -ne $release.Hash) {
                    throw 'The release download failed SHA-256 or size verification.'
                }
                $archive.Position = 0
                Write-SableStatus 'Preparing files...'
                $files = @(Expand-SableRelease $archive $stage $version)
            } finally { $archive.Dispose() }
        }
        Assert-SableUpdateActive
        $lease = Open-SableUpdateLock $parent.FullName
        Assert-SablePath $destination
        Assert-SablePath $target
        if (!$current) {
            if (![IO.Directory]::Exists($destination)) {
                [IO.Directory]::Move($stage, $destination)
            } elseif ([IO.Directory]::GetFileSystemEntries($destination).Length -eq 0) {
                Install-SableFiles $stage $backup $files
            } else { throw 'Installation folder changed during download. Retry.' }
        } else {
            if ((Get-SableVersion $destination) -ne $current) { throw 'Installation changed during download. Retry.' }
            if ($target -ne $destination -and (Test-Path -LiteralPath $target)) { throw "The target folder is occupied: $target" }
            $original = @($files | Where-Object { [IO.File]::Exists((Join-Path $destination $_)) })
            $links = @()
            $startupOld = $startupNew = $null
            if ($target -ne $destination) {
                $links = @(Get-SableShortcuts $destination $target $scratch)
                $startup = (Get-ItemProperty -LiteralPath $runKey -Name SableLatch -ErrorAction SilentlyContinue).SableLatch
                if ($startup -match '^"([^"]+)"(.*)$' -and $Matches[1] -eq $executable) {
                    $startupOld = $startup
                    $startupNew = '"' + (Join-Path $target 'Sable.exe') + '"' + (Move-SableArguments $Matches[2] $destination $target)
                }
            }
            $plan = @{ Old = $destination; New = $target; Files = $files; Original = $original
                       Links = $links; StartupOld = $startupOld; StartupNew = $startupNew }
            if ($fromApp) {
                Assert-SableUpdateActive
                Write-SableStatus 'Ready to restart and install...'
                [Console]::WriteLine('SABLE_READY')
                if ([Console]::ReadLine() -cne 'INSTALL') { throw 'Update cancelled.' }
                $confirmed = $true
                if (!$owner.WaitForExit(30000)) { throw 'Sable is still running.' }
            }
            try { [IO.File]::Open($executable, 'Open', 'ReadWrite', 'None').Dispose() }
            catch { throw 'Exit Sable from its tray icon before updating.' }
            Write-SableJournal $plan $journal
            Write-SableStatus 'Updating folder and shortcuts...'
            if ($target -ne $destination) {
                try { [IO.Directory]::Move($destination, $target) }
                catch { throw "Cannot rename $destination. Close Explorer, terminals or other apps using it, then retry from its parent folder. $($_.Exception.Message)" }
            }
            $destination = $target
            if (!$finish) { Install-SableFiles $stage $backup $files }
            if ((Get-SableVersion $target) -ne $version) { throw 'Could not verify the updated executable.' }
            if ($vaultExists -and ![IO.File]::Exists((Join-Path $nextData 'vault.sable'))) { throw 'The expected vault is missing after the move.' }
            Set-SableLinks $plan $scratch $false
            if (!$NoLaunch -and $version -ge [version]'9.9.1.0') {
                Write-SableStatus "Starting Sable v$($version.ToString(3))..."
                $signal = 'Local\SableUpdated-' + [guid]::NewGuid().ToString('N')
                $ready = [Threading.EventWaitHandle]::new($false, [Threading.EventResetMode]::ManualReset, $signal)
                $argument = '--update-ready "' + $signal + '"'
                if ($nextData) { $argument += ' --data-dir "' + ($nextData -replace '(\\+)$', '$1$1') + '"' }
                if ($vaultExists) { $argument += ' --expect-vault' }
                $process = Start-Process -FilePath (Join-Path $target 'Sable.exe') -WorkingDirectory $target -ArgumentList $argument -PassThru
                if (!$ready.WaitOne(20000) -or $process.HasExited) { throw 'The updated app did not confirm startup.' }
                $launched = $true
            }
            [IO.File]::WriteAllText((Join-Path $scratch 'committed'), '')
            [IO.File]::Delete($journal)
        }
    } catch {
        $failure = $_
        $restored = $false
        try {
            if ($process -and !$process.HasExited) { $process.Kill(); $process.WaitForExit(5000) | Out-Null }
            if ([IO.File]::Exists($journal)) {
                Restore-SableUpdate $plan $scratch
                [IO.File]::Delete($journal)
            }
            $restored = $true
        } catch { $failure = "Could not complete rollback. Keep $scratch for recovery. $($_.Exception.Message)" }
        if ($confirmed -and $owner.HasExited) {
            Add-Type -AssemblyName PresentationFramework
            [void][Windows.MessageBox]::Show("Sable could not complete the update. $failure`nPrevious app: $executable", 'Sable')
            if ($restored -and !$NoLaunch -and [IO.File]::Exists($executable) -and
                (!$vaultExists -or [IO.File]::Exists((Join-Path $DataDir 'vault.sable')))) {
                Start-Process -FilePath $executable -WorkingDirectory ([IO.Path]::GetDirectoryName($executable)) -ArgumentList ('--data-dir "' + ($DataDir -replace '(\\+)$', '$1$1') + '"')
            }
        }
        throw $failure
    } finally {
        foreach ($resource in $process,$ready,$lease,$owner,$cancelSignal) { if ($resource) { $resource.Dispose() } }
        if (![IO.File]::Exists($journal)) {
            try { [IO.Directory]::Delete($scratch, $true) }
            catch { Write-Warning "Temporary Sable files remain in $scratch." }
        }
    }
    try {
        [void][IO.Directory]::CreateDirectory($settings)
        $lastPath = Join-Path $settings 'last-installation'
        Assert-SablePath $lastPath
        [IO.File]::WriteAllText($lastPath, $target)
    } catch { Write-Warning 'Could not save the installation location.' }
    Write-Output "Sable v$($version.ToString(3)) is ready in $target."
    if (!$NoLaunch -and !$launched) {
        if (!$current) {
            try { Start-Process -FilePath (Join-Path $env:WINDIR 'explorer.exe') -ArgumentList ('"' + $target + '"') }
            catch { Write-Warning "Open the folder manually: $target" }
        }
        $app = Join-Path $target 'Sable.exe'
        if ($nextData) {
            Start-Process -FilePath $app -WorkingDirectory $target -ArgumentList ('--data-dir "' + ($nextData -replace '(\\+)$', '$1$1') + '"')
        } else {
            Start-Process -FilePath $app -WorkingDirectory $target
        }
    }
}
