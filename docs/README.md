# Sable documentation

These guides describe the **9.9.0 preview**. Download the portable app from the [release page](https://github.com/odxxt/Sable/releases/latest).

## Using Sable

| Guide | What you will find |
| --- | --- |
| [Install and update](INSTALL.md) | PowerShell one-liner, portable upgrades, version checks and optional tray alerts |
| [User guide](USER-GUIDE.md) | First run, shortcuts, three window modes, folders, settings and recovery |
| [Choose a starter](ENTRY-MODEL.md) | Secret/login, Shortcut and installed Connections; behavior diagram and script variables |
| [Type clipboard](TYPE-CLIPBOARD.md) | Crosshair typing, per-entry timing, locked tray use and limitations |
| [Modules](../modules/README.md) | Install a ZIP, add SSH/RDP, make a sample module and understand permissions |
| [Security](../SECURITY.md) | Algorithms, credential handling, capture protection and limitations |
| [Offline security review](OFFLINE-SECURITY.md) | Development build, GPU guessing, offline manager comparison, backup migration and what unlock exposes |
| [Remote Desktop](RDP-DESIGN.md) | Native mstsc behavior and the temporary DPAPI file lifecycle |

## Building and maintaining

| Guide | What you will find |
| --- | --- |
| [Architecture](../ARCHITECTURE.md) | Current storage, UI, session, action and module boundaries |
| [Extensions](../EXTENSIONS.md) | Trusted internal interfaces versus the public declarative ZIP API |
| [Publishing](PUBLISHING.md) | Push source, prepare a portable release and update the signed catalog |
| [Verification](../VERIFICATION.md) | Latest test coverage, earlier records and unverified environments |
| [Changelog](../CHANGELOG.md) | Version-by-version changes |
| [0.9.6 interface notes](UI-REFINEMENTS-0.9.6.md) | Grid, window modes, folder icons and diagnostic-card decisions |
| [0.9.1 interface notes](UI-REFINEMENTS-0.9.1.md) | Earlier editor and setup design decisions |
| [Third-party notices](../THIRD-PARTY.md) | Bundled libraries and license notices |

## Historical notes and research

These are records of earlier work, not instructions for the current interface:

- [0.9.0 reference](SABLE-0.9.md) and [0.9.0 interface pass](UI-POLISH-0.9.md).
- [Initial 0.9.1 rehearsal](REHEARSAL-0.9.1.md), before the later starter and window-mode refinements.
- [Web sign-in options](WEB-SIGNIN-OPTIONS.md): research only; browser autofill is not implemented.
