# Modules for Sable

Connection placement is automatic: installed, enabled packages with `handler: "putty"` or `handler: "rdp"` appear under **New entry → Connection**. Other installed modules appear under Extras by default. Optional `category: "connection"` or `category: "extras"` groups a supported handler; category alone never adds a host capability. The root fits three or four categories without scrolling. No module installer appears in entry creation; use Settings → Plugins & modules. This is host-owned categorization, not a new permission or executable plugin hook. Unsupported handlers still fail validation.

Modules add entry types and actions while keeping Sable small. Open **Settings → Plugins & modules → GitHub catalog** to download verified official packages, or use **Install from ZIP…** for a package you already have. Installed modules show a check and version and open their settings. Sable checks the catalog when you open it.

The Downloads-capable host also offers **Sable Downloads** as an optional utility in Plugins & modules. It opens from **New entry → Extras** and keeps its queue outside saved entries. The sample `sable.downloads` descriptor can be packaged for the official catalog with the existing publisher signature. [Sable Downloads guide](../docs/DOWNLOADS.md)

## Start with a sample

1. Copy `samples/quick-note` to your own folder.
2. Edit `manifest.json` in a text editor. Give your module a unique ID, such as `yourname.quick-note`, and change its name and fields.
3. Put `manifest.json` at the root of a ZIP, not inside another folder. Or run:

   ```powershell
   .\Pack-Module.ps1 -Folder .\samples\quick-note -Destination .\my-note.zip
   ```

4. Install the ZIP in Sable and review its permission summary.
5. Choose **+ → New entry**, then **Extras** and your module's described starter (or its declared category). Enter a name and its values, then save. Only connection handlers are grouped under Connection.

You do not need Visual Studio, a compiler, a developer account or a signing certificate to make a community module. The sample ZIP in `packages/example.quick-note.zip` is ready to try. Community modules show **Not reviewed by Sable**.

## API 1: data-only packages

This release interprets a small JSON definition; it does not run a module's JavaScript, Python, PowerShell, DLL, EXE or XAML. This is a deliberately restricted first API, not a general-purpose code sandbox. Arbitrary executable modules, custom layouts, toolbar contributions and background tasks are not supported. New sensitive integrations require reviewed host capabilities.

The complete ZIP may contain only:

| File | Required | Purpose |
| --- | --- | --- |
| `manifest.json` | Yes | Identity, version, entry fields and actions |
| `README.md` | No | Author documentation; never executed |
| `LICENSE` | No | Your module license |
| `module.sig` | Official modules only | Raw ECDSA P-256/SHA-256 signature over the exact manifest bytes, IEEE P1363 format |

Limits: 256 KiB ZIP and expanded total, 64 KiB per member, 16 fields, 6 actions and 100 installed modules. Paths, duplicate names, symlinks and additional files are rejected. JSON property names are case-sensitive; unknown properties and duplicate properties are rejected.

### Manifest

```json
{
  "apiVersion": 1,
  "id": "yourname.quick-note",
  "version": "1.0.0",
  "name": "Quick note",
  "author": "Your name",
  "description": "Save and copy an ordinary note.",
  "icon": "note",
  "handler": "fields",
  "fields": [
    { "key": "body", "label": "Note", "kind": "multiline", "required": true }
  ],
  "actions": [
    { "id": "copy", "label": "Copy note", "kind": "copy", "field": "body" }
  ]
}
```

IDs have two or more dot-separated lowercase segments. The `sable.*` namespace is reserved for verified official packages; earlier reserved IDs remain compatible. Version is a numeric version such as `1.0.0`. Icons: `note`, `terminal`, `mail`, `lock`, `desktop`, `keyboard`. Field kinds: `text`, `multiline`, `secret`.

`copy` is a host operation. It can target only a declared **non-secret** field. A module defining any secret field produces sensitive entries, so the host's secret clipboard clearing/history policy also applies to its permitted copy operations. The package never receives an entry object, field values or encryption keys. The first copy asks for approval; **Don't ask again** is scoped to that entry, action and module manifest. The Plugins page can reset remembered approvals.

`handler: "putty"` requests the reviewed host integration. It uses the fixed protected PuTTY form and cannot declare replacement fields, custom arguments or scripts. Community packages can request it, but remain community packages and require the same connection review and executable verification.

### Ask an AI to make a module

Give the AI this document and the sample, then use a request like:

> Create a Sable API 1 community module ZIP. Use the fields handler, a unique lowercase dotted ID, and only supported properties. Add these fields: [describe them]. Declare passwords as secret fields and never create copy actions for secret fields. Use host-managed copy actions for these ordinary fields: [describe them]. Include a short README explaining the module. Put manifest.json directly at the ZIP root. Do not include executable code, network requests, HTML, XAML or scripts.

Sable validates the result; an AI-generated package does not receive special trust.

## PuTTY SSH 1.0

Install the included official PuTTY module, then use **+ → New entry → Connection → SSH · PuTTY**. Enter name, host, username and password. **More options** includes port, one expected server fingerprint, IPv4/IPv6 preference, SSH compression, keepalive (0-600 seconds) and terminal font/size.

Click the entry to launch PuTTY by default; right-click → Edit opens its fields. The independent Run action and primary Copy / Run / Run and copy choice use host-owned behavior, not package code. The first connection reviews the destination, with an optional **Don't ask again for this connection**. Editing the destination/options, changing the module manifest, changing the PuTTY executable or moving to a new machine invalidates the remembered approval.

