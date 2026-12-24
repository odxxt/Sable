# Security design and verification limits

## Optional Downloads module

Sable 9.9.3 includes the module descriptor in the signed host. No external ZIP can claim its ID or handler. Each vault opts in separately. New launchers open the panel without reading the clipboard unless you select a clipboard action. Existing choices are preserved.

The queue uses Windows account protection. Downloaded files, partial files and tool workspaces are outside vault encryption. An active transfer can finish while locked. Optional video tools are third-party executables running as the current Windows user. Sable checks their pinned hashes, but they are not sandboxed. A local process inspector may see submitted links. See [Downloads](docs/DOWNLOADS.md) for details.

## Standalone distribution and updates

The [PowerShell installer](install.ps1) runs with the invoking user's rights. From 9.9.2 onward it authenticates the stable channel, filename, version, byte count and SHA-256 digest with a dedicated public key. Verification uses the Windows software provider and requires no TPM. A separate signed checksum list also covers the release source ZIP and installer. Release discovery still depends on GitHub. Version 9.9.1 uses GitHub checksums only. Establish trust independently for first installs and migrations. Windows Authenticode signing remains pending. See [release trust and operator checks](docs/RELEASE-TRUST.md).

The updater stages files outside the application folder and accepts application binaries, fixed presets, notices and update commands. It replaces matching program files and attempts rollback on failure. It never reads vault contents or credentials. Keep a separate tested backup for storage failure or interrupted writes.

The notification preference lives beside the program. Automatic checks are enabled by default and start after full unlock. GitHub receives standard connection information such as the IP address and a generic Sable user agent. The check sends no vault contents, paths or device identifiers and never installs a release. [Details](docs/INSTALL.md)

This document describes the implemented preview, not a certification or security guarantee.

## Public source and copied files

