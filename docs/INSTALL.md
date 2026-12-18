# Install and update Sable for Windows x64

## First install

Open PowerShell as your regular Windows user and run this line.

```powershell
irm https://raw.githubusercontent.com/odxxt/Sable/main/install.ps1 | iex
```

This downloads and runs the [official installer script](https://github.com/odxxt/Sable/blob/main/install.ps1) as your user. Review the script first if you prefer. You can also download the [portable ZIP](https://github.com/odxxt/Sable/releases/latest), extract the entire folder and run `Sable.exe`.

The script uses your Windows Documents folder, creates **Sable** inside it, opens that folder in Explorer and starts Sable. Keep its runtime files together. Sable stores a portable vault beside the executable by default. If Windows redirects Documents into OneDrive or a managed location, that storage may sync. Choose a local folder before installation if appropriate.

## Update an existing copy

**Exit Sable from the tray first.** Closing the popup can leave the app running. Keep a tested backup of your data. In the folder containing Sable.exe, open PowerShell and run:

```powershell
.\Sable.cmd update
```

For a copy in Documents\Sable, rerunning the installation one-liner also works. Both commands skip an equal or newer version. A successful upgrade launches Sable at the same path. Updating leaves the current and legacy data directories, backup files and installed modules in place. A subsequent app launch uses the usual vault rules. When both folders exist, Sable gives `SableLatch-data` priority over `Sable-data`.

### Earlier portable copies and custom locations

For a version before 9.9.0, open PowerShell **in its existing application folder** and run this command to upgrade that copy in place.

```powershell
& ([scriptblock]::Create((irm https://raw.githubusercontent.com/odxxt/Sable/main/install.ps1))) -InstallDir $PWD.Path -SableAction update
```

For a new installation in a different folder, supply an empty folder or a new path.

```powershell
& ([scriptblock]::Create((irm https://raw.githubusercontent.com/odxxt/Sable/main/install.ps1))) -InstallDir "$env:LOCALAPPDATA\Sable"
```

Append `-NoLaunch` to either custom command to skip Explorer and startup. For custom `--data-dir` setups, use that option and reopen Sable with your usual shortcut so it selects the intended vault. If a copy was originally installed elsewhere, the default one-liner creates a separate installation in Documents. It never searches your drives for vaults.

## Commands

Use these from the application folder. The standalone ZIP includes the command file and PowerShell script. They require no PATH changes.

| Command | Effect |
| --- | --- |
| `.\Sable.cmd version` | Show the local version offline. |
| `.\Sable.cmd check` | Compare it with GitHub’s latest stable release. |
| `.\Sable.cmd update` | Download a newer stable Windows x64 build, verify it, update the application and launch it. |
| `.\Sable.cmd notify-on` | Enable a daily GitHub check starting with the next app launch. |
| `.\Sable.cmd notify-off` | Disable future notification checks. |

Notifications are off by default. When enabled, a newer Windows package triggers a standard Windows tray notification. Windows notification settings can suppress it. Only an explicit update command installs a release. The preference travels with the app as `update-notifications.enabled`. The last check time lives under `%LOCALAPPDATA%\Sable` and is shared across copies on this account.

## Verification and recovery

The installer gets the stable tag, exact asset size and SHA-256 digest from GitHub’s release API. It checks the downloaded ZIP, package paths, required files and executable version before changing the installation. The script and release metadata share GitHub as their trust source. This build is unsigned. Windows may ask you to verify the publisher or block a downloaded script.

If a check fails, confirm access to GitHub, exit the tray app and retry. A locked file during replacement triggers restoration of the previous application files. If Windows prevents restoration, keep the reported staging folder. After a power loss or interruption, extract a verified ZIP into a fresh folder and copy the complete data folder beside the new executable, keeping the original for recovery. Data saved by 9.8.1 or later may require a compatible reader.

Sable.cmd respects configured execution policies. When all policy scopes are unconfigured, it requests RemoteSigned for its child shell only. If local policy or a downloaded file restriction prevents running the command, use the manual ZIP procedure. Follow your organization’s Windows policy.
