# Sable

Sable keeps secrets, logins, shortcuts and server connections close at hand in a compact Windows tray app with a local encrypted vault.

[**Download Sable for Windows x64**](https://github.com/odxxt/Sable/releases/latest) · [Install and update](docs/INSTALL.md) · [User guide](docs/USER-GUIDE.md) · [Documentation](docs/README.md)

## Sable Downloads in 9.9.3

Open **Settings → Plugins & modules → Sable Downloads**. Choose **Enable without downloading tools** for direct files or **Install tools and enable** for video support. If you used the preview, look under **Installed**. [Downloads guide](docs/DOWNLOADS.md)

## Signed Windows packages from 9.9.2

**First install or upgrading from 9.9.1 and earlier?** [Verify the download first](docs/INSTALL.md#first-install). Older updaters only check GitHub's checksum. Starting in 9.9.2, a trusted Sable installer verifies the publisher's signature before installing an update. Windows users need no TPM, private key, administrator rights or separate .NET installation. Windows may still show an unknown publisher because this is a package signature, separate from Authenticode.

**If a vault copy might have been exposed**, use a trusted build with the new rotation feature. Choose **Settings → Security & locking → Change app password → Also replace the recovery key**. Save the new key separately and change any exposed account credentials. Keep older keys for older backups.

<p align="center">
  <img src="docs/images/grid.png" width="300" alt="Sable's two-column grid with folders and saved entries">
  &nbsp;
  <img src="docs/images/network-change.png" width="300" alt="Sable reviewing a saved IP address, subnet mask and DNS change">
</p>

## Latest updates

- **Portable updates in 9.9.1.** See download progress in PowerShell and About Sable. Updates rename the app folder for the new version and repair matching Windows shortcuts and startup entries. Sable checks daily after a full-password unlock by default. Turn this off in About Sable.

- **Network change entries.** Save an adapter’s IPv4 or DNS settings and apply them from a single entry. Add either change or both, edit the dotted address fields, and review the values before applying.
- **Modules from GitHub.** Install signed official modules through **Settings → Plugins & modules → GitHub catalog**. You can also install a module ZIP you already downloaded.
- **Quieter clipboard suggestions.** Ping, Test port and DNS lookup suggestions use steady cards with separate Run and Dismiss controls.

See the [changelog](CHANGELOG.md) for earlier releases.

## What you can do

- Copy secret values, formatted text or login credentials. Sensitive copies clear after 30 seconds by default if Sable still owns the clipboard.
- Launch apps, files and commands. Optional modules add **PuTTY SSH**, **Windows Remote Desktop**, **Type clipboard** and **Network change** entries.
- Organize entries in nested folders with search, drag and drop, and row or grid views.
- Unlock with a password and an optional session PIN. Use the recovery key, encrypted exports or optional backups to recover or move data.

## Get started

Sable is available as a portable app for **Windows 10 and 11, x64**. The ZIP includes the .NET Desktop Runtime. For manual installation, follow these steps.

1. Download the **win-x64.zip** asset from the [latest release](https://github.com/odxxt/Sable/releases/latest) and [verify its origin](docs/INSTALL.md) before opening it.
2. Extract the entire ZIP to a writable folder and open **Sable.exe**.
3. Create or restore your vault. Keep your recovery key somewhere private outside the vault.
4. Open Sable from the tray or press **Ctrl+Alt+Space**, then choose **+ → New entry**.

For a manual upgrade, quit Sable first and copy your full data folder beside the new executable. Keep the original until you have tested the new copy. [Manual upgrade guide](docs/USER-GUIDE.md#updating-or-moving)

## Security

| Component | Purpose |
| --- | --- |
| [AES-256-GCM](https://csrc.nist.gov/pubs/sp/800/38/d/final) | Authenticated encryption for vaults, attachments and encrypted transfers |
| [Argon2id](https://www.rfc-editor.org/rfc/rfc9106) | Password key derivation with a random salt |
| [ML-KEM-1024](https://csrc.nist.gov/pubs/fips/203/final) | Establishes a fresh AES key per backup for new configurations since 9.8.1. Set a new backup password to upgrade legacy [RSA-OAEP](https://www.rfc-editor.org/rfc/rfc8017) configurations. |
| [ECDSA P-256](https://csrc.nist.gov/pubs/fips/186-5/final) | Verifies releases and checksum lists with a dedicated public key. Modules and catalogs use a separate key. |
| [HMAC-SHA256](https://www.rfc-editor.org/rfc/rfc2104) | Protects session PIN unlock alongside a process-only secret |
| [SHA-256](https://csrc.nist.gov/pubs/fips/180-4/upd1/final) | Checksums and fingerprints |
| [Windows DPAPI](https://learn.microsoft.com/en-us/windows/win32/api/dpapi/nf-dpapi-cryptprotectdata) | Protects local access with the Windows user context |

Sable is an unaudited preview. Read the [security design and limits](SECURITY.md) for recovery, clipboard, screen capture and external actions.

Sable keeps individual entry values encrypted while you browse and asks for your full vault password before exporting all entries. The [offline security review](docs/OFFLINE-SECURITY.md) explains which credentials protect each file, how to choose a passphrase, and how to upgrade an existing vault.

## Build and contribute

With the latest stable .NET 10 SDK on Windows (10.0.405 or newer in the .NET 10 series), clone the repository and run:

~~~powershell
.\build.ps1 -Portable
~~~

The script builds the portable app and runs storage and module checks. Rebuild portable copies to pick up [.NET security patches](https://learn.microsoft.com/en-us/dotnet/core/deploying/runtime-patch-selection). See [verification](VERIFICATION.md), the [module author guide](modules/README.md), and the [architecture](ARCHITECTURE.md). For a bug report, include the app and Windows versions and reproduce it with fictional data. [Open an issue](https://github.com/odxxt/Sable/issues)

## License

[MIT](LICENSE). See [third-party notices](THIRD-PARTY.md).
