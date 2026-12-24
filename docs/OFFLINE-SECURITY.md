# What protects a copied Sable vault?

Development build reviewed 26–29 November 2026. The GitHub 9.8.0 release predates the entry-record and backup changes below.

## Choosing credentials

For a password you type yourself, use **eight independently random words** from the 7,776-word EFF long list. Generate them privately with dice or a trusted local password generator. Keep the words in the order drawn. This gives about **103 bits** of randomness, even when someone knows the list, length, separator and method. Picking eight words that tell a story gives a different and usually much smaller search space. Keep the vault passphrase unique. [EFF passphrase generation](https://www.eff.org/dice)

For a backup or export password you can store offline, generate **32 random bytes**, encoded as 43 unpadded Base64url characters. Use an independent password for each purpose and keep a recoverable copy outside Sable. The recovery key has its own 256 bits of generated randomness. Keep it separately from the files it recovers. In particular, saving a readable recovery-key file next to the vault hands both to anyone who copies the folder.

| What someone has | What they can do |
| --- | --- |
| Vault and attachment files from another PC | The password gate requires Windows CurrentUser DPAPI as well as the vault password. File-only theft does not provide that Windows context. The independent recovery key can open the vault on another PC. |
| Vault files plus access to the registered Windows account and its DPAPI keys | The attacker can test password guesses offline. A cloned system or compromised account needs a different risk assessment from a copied app folder. |
| Password-only export | Anyone holding the file can test export-password guesses. The PIN limit and the vault’s Windows binding do not apply. This is the file where a weak password most directly exposes *all* exported entries. |
| Encrypted backup | The outer archive can be used to test guesses of the backup password. Opening the inner vault still requires its recovery key. Independently chosen, separately stored credentials preserve both layers. |
| Unlocked desktop | Someone can use the entries the session is authorized to use. Full export in the development build requires the vault password again. Malware controlling the process could request entries individually or capture the next full password. |

Argon2id makes each password guess cost memory and computation. The current password profile uses 128 MiB, three passes and one lane. The format selects a bounded profile so a file cannot choose an excessive or arbitrarily low memory cost. A fresh 128-bit salt prevents reuse of the same precomputed table across vaults. It is public. GPUs can still guess common passwords one file at a time. No defensible crack-time estimate follows from character count or a timing measured on the owner’s CPU. [Argon2 specification and parameter choices](https://www.rfc-editor.org/rfc/rfc9106.html#section-4) · [Windows DPAPI](https://learn.microsoft.com/en-us/windows/win32/api/dpapi/nf-dpapi-cryptprotectdata)

## What is in memory?

| Operation | What becomes readable |
| --- | --- |
| Password or PIN unlock, listing, filtering or arranging entries | The index includes labels, descriptions, entry types, folder names, order and presentation flags. Private entry fields stay encrypted. Put sensitive notes in the value field. |
| Copy, edit or launch one entry | Sable temporarily opens that **entry’s** private record, including its username, password, script values and action configuration. Reading its username can bring its password into memory for that operation. Other records stay sealed. |
| Backup | After initial setup the backup writer handles the encrypted index and attachment blobs and uses a public encapsulation key. Individual entry values stay sealed. |
| Full restore | Sable authenticates each private entry and attachment before it creates destination files. It processes records individually. |
| Full export or import | These operations materialize all transferred values. A new export requires the current vault password and a separate export password. Temporary encryption and serialization buffers are cleared where Sable owns them. |
| Lock | Old entry references lose the ability to open records. Session keys are discarded. Selected values already passed to an editor, clipboard, external app or managed string can outlive the session. In-flight work can take time to return. |

Each private record uses a distinct AES-256-GCM key derived by HKDF-SHA256 from the vault data key. The derivation and authenticated data include the vault and entry IDs. Saving edited values generates a new nonce. Renaming or moving a saved entry reuses its ciphertext. The index and its descriptive metadata are also encrypted on disk. Windows same-process memory protection covers the vault key and the PIN ticket’s random secret between uses. The process can still unwrap them while authorized. This reduces plaintext exposure in an idle session. Independent hardware or user presence would be required for a stronger authorization boundary. [HKDF](https://www.rfc-editor.org/rfc/rfc5869) · [Microsoft CryptProtectMemory and its limits](https://learn.microsoft.com/en-us/windows/win32/api/dpapi/nf-dpapi-cryptprotectmemory)

## What other local password managers do

| Manager | Published design | Lesson for Sable |
| --- | --- | --- |
| KeePass | Protects selected sensitive fields and the master key in process memory on Windows. Documents when editing, copying and the managed runtime can expose plaintext. [KeePass security](https://keepass.info/help/base/security.html#secmem) | Keep idle secrets sealed and identify exactly when a field becomes readable. |
| KeePassXC | Supports a separate random key file or a challenge-response hardware key. Lets users tune derivation time for their devices. [KeePassXC database settings](https://keepassxc.org/docs/KeePassXC_UserGuide#_database_settings) | A separately held factor can materially improve protection against a copied database. Benchmark changes on the slowest supported device. |
| Password Safe | Documents in-memory encryption and wiping, release signatures, and an optional YubiKey with a master passphrase. [Security design](https://pwsafe.org/readmore.shtml) · [YubiKey setup](https://pwsafe.org/help/pwsafeEN/html/about_pws_yubi.html) | Protecting an authentic executable matters too. A malicious replacement can capture credentials before the genuine vault code sees them. |

## Quantum resistance and migration

Sable uses symmetric AES-256-GCM for data. NIST continues to support AES-256 for long-term use. A sufficiently capable quantum computer would threaten the RSA public-key wrapper in older backups. The inner AES-encrypted vault and its random recovery key are a separate layer. New backup configurations use ML-KEM-1024, the highest parameter set in FIPS 203. Each archive encapsulates a fresh AES key. The backup password encrypts the private seed. Sharing the public key is sufficient for encryption. Signature verification of current official modules still uses classical ECDSA P-256. These are distinct uses of cryptography with different migration needs. [NIST quantum security FAQ](https://csrc.nist.gov/projects/post-quantum-cryptography/faqs) · [FIPS 203](https://csrc.nist.gov/pubs/fips/203/final) · [NIST KEM guidance](https://csrc.nist.gov/pubs/sp/800/227/final)

1. Keep an encrypted backup and the credentials needed to restore it before trying the development build. Test a restore into an empty directory. A saved vault in the new record format requires a compatible build.
2. Opening a legacy vault reads its old single plaintext document once per unlock until a save migrates it. The next successful write persists the individually sealed records. A near-limit vault can grow because each record adds an authenticated envelope. The 256 MiB file limit still applies.
3. Change the vault password to enroll its 128 MiB Argon2id profile if it still uses 64 MiB. Set a new backup password in **Backups & restore** to enroll ML-KEM. With the old configuration, automatic backups continue in their original RSA format. Backups remain optional.
4. Keep the recovery key and password that correspond to each retained archive. Updating the app or rotating a password cannot change a stolen copy. Changing the vault password reuses the underlying data key. **Generate replacement recovery key** creates a new data key and re-encrypts the vault and attachments. If an old copy might have been stolen, do both and rotate the saved credentials at their issuers.

## Remaining risks and priorities

- **Compromised endpoints.** PuTTY receives the chosen SSH password through its verified one-use pipe. Native Remote Desktop needs a Windows-user-protected credential blob in a temporary RDP file. Another process running as the same Windows user can potentially decrypt that blob. Explicit copy, auto-type or an authorized script exposes its inputs to the destination. Clipboard history exclusions and deadlines cannot recall data another program already read. [RDP lifecycle](RDP-DESIGN.md) · [Script field handling](ENTRY-MODEL.md#storage-and-transport)
- **Open source and distribution.** Assume an attacker knows every format, salt and cost parameter. Reading the repository reveals the design but supplies no vault key. A malicious binary creates a different problem. Independently verifiable application signing, maintained dependencies and review of update and module trust paths address it more directly than source obfuscation. [OWASP cryptographic storage guidance](https://cheatsheetseries.owasp.org/cheatsheets/Cryptographic_Storage_Cheat_Sheet.html)
- **Next security investment.** Commission an independent review of the file formats, recovery gates and Windows credential handoffs before treating the preview as production assurance. For high-value entries, an optional hardware-backed user-presence check is a stronger next design than raising Argon2 memory indefinitely. It must protect key release itself. The existing recovery-key path would still allow recovery unless deliberately redesigned.
- **Verification scope.** Regression tests use disposable synthetic vaults and published test vectors. They exercise the actual cryptographic operations and application paths. They do not establish resistance to arbitrary process compromise or measure GPU or quantum cracking speed. See the [verification record](../VERIFICATION.md).
