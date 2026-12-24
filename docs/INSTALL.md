# Install and update Sable for Windows x64

## First install

**Windows 10 and 11, x64.** Use Windows PowerShell 5.1 or PowerShell 7. The app includes the .NET Desktop runtime. Signature verification uses Windows software, so the publisher's hardware and private key are never needed on your PC.

**For 9.9.2 and for migration from earlier versions**, download the [six publisher assets](https://github.com/odxxt/Sable/releases/tag/v9.9.2) into a new folder. Use the named Sable source ZIP instead of GitHub's automatic source archives. Open PowerShell there. Before running any script, compare the installer hash with a value received independently from the publisher or your administrator.

```powershell
Get-FileHash -Algorithm SHA256 -LiteralPath .\install.ps1
```

The 9.9.2 installer SHA-256 is `15F54DE2328F2C3B11C61C3AE5C6AE6F2B92C2DCC1EDB6C0082F305AC17B7866`. A value read from the same download account is a cross-check only. Stop if it differs or if you cannot establish trust. Never run a web response directly. If your device policy blocks unsigned scripts, use an administrator-approved verification channel. This release does not have Windows Authenticode signing.

With the authenticated script, verify all six files offline. The verifier checks the package, its signature, the bundled installer and application version, the source ZIP and the signed checksum list. It does not start the app.

```powershell
& .\install.ps1 -SableAction verify -Package .\Sable-v9.9.2-win-x64.zip -PackageVersion 9.9.2.0 -VerifyBundle
```

After a successful check you can extract the complete verified Windows ZIP. To verify only the Windows ZIP, keep its adjacent `.zip.sig` file and the matching trusted script, and omit `-VerifyBundle`. A fresh installation can also use the verified helper to download the latest signed version. See [release verification](https://github.com/odxxt/Sable/blob/v9.9.2/docs/RELEASE-TRUST.md).

After establishing that trust, open PowerShell as your regular Windows user in the folder containing the verified helper.

```powershell
$installer = (Resolve-Path -LiteralPath .\install.ps1).Path
& $installer
```

The script shows download and verification progress. On a new installation it uses a versioned folder under Documents, opens the folder in Explorer and starts Sable. Keep the portable runtime files together.

Sable's default data folder sits beside the executable. If Windows redirects Documents to OneDrive or another managed location, use a local destination if you want to keep vault files off that sync service.

For manual installation, extract the entire Windows x64 ZIP to a writable folder and run `Sable.exe`. [Latest release](https://github.com/odxxt/Sable/releases/latest)

## Update an existing copy

For 9.9.1 and earlier, follow the first-install verification above, then use the verified helper from outside your old app folder. Older updaters trust GitHub checksums only. For a verified 9.9.2 or later installation, follow these steps.

1. Open **Settings → About Sable** and select **Check for updates** above **Open app folder**.
2. If Sable finds a new version, choose **Update to v… and restart**. About shows the transfer and verification stages. Stay on that page until Sable restarts.
3. Unlock with your full password. Check that Sable is opening your intended vault.

When the public version changes, the updater renames your existing dedicated app folder in the same parent directory. For example, `D:\Tools\Sable v9.9.1` can become `D:\Tools\Sable v9.9.2`. The move keeps both portable data directories, their contents and unrelated files in that app folder. When both portable data folders exist, Sable uses `SableLatch-data` before `Sable-data`. In-app updates keep the active data path, rebasing it if it sits inside the folder being moved.

The updater retargets shortcuts for this copy on your Windows Desktop, Start menu and Startup folder, and the matching Sable Windows startup entry. Taskbar pins, custom launchers and other references may need a manual update.
If a vault backup rule points to an absolute path inside the old app folder, update its destination in Settings after the move.

### From PowerShell

Exit Sable from its tray icon and keep a tested backup. If a terminal or other application is holding the app folder open, close it or work from the parent directory.

The trusted installer finds existing versioned and legacy copies in the usual Documents and Local AppData folders, as well as the current folder, running copies, a remembered location and the Sable startup entry. It skips equal or newer builds and asks you to choose a folder if it finds several copies. A closed portable copy in a custom location can require an explicit path.

Use the following from the parent folder and substitute the name of your existing app folder for `.\Sable`.

```powershell
$installer = (Resolve-Path -LiteralPath .\install.ps1).Path
& $installer -InstallDir '.\Sable' -SableAction update
```

Once you have a verified build with a release key, you can use the bundled updater from its parent directory. Substitute your installed folder name. The 9.9.1 helper predates signature enforcement.

```powershell
& '.\Sable v9.9.2\Sable.cmd' update
```

### Earlier portable copies and custom locations

If a shortcut starts Sable with a custom `--data-dir`, use About Sable to preserve that choice automatically. For the PowerShell installer, pass the data folder with `-DataDir` or use `-NoLaunch` and reopen Sable with your usual shortcut after checking its target and data arguments. An external data folder stays at the same path.

```powershell
& $installer -InstallDir 'D:\Tools\Sable' -SableAction update -DataDir 'D:\Vaults\Work'
```

To make a new installation at an explicit path, choose an empty folder or a path that does not exist.

```powershell
& $installer -InstallDir "$env:LOCALAPPDATA\Sable v9.9.2"
```

Use `-NoLaunch` to skip Explorer and app launch.

## Automatic checks and commands

Automatic checks are on by default in v9.9.1, including for upgrades. Sable checks GitHub at most once per day after you unlock with your full password. If a new build is available, **Review update** opens About Sable. **Later** dismisses the prompt. Installing still requires you to select the update button. Turn off **Check daily after full unlock** in About Sable to use manual checks only.

Run these commands against your installed copy. The ZIP includes both supporting files and requires no PATH changes.

| Command | Effect |
| --- | --- |
| `Sable.cmd version` | Show the installed version offline. |
| `Sable.cmd check` | Compare the installed build with the latest stable release. |
| `Sable.cmd update` | Download, verify and install a newer stable Windows x64 release. Exit the tray app first. |
| `Sable.cmd notify-on` | Enable daily checks after full-password unlock. |
| `Sable.cmd notify-off` | Disable daily checks. |

The preference travels with the app as `update-notifications.disabled` when daily checks are off. The check timestamp lives under `%LOCALAPPDATA%\Sable` and is shared across copies on the same Windows account.

## Verification and recovery

A provisioned installer checks a dedicated release signature over the package identity, version, size and digest. It then checks the ZIP bytes, paths, required files and executable version before replacing any application files. If verification fails, stop and obtain a verified release from the publisher. A ZIP signature does not provide Windows Authenticode publisher identity.

If a versioned target folder already exists, check which copy has your vault. The installer stops before replacing an occupied target. If Windows prevents the rename, close any processes using the folder and retry from its parent directory. If a migration is interrupted, retry the installer against the same installation parent so it can recover. If recovery itself reports a staging folder, keep that folder and both installation paths until the vault and shortcuts have been checked.

For manual recovery, extract a verified ZIP into a fresh folder and copy the complete data folder alongside it, keeping the original for recovery. Data saved by v9.8.1 or later may require a compatible reader.

`Sable.cmd` respects configured PowerShell execution policies. When all scopes are unconfigured, it requests RemoteSigned for its child shell only. Use the manual ZIP procedure if your local policy restricts script execution.
