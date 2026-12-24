# Release signing and verification

**Review branch only.** The checked-in release public key is intentionally empty. This blocks new installs and updates through this helper, and blocks release packaging. A normal developer build and offline tests still work. The signed catalog uses its own key. No production release has been signed by this change.

## What users can verify

A previously trusted installer checks a separate publisher signature before downloading the Windows ZIP. It checks the digest and extracts using the same read-only handle. The About page discovers candidates from GitHub metadata. The local installer makes the final trust decision before the app exits. An installed copy skips equal or older builds.

The signature authenticates the stable Windows package, including its embedded installer. It does not cover the source ZIP, authenticate GitHub notifications, prevent withheld updates or protect a compromised local machine. The first install still needs an independently authenticated installer. An older updater such as 9.9.1 cannot establish that trust. Executing a freshly downloaded script gives that script control before any signature check.

## Before a public release

1. On an isolated signing host, provision a dedicated ECDSA P-256 release key under an approved Windows CNG provider. Document custody, access approval and recovery. Use a supported hardware provider when available. Keep private key material outside this repository, build machines, AI tools and GitHub. The signing examples assume an authorized operator has opened the key as an `ECDsaCng` object named `$signingKey`.
2. Run `& .\tools\Sign-Release.ps1 -SigningKey $signingKey -ShowPublicKey` on that host. Independently check the public key and commit only the public Base64 value in `$releasePublicKey` in `install.ps1`. The value is a 72-byte CNG ECC public blob. Review the change against the enrolled offline public key.
3. Increase the application version and file version. Build a clean, reviewed commit using `./build.ps1 -Portable`. Verify the runtime versions and package audit. Run the Windows UI and installer tests with synthetic data. Arrange Authenticode signing of the executable and installer before distribution. The trusted release script and packaged script must have identical bytes. The packager currently enforces equality with the checkout, so integrate the signed script into this check before packaging.
4. Run `./tools/Pack-Release.ps1` and transfer the exact, reviewed Windows ZIP to the signing host. Independently verify the build provenance, version, contents and digest before authorizing a signature. Keep the source archive and checksums separate from the Windows signature.
5. On the signing host, sign once. On a separate verification host, use the matching release installer from a trusted channel. Replace the illustrative version and paths below with the actual values.

```powershell
$zip = '.\Sable-v9.9.2-win-x64.zip'
$version = [version]'9.9.2.0'
& .\tools\Sign-Release.ps1 -SigningKey $signingKey -Package $zip -Version $version
# On the independent verifier, set $zip and $version again, then run
& .\install.ps1 -SableAction verify -Package $zip -PackageVersion $version
```

6. The offline verifier reads the adjacent `.zip.sig` file, checks the signature and archive layout, matches the executable version and compares the bundled helper to the trusted script. It does not install or launch the app. For a downloaded script, ensure the bytes match the release exactly, including line endings.
7. Prepare all assets in a draft. Use the stable tag `v9.9.2`, ZIP label `Sable build 0` and signature name `Sable-v9.9.2-win-x64.zip.sig` for the example. Recheck the uploaded bytes and label. Verify the first-install channel, test installation on a clean machine and obtain release approval before publishing.

## Signature format

ECDSA P-256 with SHA-256 signs the ASCII lines below, each followed by one LF byte, including the last. The sample digest is illustrative. Size is the exact ZIP length in bytes. Version fields are canonical decimal Windows version components and the hash is lowercase hexadecimal. The signature file contains 64 raw IEEE P1363 bytes.

```text
Sable/release/v1
stable
Sable-v9.9.2-win-x64.zip
9.9.2.0
123456
0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef
```

## Key loss or compromise

This version has one pinned key. For a planned change, use a reviewed transition build authenticated by the current signer and verify the replacement pin through a separate channel. If the current key is unavailable or compromised, pause publishing, alert users independently, and distribute a newly authenticated installer through that channel. A GitHub metadata change cannot supply a new trusted key. Rehearse this procedure before production use. For multiple signers, expiry and rollback protection across reinstalls, evaluate [The Update Framework](https://theupdateframework.io/docs/metadata/).
