# Windows PowerShell 5.1 or PowerShell 7 on Windows x64.
# Run directly, or pipe this script from the official GitHub repository to iex.
param(
    [ValidateSet('install', 'update', 'check', 'version', 'notify-on', 'notify-off', 'about-update')]
    [string]$SableAction = 'install',
    [string]$InstallDir,
    [switch]$NoLaunch
)

# Local scope also keeps functions and preferences out of an interactive iex session.
& {
    $ErrorActionPreference = 'Stop'
    $ProgressPreference = 'SilentlyContinue'
    $repository = 'odxxt/Sable'
    $minimum = [version]'9.9.0'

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

    function Find-SableFolder([string]$Default) {
        $paths = @($Default)
        $paths += Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'Sable'
        if ($PWD.Provider.Name -eq 'FileSystem') { $paths += $PWD.Path }
        foreach ($app in Get-Process -Name Sable -ErrorAction SilentlyContinue) {
            if ($app.Path) { $paths += [IO.Path]::GetDirectoryName($app.Path) }
        }
        $startup = Get-ItemProperty -LiteralPath 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name SableLatch -ErrorAction SilentlyContinue
        if ($startup.SableLatch -match '^"([A-Z]:\\[^"]+\\Sable\.exe)"\s+--tray\b') {
            $paths += [IO.Path]::GetDirectoryName($Matches[1])
        }
        $found = @($paths | Sort-Object -Unique | Where-Object { Get-SableVersion $_ })
        if ($found.Count -gt 1) {
            throw "Found multiple Sable folders. Choose one with -InstallDir: $($found -join ', ')"
        }
        if ($found.Count -eq 1) { return $found[0] }
        return $Default
    }

    function Get-SableRelease {
        $headers = @{ Accept = 'application/vnd.github+json'; 'User-Agent' = 'Sable-Portable-Installer' }
        $release = Invoke-RestMethod -UseBasicParsing -Uri "https://api.github.com/repos/$repository/releases/latest" -Headers $headers -TimeoutSec 30
        $tag = $release.tag_name
        if ($release.draft -or $release.prerelease -or $tag -cnotmatch '^v(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$') {
            throw 'GitHub returned an invalid stable release.'
        }
        $version = [version]$tag.Substring(1)
        if ($version -lt $minimum) { throw "Latest release $tag predates the standalone updater. Try again later." }
        $name = "Sable-$tag-win-x64.zip"
        $assets = @($release.assets | Where-Object { $_.name -ceq $name })
        if ($assets.Count -ne 1 -or $assets[0].digest -notmatch '^sha256:[a-fA-F0-9]{64}$' -or
            $assets[0].size -le 0 -or $assets[0].size -gt 256MB) {
            throw "Missing or invalid Windows package or SHA-256 digest for $tag."
        }
        $build = 0
        if ($assets[0].label -cmatch '^Sable build ([0-9]{1,5})$') { $build = [int]$Matches[1] }
        return [pscustomobject]@{
            Version = [version]"$version.$build"
            Url = "https://github.com/$repository/releases/download/$tag/$name"
            Hash = $assets[0].digest.Substring(7)
            Size = [long]$assets[0].size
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

    function Expand-SableRelease([string]$Archive, [string]$Stage, [version]$Version) {
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        $zip = [IO.Compression.ZipFile]::OpenRead($Archive)
        $files = [Collections.Generic.List[string]]::new()
        $size = 0L
        try {
            foreach ($entry in $zip.Entries) {
                $name = $entry.FullName.Replace('\', '/')
                if ($name -in 'Themes/', 'Languages/') { continue }
                # Only flat application files and known shipped presets. No vault paths,
                # links, arbitrary subtrees, alternate streams or relative components.
                if ($name -notmatch '^[A-Za-z0-9_][A-Za-z0-9_.-]*\.dll$' -and
                    $name -notin @('Sable.exe','createdump.exe','Sable.deps.json','Sable.runtimeconfig.json',
                        'Sable.cmd','install.ps1','Themes/Graphite.json','Themes/Obsidian.json',
                        'Themes/Slate.json','Languages/en.json','LICENSE','README.md','CHANGELOG.md',
                        'THIRD-PARTY.md','OFFLINE-SECURITY.md','INSTALL.md','START-HERE.txt',
                        'ANGLESHARP-LICENSE.txt','BOUNCYCASTLE-LICENSE.md','DOTNET-LICENSE.txt',
                        'DOTNET-THIRD-PARTY-NOTICES.txt','WINDOWSDESKTOP-LICENSE.txt')) {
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

    if ([Environment]::OSVersion.Platform -ne 'Win32NT' -or ![Environment]::Is64BitOperatingSystem) {
        throw 'Sable requires 64-bit Windows.'
    }
    if (!$InstallDir) {
        $documents = [Environment]::GetFolderPath('MyDocuments')
        if (!$documents) { throw 'Cannot locate Documents. Specify -InstallDir.' }
        $InstallDir = Find-SableFolder (Join-Path $documents 'Sable')
    }
    $destination = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($InstallDir)
    $parent = [IO.DirectoryInfo]::new($destination).Parent
    if (!$parent) { throw 'Choose a dedicated Sable folder.' }
    Assert-SablePath $destination
    $current = Get-SableVersion $destination
    if (!$current -and $SableAction -ne 'install') { throw "Sable is not installed in $destination." }
    if ($SableAction -eq 'version') { Write-Output "Sable v$($current.ToString(3)) (build $($current.Revision))"; return }
    if ($SableAction -in 'notify-on','notify-off') {
        $flag = Join-Path $destination 'update-notifications.enabled'
        Assert-SablePath $flag
        if ($SableAction -eq 'notify-on') {
            if (![IO.File]::Exists($flag)) { [IO.File]::Create($flag).Dispose() }
            Write-Output 'Update notifications enabled. Restart Sable to begin checking.'
        } else {
            [IO.File]::Delete($flag)
            Write-Output 'Update notifications disabled.'
        }
        return
    }
    if (!$current -and [IO.Directory]::Exists($destination) -and
        [IO.Directory]::GetFileSystemEntries($destination).Length -gt 0) {
        throw "Choose an empty directory or an existing Sable installation. Found unrelated files in $destination."
    }
    $release = Get-SableRelease
    if ($SableAction -eq 'check') {
        Write-Output "Installed v$($current.ToString(3)) (build $($current.Revision)). Latest stable v$($release.Version.ToString(3)) (build $($release.Version.Revision))."
        if ($current -lt $release.Version) { Write-Output 'Exit Sable and run .\Sable.cmd update.' }
        return
    }
    if ($current -and $current -ge $release.Version) {
        Write-Output "Sable v$($current.ToString(3)) is already up to date in $destination."
        return
    }
    $executable = Join-Path $destination 'Sable.exe'
    $fromApp = $SableAction -eq 'about-update'
    $confirmed = $false
    if ($fromApp) {
        if ($env:SABLE_UPDATE_HASH -ne $release.Hash -or !$env:SABLE_UPDATE_DATA) {
            throw 'Release changed. Check for updates again.'
        }
        $owner = [Diagnostics.Process]::GetProcessById([int]$env:SABLE_UPDATE_PID)
        if ($owner.MainModule.FileName -ne $executable) { throw 'Unexpected Sable process.' }
    } elseif ($current) {
        try { [IO.File]::Open($executable, 'Open', 'ReadWrite', 'None').Dispose() }
        catch { throw "Exit Sable from its tray icon, then retry from the application folder: $destination" }
    }
    [void][IO.Directory]::CreateDirectory($parent.FullName)
    $scratch = Join-Path $parent.FullName ('.sable-stage-' + [guid]::NewGuid().ToString('N'))
    $zipFile = Join-Path $scratch 'release.zip'
    $stage = Join-Path $scratch 'new'
    $backup = Join-Path $scratch 'previous'
    [void][IO.Directory]::CreateDirectory($scratch)
    $success = $false
    $lease = $null
    try {
        Write-Output "Downloading Sable v$($release.Version.ToString(3)) for Windows x64..."
        Invoke-WebRequest -UseBasicParsing -Uri $release.Url -OutFile $zipFile -TimeoutSec 300
        if ((Get-Item -LiteralPath $zipFile).Length -ne $release.Size -or
            (Get-FileHash -LiteralPath $zipFile -Algorithm SHA256).Hash -ne $release.Hash) {
            throw 'The release download failed SHA-256 or size verification.'
        }
        $files = Expand-SableRelease $zipFile $stage $release.Version
        # Serialize the short commit phase. No installer writes inside vault directories.
        $lockFile = Join-Path $parent.FullName ('.' + [IO.DirectoryInfo]::new($destination).Name + '.sable-update.lock')
        try {
            $lease = [IO.FileStream]::new($lockFile, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write,
                [IO.FileShare]::None, 4096, [IO.FileOptions]::DeleteOnClose)
        } catch { throw "Cannot lock $destination for update. Check folder permissions or retry when the other installer exits." }
        Assert-SablePath $destination
        if (!$current) {
            if (![IO.Directory]::Exists($destination)) {
                [IO.Directory]::Move($stage, $destination)
            } elseif ([IO.Directory]::GetFileSystemEntries($destination).Length -eq 0) {
                Install-SableFiles $stage $backup $files
            } else { throw 'Installation folder changed during download. Retry.' }
        } else {
            if ((Get-SableVersion $destination) -ne $current) { throw 'Installation changed during download. Retry.' }
            if ($fromApp) {
                # Only a verified, staged package can request a graceful shutdown.
                [Console]::WriteLine('SABLE_READY')
                if ([Console]::ReadLine() -cne 'INSTALL') { throw 'Update cancelled.' }
                $confirmed = $true
                if (!$owner.WaitForExit(30000)) { throw 'Sable is still running.' }
            }
            try { [IO.File]::Open($executable, 'Open', 'ReadWrite', 'None').Dispose() }
            catch { throw 'Exit Sable from its tray icon before updating.' }
            Install-SableFiles $stage $backup $files
        }
        $success = $true
    } catch {
        if ($confirmed -and $owner.HasExited) {
            Add-Type -AssemblyName PresentationFramework
            [void][Windows.MessageBox]::Show("Sable could not complete the update. $($_.Exception.Message)", 'Sable')
        }
        throw
    } finally {
        if ($lease) { $lease.Dispose() }
        if ($success -or ![IO.Directory]::Exists($backup) -or
            [IO.Directory]::GetFiles($backup, '*', 'AllDirectories').Length -eq 0) {
            try { [IO.Directory]::Delete($scratch, $true) }
            catch { Write-Warning "Remove temporary installation files from $scratch when it is available." }
        }
    }
    if ($fromApp) {
        $data = $env:SABLE_UPDATE_DATA
        $env:SABLE_UPDATE_DATA = $env:SABLE_UPDATE_HASH = $env:SABLE_UPDATE_PID = $null
        $quotedData = $data -replace '(\\+)$', '$1$1'
        Start-Process -FilePath $executable -WorkingDirectory $destination -ArgumentList ('--data-dir "' + $quotedData + '"')
        return
    }
    Write-Output "Sable v$($release.Version.ToString(3)) is ready in $destination."
    if (!$NoLaunch) {
        if (!$current) {
            try { Start-Process -FilePath (Join-Path $env:WINDIR 'explorer.exe') -ArgumentList ('"' + $destination + '"') }
            catch { Write-Warning "Open the folder manually: $destination" }
        }
        Start-Process -FilePath $executable -WorkingDirectory $destination
    }
}