The app detects the standard PuTTY installation directories. In the module's settings, choose a different installed `putty.exe` or follow the official download link. PuTTY is not bundled. It must be a locally installed, Windows-trusted executable signed by **Simon Tatham**, with PuTTY identity and version 0.77 or newer. The handoff was exercised against PuTTY 0.85; other supported versions require compatibility testing.

Passwords stay in the encrypted vault. Sable creates a local-only, unpredictable, single-instance Windows pipe, launches PuTTY directly and checks that the pipe client is that exact launched process before writing the password. The command line contains the pipe name, never the password. The launch handoff does not send passwords through the clipboard, environment, files or logs. An explicit Copy or Run and copy choice separately uses the host's sensitive clipboard path. The host clears its mutable transfer buffers. Access to a connection can leave transient copies in .NET and PuTTY memory.

A temporary **non-secret** PuTTY session is created under the current user's PuTTY registry Sessions key to avoid inherited logging, proxy commands or other saved-session behavior. It is deleted after the handoff. A process crash may leave an inert session entry behind; it contains no password. Server host-key checking stays enabled. Do not accept an unknown or changed host identity without verifying it independently.

Locking cancels pending password delivery; the pending child process is stopped if delivery fails. Established SSH sessions stay open after Sable locks. The 15-second delivery timeout does not limit how long the SSH session may remain open.

**Not in this release:** SSH private-key storage/authentication, existing PuTTY saved sessions, jump hosts/proxies, tunnels, remote commands, rich-text composition, image/file attachments or arbitrary executable module code. These need separate host capabilities and tests. HTML clipboard preservation is now part of the built-in Secret type (including sensitive clipboard handling). The RDP host capability is also available; see [RDP implementation](../docs/RDP-DESIGN.md).

## Type clipboard 1.0

Install from the GitHub catalog or a signed ZIP. The package uses ID `sable.type`, `handler: "type"`, `icon: "keyboard"` and `category: "extras"`. It requires host 0.9.3+. Earlier hosts reject unsupported handlers.

The host owns target selection, clipboard reading, bounded input and cancellation; a package supplies no executable code and cannot define replacement fields/actions. Global non-secret settings live in `type-host.json` to support locked tray use; entry overrides remain encrypted. See [the Type guide](../docs/TYPE-CLIPBOARD.md) and [sample](samples/type/README.md).

## Updates, removal and recovery

Install an updated ZIP with the same ID and author. API 1 rejects downgrades and changes to field names/types or the handler; publish a new ID for a changed storage schema. Stored entries carry a schema fingerprint so an incompatible replacement cannot reinterpret an old secret as ordinary text.

Disable or uninstall a module from its settings. Its encrypted entries remain and show **Module unavailable**. Reinstall a compatible package to use them again. Backups and exports preserve entries and schema bindings, but never install packages or transfer local permissions. Restore the data, reinstall the module, locate PuTTY on the new PC, and review the connection again.

Module settings use the vault's encrypted extension settings. Package manifests are public metadata stored in `Sable-data/modules` (or the existing `SableLatch-data/modules`); keep credentials out of manifests and package documentation.

## Catalog and publisher trust

The shipped publisher public key is `publisher.pub`. Official manifests and `catalog.json` are verified against it. The catalog envelope holds base64 `payload` and `signature`; its signed payload is a JSON array of name, description, URL and ZIP SHA-256. Downloads are restricted to HTTPS under the official `raw.githubusercontent.com/odxxt/Sable/` repository path, with no redirects. Packages must also have a verified official manifest signature. No automatic background catalog checks or updates occur.

See [Publishing](../docs/PUBLISHING.md) for catalog updates. Install from ZIP works offline after you download the package.

Official signing material must remain outside the repository and release archives. Back up the publisher private key and keep its unlock password separately. Losing the key requires an explicit trust-key transition in a future app version. A valid signature verifies publisher identity and package integrity; it is not an independent security audit.

## Remote Desktop 1.0

`handler: "rdp"` and `icon: "desktop"` request the host-owned RDP editor and launcher. Fields and actions must be empty, just like the protected PuTTY capability: ZIP authors cannot add credential extraction, arbitrary arguments, shell commands or executable files. See `samples/rdp/manifest.json`. A community example must use its own namespace rather than `sablelatch.*` and omit the official signature.

Install Remote Desktop from the GitHub catalog, then choose **New entry → Connection → Remote Desktop**. Host 0.9.1 launches on the default row click. **When I click the entry** supports Copy, Run and Run and copy; the menu also offers explicit Launch / Launch & copy. **More options** groups domain, port and initial full-screen preference. The first-use review is remembered only on this Windows environment; destination, account, client, launch mode, host resource policy or package changes require a new review. Disabling/uninstalling preserves encrypted entries. Windows verifies the server certificate and offers its normal warning/choice when verification fails, subject to policy. See the [user guide](../docs/USER-GUIDE.md#remote-desktop) for setup and limitations.

Native display defaults and remote clipboard support are implemented by the host without changing the signed module schema. The package supports host 0.8.0+, whose original embedded RDP window differs from the current native mstsc path.

## Network Profile 1.0

The signed `sable.network-profile` ZIP enables **New entry → Extras → Network change** in Sable 9.8.0. The `network-profile` handler requires the official signature and reserved ID. Its manifest supplies neither fields nor actions. Sable owns the editor, validation, review, and administrator operation. See the [user guide](../docs/USER-GUIDE.md#network-change).