The design assumes anyone can read the code and know the on-disk format, algorithms, and cost settings. Confidentiality depends on credentials and randomly generated keys. Each new vault has its own 256-bit data key and independently generated recovery key. Random salts make the same password yield different wrapping keys, and fresh AES-GCM nonces make repeated encryption under one key safe within its usage limits. Salts, nonces, and work factors can be public. Randomizing work factors would create weaker files and unpredictable unlock costs. [RFC 9106](https://www.rfc-editor.org/rfc/rfc9106.html#section-4) · [Microsoft cryptography guidance](https://learn.microsoft.com/windows/win32/secbp)

| Files someone obtains | What protects the data |
| --- | --- |
| Vault and attachment files alone | Normal unlock requires the registered Windows user environment and app password. The random recovery key is the intentional portable recovery path. |
| Encrypted backup | Separate backup password and the recovery key for that backup. |
| Encrypted export | Export passphrase alone. A copied export can be guessed offline, so use a long, unique passphrase. |
| Saved recovery-key file | This file is readable by design. Keep it separate from vault copies and backups. |

A compromised Windows account, an unlocked process, and a full-system/profile compromise have different exposure from file-only theft. Full-disk encryption helps protect an offline drive. Turning on BitLocker does not protect files already copied elsewhere. [Microsoft BitLocker overview](https://learn.microsoft.com/windows/security/operating-system-security/data-protection/bitlocker/)

### Password profiles and upgrade

| Profile | Argon2id parameters | Uses |
| --- | --- | --- |
| v1 | 64 MiB, 3 passes, 1 lane | Existing passwords and archives. The separate, attempt-limited session PIN also uses this cost. |
| v2 | 128 MiB, 3 passes, 1 lane | New vault passwords, password changes and recovery, new backup-password configurations, and new exports. |

Both profiles use a random 16-byte salt and a 32-byte result. The format selects a fixed, bounded profile and the password envelope authenticates that format. Work memory is allocated during derivation, with no additional background worker. The increase is Sable's desktop profile, distinct from the RFC's exact parameter sets. [RFC 9106](https://www.rfc-editor.org/rfc/rfc9106.html#section-4) · [OWASP Password Storage Cheat Sheet](https://cheatsheetseries.owasp.org/cheatsheets/Password_Storage_Cheat_Sheet.html)

The new app reads both versions. Opening an older vault leaves its password gate intact. Use **Change password** to upgrade it explicitly, and set a new backup password in **Backups & restore** to upgrade future backups. Previous copies and archives retain their original protection. A v2 vault, backup, or export requires a build that supports v2.

### Reviewing the public release

- Use [GitHub CodeQL's C# checks](https://docs.github.com/en/code-security/reference/code-scanning/codeql/codeql-queries/csharp-built-in-queries) for source and [NuGet Audit](https://learn.microsoft.com/en-us/nuget/concepts/auditing-packages) for direct and transitive dependency advisories. Check [Microsoft's .NET security releases](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) separately because the portable build bundles its own runtime.
- Official integrations include [Microsoft's NuGet MCP](https://learn.microsoft.com/en-us/nuget/concepts/nuget-mcp-server) for package findings, [Snyk MCP](https://snyk.io/articles/snyk-mcp-cheat-sheet/) for source and dependencies, and [Semgrep MCP](https://semgrep.dev/blog/2026/semgrep-mcp-server/) for AppSec Platform findings. [Cloudflare MCP](https://developers.cloudflare.com/agents/model-context-protocol/cloudflare/servers-for-cloudflare/) covers Cloudflare account and service configuration. Keep analysis scoped to repository source and synthetic fixtures. Exclude vault folders, signing keys, backups and recovery-key files.

## Explicit script fields and recovery-key files (0.9.1)

PowerShell can receive this entry's name and numbered values only when its field-access option is enabled. A random first-instance, local-only named pipe restricts access to the current Windows SID and checks the connected PID against the live process handle. The command line contains a fixed loader and pipe name, not the user script or bound values. No value is inserted into script source, environment variables or a temporary script file. Buffers are zeroed after transfer; managed strings and process memory cannot be guaranteed immediately erased. A trusted script can still print/transmit values and Windows auditing can record execution. Administrator mode requests normal UAC; it does not bypass policy. See [the full transport and limits](docs/ENTRY-MODEL.md#storage-and-transport).

Save key deliberately exports a **readable, unencrypted recovery-key file** to the user's chosen location. The UI identifies that sensitivity. This is independent of encrypted backups/exports: anyone with the recovery key and vault can recover the vault. Keep that file private and separate from the app's data directory. Clicking the revealed key copies it with the existing protected two-minute clipboard timeout.

## Vault encryption

Sable preserves existing payload, attachment, recovery, and Windows binding identifiers for compatibility. Shortcuts, arguments and preferences are encrypted inside the same vault as secrets.

- A cryptographically random 32-byte data key encrypts the JSON metadata using AES-256-GCM, a fresh 12-byte random nonce per write, and a 16-byte tag.
- Associated data includes the cryptographic context, vault identifier, and purpose. Each attachment has its own nonce/tag and associated data that includes its attachment ID.
- The password wrapping key encrypts the data key. The entire password gate is then protected by **current-user DPAPI**, with app-specific entropy incorporating the Windows MachineGuid. Neither a password hash usable as a decryption bypass nor a plaintext data key is written to disk.
- A separate random 256-bit recovery key encrypts the same data key. The displayed SL1 representation contains eight groups of hexadecimal key material and an eight-character SHA-256 checksum. The checksum detects transcription errors; it adds no secret entropy.
- The recovery key is shown only at generation. A user who authenticates normally can replace the current recovery gate. Replacing the recovery key generates a new data key and re-encrypts the index, every entry and every attachment. An older vault copy and its recovery key cannot open vault versions saved afterwards. Changing only the password rewraps the current data key. After a suspected exposure, change the password, replace the recovery key and rotate the affected account credentials. Older copies and backups stay readable with their original credentials.

DPAPI and MachineGuid provide practical Windows-user/installation binding, **not TPM-backed non-exportable hardware binding**. Windows profile/OS clones, privileged recovery, or a compromised system are outside the copied-vault-file threat model. Someone possessing the recovery key and vault can deliberately recover it elsewhere.

New app, backup and export passwords require at least 15 Unicode code points and at most 1,024 UTF-16 units. Sable checks a small offline list of whole passwords and common sequences or repeats. It does not query a breach service or estimate entropy. New PINs require 6–12 digits and exclude simple repeated or sequential patterns. Existing passwords and PINs still work. The [NIST verifier guidance](https://pages.nist.gov/800-63-4/sp800-63b/authenticators/) informed this policy. Offline file protection also depends on using a long, unique, randomly generated passphrase.

## Process and PowerShell hardening

- Sable asks Windows Error Reporting to leave heap contents out of its crash reports and disables legacy in-process extension points such as AppInit DLLs. Native imports resolve from System32 only. Malware running as the same user is still outside the boundary.
- The network helper and elevated PowerShell actions restrict module discovery to Windows PowerShell's built-in modules. Elevated actions that rely on automatic discovery of third-party modules may need changes. Non-elevated actions regain the original search path after the loader reads its packet. User scripts, explicit imports and environment variables remain trust decisions.
- Save key creates a new text file and refuses existing files, linked destination folders, the application, vault and configured backup directories. These checks help avoid accidental co-storage. They cannot prevent later file moves, sync, all filesystem aliases or malicious local interference.

## Backup encryption

The development build creates an ML-KEM-1024 backup key pair. It stores the public encapsulation key and protects the 64-byte private seed with AES-256-GCM under the Argon2id-derived backup-password key. Automatic backups need only the public half. Versions 1 and 2 used RSA-3072 with OAEP-SHA256. Resetting the backup password enrolls a fresh ML-KEM key for future archives. [NIST FIPS 203](https://csrc.nist.gov/pubs/fips/203/final)

Each v3 archive uses a fresh encapsulation and the resulting 32-byte shared secret as its AES-256-GCM key. Its inner package holds the encrypted vault index, authenticated attachment blobs and the recovery gate. Restoring requires both the backup password and the recovery key valid when that backup was created. The exact format, migration and limits are in the [offline security review](docs/OFFLINE-SECURITY.md).

Older backups need their original passwords/keys. Restoring creates a new app-password gate for the destination Windows environment. Retention only deletes archives generated for the same vault ID after a successful new archive write.

## Password-only transfer exports

An export contains entries, folders and attachment bytes inside one authenticated AES-256-GCM envelope. Its key uses the Argon2id profile for its format and a fresh random 16-byte salt per export. AES uses a fresh 12-byte nonce and 16-byte tag. Associated data binds the format, fixed KDF suite and encryption purpose. Only the format marker, salt and encryption envelope are readable.

The whole payload is authenticated and validated before import writes. Unknown provider payloads/version numbers survive; item/folder/attachment identifiers are remapped on merge. Destination credentials/settings are preserved. Save failures may leave unreferenced encrypted attachment blobs; the existing orphan-cleanup path can remove those. No plaintext transfer temporary file is written. Serialization strings/JSON copies have the memory limitations described below. Imports/exports run only on request and have no permanent cache, service or listener.

Unique salts prevent reusable precomputed rainbow-table attacks. They do not prevent offline guessing against one file, and encrypted files cannot enforce the UI's attempt budget. A long unique passphrase is necessary; encryption does not make weak passwords impossible to guess. The recovery key cannot rescue a forgotten export password. Backups intentionally retain their separate two-credential requirement.

Reference: [OWASP Password Storage Cheat Sheet](https://cheatsheetseries.owasp.org/cheatsheets/Password_Storage_Cheat_Sheet.html).
## Memory and clipboard

In index version 2, labels, descriptions, folder names and presentation flags are available while browsing. Each entry's value, username, password, script bindings and advanced configuration stay in an AES-GCM record. HKDF-SHA256 derives its key from the vault data key and a purpose string including the vault and entry IDs. Authenticated data binds the same IDs. Windows protects the idle session key and quick-PIN process secret with same-process CryptProtectMemory. Lock invalidates the session used by existing entry references. The [offline security review](docs/OFFLINE-SECURITY.md) describes compatibility, operations that expose plaintext and limits on compromised endpoints.

### Process-only quick PIN

The full password is required after every process start. PIN enrollment (6–12 ASCII digits, with 4–5 digits accepted for existing PINs) stores a random salt, configuration ID, and Argon2id verifier only inside the encrypted vault document. A successful full-password unlock creates an in-memory `QuickUnlockSession`. Its AES-GCM gate wraps the vault data key under HMAC-SHA256(random 256-bit process secret, PIN-derived verifier), with vault/configuration-specific associated data. The ticket retains a copy of the salt, encrypted gate, and process secret, never the raw PIN or verifier. It is never serialized to disk.

On quick lock, the active data key is zeroed and the document/editors are released. A PIN attempt repeats Argon2id, derives the gate key with the process secret, decrypts the ticket, then authenticates the current vault document. The configuration ID and password salt must still match. An old ticket is rejected after PIN or full-password changes. Five failed PIN attempts destroy the ticket, and a synchronized gate serializes validation and ticket disposal. The UI holds a submission latch through verification and 650 ms of feedback, clears the input, and disables typing until it is ready again. Exit or sign-out retires it. Restarting cannot reset the PIN attempt budget because no ticket survives; a full password is required to mint another one.

PIN unlock is only a convenience for reopening the running app. It cannot verify the full password for PIN changes, password changes, or recovery-key replacement, and it does not replace either backup credential. Users can disable PIN or fall back to the full password. The PIN is **not Windows Hello, TPM-backed authentication, or additional protection against a compromised process**. Someone who can read or modify the process, dump memory, or run trusted in-process extensions is outside this boundary; captured ticket material can be attacked offline. A short PIN offers substantially less entropy than a strong full password. PIN input uses the keyboard only.

Key byte arrays and temporary plaintext serialization buffers are zeroed where owned. .NET/WPF strings, JSON internals, garbage collector copies, OS clipboard copies, paging, and crash dumps cannot be guaranteed erased. The app drops references and explicitly clears editors on lock; it does not claim complete memory erasure. Argon2's temporary memory is eligible for collection at operation boundaries.

Secret copies include Windows clipboard history/cloud-exclusion formats. Cleanup checks the clipboard sequence number and, for text, a digest before clearing. A later clipboard item is left untouched. Other clipboard applications and programs running as the user can read copied values. Clipboard clearing is also attempted on lock/exit when the user has enabled it.

### Clipboard network suggestions (0.9.6)

Built-in Ping/Test port suggestions read CF_UNICODETEXT only while the unlocked All items list is visible and not minimized, after checking ownership and sensitive/history-exclusion markers. Folders do not scan or display suggestions; returning to All items checks the current clipboard. An allocation above 1,026 bytes is skipped without copying its contents; parsed text is limited to 512 UTF-16 characters. A bounded linear scanner extracts canonical IPv4 and inline or clearly labelled ports. It rejects leading-zero/zero/out-of-range ports and ambiguous separate-port pairings. Whole hostname/IPv6 targets retain strict validation; a portless DNS suggestion requires a dot, excluding ordinary single words. At most three normalized suggestions are retained in the visible controls; raw text is not logged or persisted. One-copy dismissal tracks only the clipboard sequence number and target slot, never raw content. The first X click persists an encrypted explanation-seen boolean; later X clicks dismiss directly. Permanent dismissal saves the encrypted global off preference. Other apps may omit sensitive marks, so this is not a universal secret detector.

Only an explicit click launches a fixed trusted diagnostic, with the normalized host/port revalidated by the existing launch handler. The rest of the clipboard is never executable source. No vault entry, module, background scanner or automatic network request is required; the global encrypted preference can disable suggestions. A diagnostic contacts the selected host/resolver after the click. User-authored script actions never receive clipboard interpolation.

### Screen capture

Native SetWindowDisplayAffinity is requested and read back for the main panel, including on show, pin and taskbar transitions. Each WPF context menu and tooltip requests protection on opening; dropdown and submenu templates attach CaptureProtection.Enabled to protect their own HWNDs. Windows 10 uses an opaque WindowChrome-rounded main window to avoid per-pixel layered-WPF compatibility problems; Windows 11 retains transparency. Windows 10 build 19041 (version 2004) and later use WDA_EXCLUDEFROMCAPTURE (0x11); earlier versions use WDA_MONITOR (1), which can leave a blank rectangle. If exclusion fails, the app attempts WDA_MONITOR and reports fallback; if both fail, Security settings report that protection is unavailable. Protection has no resident worker or polling timer.

Native affinity checks passed on this Windows 11 host with both the usual translucent panel and the opaque compatibility configuration, including pinned/taskbar transitions. That is not an actual Windows 10 Snipping Tool test: the reported failure still needs a retest on the affected machine. Neither Teams nor Zoom was directly tested. OS dialogs, independently launched apps, alternative capture methods, privileged software, cameras and a compromised process are outside the boundary. The app does not prevent use when protection fails. Microsoft explicitly does not guarantee strict protection for every capture method: https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-setwindowdisplayaffinity.

## Window mode and timed locking

Tray and Normal window enforce the configured absolute session timeout. Always on top suspends enforcement, not the monotonic clock: leaving it locks immediately if overdue. Cycling modes never renews the session. Windows lock/unlock, sleep/resume, sign-out and explicit Lock take precedence in every mode. Taskbar visibility is a presentation preference, not an authentication exception. Modes reset to Tray when the process starts.

## Files and recovery

### Audit metadata and exports

Entry creation/edit timestamps are encrypted with the vault metadata. A separate local audit journal accepts only fixed event codes and UTC timestamps, with 256-record retention and a 128 KB size limit. The Windows device protector encrypts it; it contains no labels, item identifiers, content, paths, or raw exception text. Corruption/foreign-device decryption failures preserve the existing file and surface as unavailable history on the audit screen. Logging failure never disables authentication protections.

This local history is not an externally anchored, tamper-proof forensic log. A same-user attacker, administrator, rollback, or deletion can defeat local operational history. The journal is not included in recovery backups and cannot be read on a different Windows environment merely by recovering the vault.

HTML export is explicit and **readable, unencrypted metadata**. It includes labels and dates but never accesses payload values or credentials. User labels are HTML-escaped; the report contains no scripts or external resources and applies a restrictive content-security policy. Export to the same filename refreshes the snapshot. No reporting web server, automatic export, or background reporting timer is installed.

Files are encrypted before temporary writes. A corrupt or unsupported vault is never silently reset. An old vault cannot be decrypted by deleting configuration or resetting the app. No recovery backdoor, security questions, network recovery service, or authenticator-code recovery is provided.

Logical deletion removes active references. It does not securely erase SSD history, filesystem snapshots, OS backups, or copied archives. Secret Trash retention is configurable, and expiration affects only entries already in Trash.

## Verification performed / required

The bundled suite tests Argon2id, AES-GCM, ML-KEM and legacy RSA operations, wrong credentials, tampering, device-protector separation, recovery transfer, password/key changes, two-credential backups, encrypted attachment round trips, unknown provider payload preservation, atomic mutation failure, folder validation, and session/Trash policies.

The real DPAPI call failed inside the restricted build session. The visual harness uses a Debug-only device adapter with an ephemeral key. Release must be tested from a normal Windows account for real DPAPI round trips, second-computer rejection/recovery, lock/unlock and sleep behavior, clipboard integration, startup registration, hotkey collisions, multiple monitors, and Windows 10/11 edition compatibility. An independent cryptographic/application security review remains required before presenting this as a production password manager.

External executable modules are not loaded. Adding warnings to a DLL loader would not create a sandbox. A future third-party plugin host must enforce capabilities, CPU/memory budgets, extraction path checks, compatibility/signature policy, and cancellation without exposing master keys or raw store objects.

## References

- [OWASP cryptographic storage](https://cheatsheetseries.owasp.org/cheatsheets/Cryptographic_Storage_Cheat_Sheet.html)
- [OWASP password storage](https://cheatsheetseries.owasp.org/cheatsheets/Password_Storage_Cheat_Sheet.html)
- [OWASP authentication and reauthentication](https://cheatsheetseries.owasp.org/cheatsheets/Authentication_Cheat_Sheet.html)
- [Microsoft CryptProtectData](https://learn.microsoft.com/en-us/windows/win32/api/dpapi/nf-dpapi-cryptprotectdata)
- [Windows clipboard exclusion formats](https://learn.microsoft.com/en-us/windows/win32/dataxchg/clipboard-formats)
- [Wasmtime sandbox/capability model](https://docs.wasmtime.dev/security.html)

Audit initialization is deferred until the first real event (or normal exit); the actual startup timestamp is buffered as one value until then. A process killed before any event/exit may leave no startup record. This avoids loading serialization/crypto solely for an unopened tray process.


## User-defined actions (0.6.0)

Advanced entries can contain application launch arguments or scripts. They are encrypted at rest, including backup/export copies, but are executable instructions once a user explicitly tests or invokes them. They are NOT sandboxed and can access resources available to the Windows account, including modifying or deleting files and making network requests. Elevation is off by default; the explicit administrator option requests normal Windows UAC. Do not confuse the review with a safety analysis of a script. Imports and restores never run actions automatically. Row invocation requires device-local first-run review, followed by direct launches unless Verify each time is enabled. Testing is an explicit launch, not a sandbox or static safety analysis. Cancellation, navigation or locking before a confirmed launch cancels its review. Locking after launch cannot revoke permissions from the external process.

Vault fields/master keys are not automatically inserted into command lines. Secrets manually embedded in a command may be visible in process inspection, application logs or script output while running. PowerShell encoding is transport quoting, not encryption. Actions can invoke existing scripts, subject to Windows policies. No permanent script files, launcher service or background workers are added. The public handler registration surface is for trusted bundled composition and is not an unsigned-plugin sandbox.

The 0.6.1 editor requires an initial action test before saving a newly configured enabled action. Only a successful process-launch request marks a configuration tested; it does not establish script correctness, harmlessness or completion. Test identity hashes the exact action configuration, including kind, target, arguments, starting folder, copy mode, terminal lifetime, elevation and variable-access options, in memory; changes invalidate that identity. No plaintext command history or persistent test token is added. Direct row launches re-read the current undeleted, enabled entry. The optional VerifyEachTime value is encrypted with the action. Legacy entries now require first-run consent on this device; since 0.6.3, imported actions require device-local first-run consent instead of forcing repeat verification.

Application discovery reads registered App Paths and Start-menu shortcuts on demand in a temporary STA worker, capped at 2,000 results. It does not execute shortcuts during discovery. Choosing a shortcut can populate launch arguments; the explicit Test action executes that configuration. Detection is not a malware scan or guarantee that an application is safe.
In 0.6.2, Test action is separate from Save entry; clicking dimmed Save cannot execute anything. Failed process launches do not unlock Save. Run actions expand environment variables and use the Windows shell for executable, file, folder and URI resolution; they are not a sandbox and do not automatically invoke CMD. Control Panel uses the fixed system control.exe with separate canonical-name arguments. Application icons are read on demand and cached only for the open picker. No background discovery service or plaintext action history is added. Field-validation hint counters do not change authentication attempt limits.
## Device-local action consent (0.6.3)

Every saved action needs local approval for its entry ID and SHA-256 digest of its execution configuration, including copy mode, terminal lifetime, elevation and explicit variable access when applicable. The record is protected by the Windows account DPAPI adapter with MachineGuid-derived entropy, plus a purpose/version and machine-name check. Approval is independent of the encrypted VerifyEachTime preference. Successful explicit review grants consent; cancelling or failing the launch does not. New locally authored entries can be approved by the required explicit test before saving. An existing unapproved entry's test first displays a review overlay.

Imports remap item IDs, and backups/exports never include the consent file. Copying the entire portable folder to another computer cannot reuse the device-protected file. Missing, malformed, oversized or unprotectable consent fails closed. Up to 2,048 digests are retained; eviction requires a new review. Changes to executable file contents at the same path are not detected: approval covers the launch configuration, not the integrity or safety of the target binary. This is an accidental-execution safeguard, not a sandbox against malicious code already running as the same Windows user.

Old builds forced VerifyEachTime on imported entries. Existing true values are retained because they cannot be distinguished from deliberate user preferences. Users can turn that option off after upgrading; device-local first-run review remains required independently.
## Run and copy (0.6.5)

CopyOnRun is encrypted with the action and preserved through encrypted transfers. It defaults off for older entries and is included in the local approval fingerprint. Built-in Secret and Login actions expose this option. Secret values, including formatted content and upgraded legacy Text entries, use the sensitive clipboard policy. A saved Run and copy invocation copies after a successful launch request, using the content provider's sensitive clipboard value and existing clearing/history rules. Login copies the username first; the next click copies the password. Tests, failed launches and cancelled reviews do not copy. No secret is interpolated into process arguments or displayed in review text. A launched program is not sandboxed and, like other applications running as that Windows user, may access the clipboard; use only actions you trust. Copy-mode changes invalidate previous local approval.

The eye swaps the masked/revealed editor and clears the hidden control. Lock/navigation still clears both. Managed strings cannot be guaranteed physically erased from memory; this change does not alter that limitation.
## Multiline secret editing and terminal lifetime

MaskedSecretBox keeps the WPF text document limited to bullets and original line breaks. Text input and paste update the private value and repaint the mask; copy, cut, undo, IME composition and drag/drop are disabled in the masked field. Its automation peer reports a password control without Value/Text patterns. The separate reveal editor disables undo and is cleared when hidden. Navigation/locking clears both controls. This reduces incidental UI exposure; it does not secure decrypted process memory from local malware or guarantee physical erasure of .NET strings.

KeepTerminalOpen is encrypted action metadata and is included in consent identity when enabled. With it disabled, existing fingerprints remain valid for backward compatibility. Changing it invalidates a tested configuration. /k and -NoExit affect process lifetime only, without changing the account privileges or sandboxing status. External terminals and their displayed output are not protected by Sable capture exclusion.

Automatic backups remain off for new/legacy preferences and after recovery to a new computer. The setup checklist no longer preselects them. Existing explicitly saved backup preferences are preserved.
## Declarative ZIP modules and PuTTY (0.7.0)

External ZIPs are data, not executable plugins. A flat allowlist, bounded decompression, strict JSON, a versioned schema and a closed set of host operations reject native code, scripts, XAML and arbitrary network operations. ECDSA P-256/SHA-256 signatures authenticate the exact official manifest bytes and the catalog payload against an embedded public key. Downloaded official ZIPs also need the SHA-256 in the signed catalog. Community packages never inherit official status from their names or author strings.

Only host code owns fields, decrypted documents, clipboard operations and process launching. A module never receives VaultItem or IExtensionContext. Secret fields cannot be selected by declarative copy actions. Entries bind their module schema; incompatible replacement/downgrade attempts cannot turn a stored secret into ordinary text. Deleting a module does not delete encrypted entries. Layout, toolbar and executable extension interfaces remain trusted-built-in-only.

PuTTY is a reviewed host capability, not code embedded in the ZIP. The chosen local executable must have a valid cached Windows Authenticode trust result, Simon Tatham publisher identity, PuTTY original filename and a version supporting -pwfile. Its file is held open without write/delete sharing through launch and transfer. Consent binds the module manifest, entry ID, target/options and executable SHA-256. Changed destinations, binaries, packages and newly imported entries require review. Approvals are bounded, device-protected and excluded from exports and backups.

The pipe uses 256 random name bits, one instance, first-instance exclusivity, a current-user-only protected DACL and PIPE_REJECT_REMOTE_CLIENTS. The server holds the launched process handle and checks GetNamedPipeClientProcessId before sending any password bytes. A wrong client aborts the operation; there is no insecure fallback. The password is a single UTF-8 line, never an argument, environment value, clipboard value, log entry or temporary file. Host-owned mutable JSON-transfer and pipe-write buffers are zeroed, including failure/cancellation paths. The selected entry can leave transient copies in .NET strings, kernel buffers and PuTTY memory.

A temporary non-secret PuTTY session isolates each connection from existing logging, local proxy commands, remote commands, agent forwarding and connection-sharing settings. It is removed after the handoff. Crash leftovers contain no password. Session cancellation and a 15-second timeout close the pipe and stop only the pending launched child; already established connections are independent. PuTTY still performs server host-key verification. The expected host fingerprint can be pinned per entry. This design does not protect a compromised Windows account, injected PuTTY process, administrator or kernel attacker, and does not prevent capture of PuTTY's own window.

The catalog is queried only on demand. No polling, module service or third-party module process is added. Registry writes for the isolated PuTTY session and real device protection could not be tested in this restricted execution environment; see VERIFICATION.md.

## Formatted clipboard content
Text HTML is stored inside the encrypted payload. AngleSharp parses it as data only; Sable does not create a browsing context, script engine or HTML renderer. Output is reconstructed from an element/style allowlist. Scripts, event handlers, remote images and active embedding are discarded. The clipboard writer sanitizes imported HTML again. Plain-text and HTML representations travel together; the receiving application's paste behavior is outside Sable's control.

## Local RDP capability (0.8.5)

The saved password remains encrypted in the vault. On explicit launch, host code creates a temporary .rdp file containing a DPAPI CurrentUser-encrypted password and opens the system mstsc.exe. The current-user scratch directory is outside vault backups/exports. No plaintext password file, Credential Manager write, process injection or shell is used. Connection rows launch by default in 0.9.1. An explicit Copy or Run/Launch & copy choice intentionally places the password on the sensitive clipboard; the launch handoff alone does not.

This replaces the earlier in-memory ActiveX helper design and changes its exposure boundary. Same-user software can capture the temporary blob and decrypt it. Deleting the original file neither revokes a captured copy nor guarantees secure erasure. Startup/cancellation/failure/exit cleanup is best effort, with a next-start sweep for crash leftovers. Launch detection is not proof that mstsc read the file or authenticated. Current Windows policy may refuse embedded credentials; no NLA/CredSSP downgrade or alternate credential-store fallback is attempted. Version 0.8.2 uses authentication level 2 so Windows can offer an explicit certificate-warning override; accepting an unverified certificate reduces protection against server impersonation. The app never automatically accepts it, and Windows policy can still block the connection.

Launching a connection opens the selected entry’s fields in memory. Sable clears its mutable handoff buffers. Windows, the managed runtime and the client can retain copies. First-use approval includes the new delivery method and copy mode. Modules never receive the password. The external mstsc session and its saving/capture behavior are controlled by Windows, not Sable; existing sessions survive vault locking. See [full lifecycle and limitations](docs/RDP-DESIGN.md).

Host 0.8.5 enables normal RDP clipboard sharing and removes its previous resource/performance overrides. Windows/client defaults and server policy apply. First-use review is refreshed to describe that resource behavior. This is separate from Sable's local sensitive-copy clearing policy.


## Type clipboard (0.9.3)

Type is an explicit trusted-host operation, not module-supplied code or a vault-reading API. Its bounded plain-text clipboard snapshot is retained only during the operation, without logging/history/persistence. First use explains that typed passwords reach the chosen application. Internal Enter and Tab can submit commands or change fields after user confirmation; trailing Enter/Tab are stripped. Single Unicode scalars/keyboard sequences are queued at a time; Esc stops remaining input but cannot retract an event already delivered to Windows or undo text.

Mouse/keyboard/foreground hooks exist only while selecting or typing. Windows/session lock, exit and a changed foreground window cancel pending typing. HWND/PID and foreground checks precede each unit, but Windows input is not an atomic secure delivery channel and cannot promise prevention of every focus race. Unicode/layout handling depends on the receiving app; normal SendInput integrity restrictions apply. The app does not auto-elevate, bypass UAC, suppress auditing or type onto a secure desktop.

`type-host.json` contains only non-secret global timing/mode/confirmation/enablement preferences and package fingerprints so the approved tray tool can operate while the vault is locked. It contains no entry names, clipboard text or credentials and is excluded from vault backup/export. Entry overrides, names, colors and descriptions remain encrypted. Public settings are not protected against same-user modification; this is not a boundary against malware, administrators or input hooks in other programs. Managed clipboard strings cannot be guaranteed physically erased from process memory.


Automatic typing (0.9.4) supplies both VK and scan-code data for mappable characters, including explicit left modifiers and extended right Alt for AltGr. It falls back to Unicode only for unmappable characters. The receiver decides whether to forward injected input; Sable cannot promise that every remote-control client forwards it. Existing default-Unicode preferences migrate to Automatic, with an explicit Unicode override still available. No integrity-level or UAC bypass is added. Chrome/native event checks and a real Teams remote session are different verification claims; see VERIFICATION.md.
