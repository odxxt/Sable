# Install and update Sable for Windows x64

## First install

Open PowerShell as your regular Windows user and run this line.

```powershell
irm https://raw.githubusercontent.com/odxxt/Sable/main/install.ps1 | iex
```

This downloads and runs the [official installer script](https://github.com/odxxt/Sable/blob/main/install.ps1) as your user. Review the script first if you prefer. You can also download the [portable ZIP](https://github.com/odxxt/Sable/releases/latest), extract the entire folder and run `Sable.exe`.

The script uses your Windows Documents folder, creates **Sable** inside it, opens that folder in Explorer and starts Sable. Keep its runtime files together. Sable stores a portable vault beside the executable by default. If Windows redirects Documents into OneDrive or a managed location, that storage may sync. Choose a local folder before installation if appropriate.

## Update an existing copy

In **Settings → About Sable**, choose **Check for updates**. This manual check works even with daily notifications off. When a release is available, press **Update to v… and restart**. Stay on the page while Sable verifies the package. It closes the vault, updates this copy and reopens with the same data folder. Unlock with your full password.

**Getting the button on the first 9.9.0 build.** Open **Settings → About Sable → Open app folder**, exit from the tray, then run the installation one-liner from that folder. The original local updater compares just the public version, so it skips this refresh. The refreshed copy reports **v9.9.0 (build 1)** with `.\Sable.cmd version`.

### From PowerShell

**Exit Sable from the tray first.** Closing the popup can leave the app running. Keep a tested backup of your data. In the folder containing Sable.exe, open PowerShell and run:

```powershell
.\Sable.cmd update
```

The installation one-liner checks Documents\Sable, LocalAppData\Sable, the current directory, running copies and Sable's Windows startup entry. It upgrades a single detected copy in place, skips an equal or newer build and stops if it finds several. If it finds none, it installs in Documents\Sable. It cannot discover every closed portable copy. Open PowerShell in the intended folder or use the explicit folder command below.

Updating preserves the current and legacy data directories, backup files and installed modules. When both data folders exist, Sable gives `SableLatch-data` priority over `Sable-data`.

### Earlier portable copies and custom locations

To select one specific copy, exit Sable and open PowerShell **in its existing application folder**. Run this command to upgrade that copy in place.

```powershell
& ([scriptblock]::Create((irm https://raw.githubusercontent.com/odxxt/Sable/main/install.ps1))) -InstallDir $PWD.Path -SableAction update
```

For a new installation in a different folder, supply an empty folder or a new path.

```powershell
& ([scriptblock]::Create((irm https://raw.githubusercontent.com/odxxt/Sable/main/install.ps1))) -InstallDir "$env:LOCALAPPDATA\Sable"
```

Append `-NoLaunch` to either custom command to skip Explorer and startup. For custom `--data-dir` setups, use that option and reopen Sable with your usual shortcut so it selects the intended vault. Subsequent in-app updates preserve this path.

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
