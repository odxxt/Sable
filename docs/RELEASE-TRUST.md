# Release signing and verification

Sable 9.9.3 uses a dedicated ECDSA P-256 publisher key. Only the signer needs its private key. The Windows installer uses the Microsoft Software Key Storage Provider with a public key embedded in the script. Clients do not need a TPM or a certificate installation. The SHA-256 fingerprint of the 72-byte CNG public blob is `DEAB016892492C9B0752A47555C2273A2E9BFA7910146E54D110C9C54463F852`. Confirm this or the exact installer hash through a separately authenticated channel before relying on it.

## What users can verify

A previously trusted installer checks a publisher signature before downloading the Windows ZIP. It checks the digest and extracts using the same read-only handle. The About page discovers candidates from GitHub metadata. The local installer makes the final trust decision before the app exits. An installed copy skips equal or older builds.

A second signature authenticates the checksum list for the portable package, publisher source ZIP and standalone installer. GitHub's automatically generated source archives are outside the signed set. Signatures cannot authenticate notifications, prevent withheld updates or protect a compromised local machine. Earlier updaters including 9.9.1 cannot establish trust in the first signed build. Follow [first-install verification](INSTALL.md#first-install). Windows Authenticode signing is separate and remains pending.

## Release procedure

1. Maintain the current non-exportable signer separately from the module key. Limit access to its Windows profile and host. Any process authorized to use a signing key can request signatures. Never supply private keys to GitHub, CI or reviewers. Do not silently provision a new key if the existing one is unavailable.
2. Confirm the enrolled public key using `& .\tools\Sign-Release.ps1 -SigningKey $signingKey -ShowPublicKey` and an independent enrollment record. The examples assume an authorized operator has opened the signing handle as an `ECDsaCng` object.
3. Increase the file and application versions, set the minimum acceptable release, update the installation guide, and run the Windows workflow. Build the reviewed merge commit in a clean checkout with a verified SDK, locked packages and `./build.ps1 -Portable`. Check both runtime versions, package advisories, UI and upgrade fixtures.
4. Run `./tools/Pack-Release.ps1`. Check the exact ZIP contents, source commit, version, installer bytes and checksums before signing. Use an isolated signing station where possible. The 9.9.3 example assumes the working directory is the trusted source checkout.
5. Sign both files, then verify with the pinned helper. Use Windows PowerShell 5.1 and PowerShell 7.

```powershell
$zip = '.\artifacts\release\Sable-v9.9.3-win-x64.zip'
$version = [version]'9.9.3.0'
& .\tools\Sign-Release.ps1 -SigningKey $signingKey -Package $zip -Version $version -Bundle
& .\install.ps1 -SableAction verify -Package $zip -PackageVersion $version -VerifyBundle
```

6. The offline verifier reads both adjacent signatures, checks the archive layout and executable version, and compares the bundled helper to the trusted script. It does not install or launch the app. Use the exact script bytes including CRLF line endings.
7. Stage all six assets in a GitHub draft. Use the stable tag `v9.9.3` and leave the Windows ZIP label empty for revision zero so GitHub shows the filename. The 9.9.2 installer accepts both an empty label and `Sable build 0`. Download each draft asset and check it against the originals, then repeat offline verification. Publish with immutable releases enabled. Verify the public downloads again. Corrections require a new version.

## Signature format

ECDSA P-256 with SHA-256 signs the ASCII lines below, each followed by one LF byte, including the last. The sample digest is illustrative. Size is the exact ZIP length in bytes. Version fields are canonical decimal Windows version components and the hash is lowercase hexadecimal. The signature file contains 64 raw IEEE P1363 bytes.

```text
Sable/release/v1
stable
Sable-v9.9.3-win-x64.zip
9.9.3.0
123456
0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef
```

The checksum signature uses the same encoding and key with a separate prefix. Sign the ASCII string `Sable/checksums/v1`, LF, the four-part version, LF, then the exact checksum list. Each line contains a lowercase SHA-256, two spaces, the filename and LF. Order is Windows ZIP, publisher source ZIP, then install.ps1.

## Key loss or compromise

This version has one pinned key. For a planned change, use a reviewed transition build authenticated by the current signer and verify the replacement pin through a separate channel. If the current key is unavailable or compromised, pause publishing, alert users independently, and distribute a newly authenticated installer through that channel. A GitHub metadata change cannot supply a new trusted key. Rehearse this procedure before production use. For multiple signers, expiry and rollback protection across reinstalls, evaluate [The Update Framework](https://theupdateframework.io/docs/metadata/).
