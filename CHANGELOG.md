# Changelog

## 9.9.3

- Include optional Sable Downloads in the signed Windows app. Find it under Plugins & modules, including when the remote catalog is offline.
- Keep the earlier Downloads preview’s saved entries and queue. Direct downloads can be enabled without fetching video tools.
- Reject replacement Downloads ZIPs. Check video tool hashes and hold read handles during processing. Keep completed files outside the vault.
- Preserve the 9.9.2 installer and release verification key. The Windows ZIP displays its filename on GitHub.

## 9.9.2

- Allow one-step app password and recovery-key replacement. Keep older keys for older backups. Save recovery keys to new text files only.
- Require 15 characters for new passwords and 6–12 digits for new PINs. Keep existing unlock credentials usable.
- Require a dedicated publisher signature for Windows updates. Sign the checksum list covering the Windows package, release source ZIP and standalone installer. Clients can verify without a TPM. See [first-install verification](docs/INSTALL.md#first-install).
- Replacing the recovery key now re-encrypts the vault and attachments with a new data key. Previously an old vault copy and its recovery key could still open later versions. The file format is unchanged.
- Stop administrator PowerShell actions and the network module from loading Windows command names out of the user's module folder.
- Refuse predictable new passwords and PINs. Existing ones keep working. Security settings shows when a vault still uses the older password profile.
- Refuse to save the readable recovery key inside the app, vault or backup folder.
- Leave heap contents out of Windows crash reports, block legacy extension points, and load native libraries from System32 only.
- Require .NET SDK 10.0.405, so portable copies bundle runtime 10.0.16 and its December 2026 security fixes. Lock every NuGet package to a reviewed version and hash.

## 9.9.1

- Show download progress, transfer speed and installation stages in PowerShell and About Sable. Find **Check for updates** immediately above **Open app folder**.
- Check GitHub for updates at most once per day after a successful full-password unlock. About Sable has an off switch. Installing an update still requires your confirmation.
- Install in a versioned folder such as **Sable v9.9.1**. Upgrades move the existing dedicated app folder, preserve its vault and data, and migrate matching shortcuts and the current user's Sable startup entry. The installer can roll back an interrupted migration.
- Finish the folder rename from About Sable if v9.9.0's bundled updater installed the new build in the old folder.

## 9.9.0

- **Build 1 refresh.** Check for updates in About Sable, then install and restart from the same button. The one-liner now detects additional portable locations and distinguishes builds with the same public version. Run it once from the original application folder after exiting Sable to get this refresh.

- Install the standalone Windows x64 build from GitHub with [one PowerShell command](docs/INSTALL.md). A new installation opens Documents\Sable and starts the app.
- Run `.\Sable.cmd version`, `check` or `update` from the portable folder. The updater verifies the GitHub ZIP size, SHA-256 digest and executable version before replacing application files.
- Turn optional daily tray notifications on with `.\Sable.cmd notify-on` and restart Sable. The default is off. Updates require a user command.
- Existing vault, attachment, module and settings formats carry over from 9.8.1.

## 9.8.1

- Keep private entry fields in independently authenticated records. Password and PIN unlock open the browsing index. A full export now checks the current vault password before reading entries.
- Use ML-KEM-1024 for new backup configurations. Existing RSA configurations keep producing compatible archives until you set a new backup password. Restore checks every private record before writing destination files.

- Use a bounded 128 MiB Argon2id profile for new password gates, backup-password configurations, and encrypted exports. Existing vaults, backups and exports remain readable. A legacy vault upgrades on a password change or recovery.
- Document protections for copied files, recovery-key handling, and tools for auditing the public source and dependencies.
- Ignore recovery-key files and audit reports saved under their default names.
- Require .NET SDK 10.0.404 or a later stable .NET 10 SDK for builds, so portable copies receive at least runtime 10.0.15.

## 9.8.0 preview

- Download official modules from **Settings → Plugins & modules → GitHub catalog**. Release builds omit module ZIPs. Existing installations and local ZIP imports continue to work.
- Add **Network change** under Extras through the Network Profile module. Add IPv4, DNS, or both to each entry. Dotted inputs support paste and validation, and optional gateway and secondary DNS fields can be cleared individually. Review shows the selected adapter and settings. Windows requires administrator approval.
- Match the network editor’s sections to **Color & description**, align the name and adapter fields, and default new manual IPv4 changes to `255.255.255.0`.
- Give clipboard suggestions a steady surface with quiet Run and Dismiss controls. Dismissal options stay in the same box.

## 0.9.7 preview — Approved entry icons and clear window modes

- Same-version spacing refresh: use 18px entry identities, 16px Run icons, a 12px icon-to-text gap and an 8px outer action inset. Keep the action target at 28 × 32px.
- Match rows and grid cards at 56px high with a 60px vertical pitch. Update virtualized grid scrolling and apply a finite 140ms view-switch fade, honoring Windows animation preferences and stopping on completion/unload. Folder view preferences remain independent.
- Let template dimensions override the icon's 20px default so smaller entry and Run icons render at their intended size.
- Extend the Shortcut arrowhead beyond the rounded box and separate the frame from the head, preserving the shared native stroke and optical footprint.
- Replace Tray mode's download-like arrow with a static window-and-minus symbol. Keep the upright pin and normal-window symbols unchanged.
- Ship the approved key, login, Shortcut, SSH, Remote Desktop, Type, Run and Run and copy artwork with native hover motion. Starter and welcome identities match; folders, search, settings, close and window-mode icons remain static.
- Preserve optical sizing and the 1.25px stroke. Retarget interrupted hover from its current pose, respect Windows reduced motion, and remove clocks/handlers when hidden or unloaded. No browser runtime, polling loop or idle icon animation is added.

## 0.9.6 preview — Clear window modes and quieter grid actions

- Replace rotated pin states with distinct static Tray, Always on top and Normal window symbols in the same fixed toolbar slot.
- Add 15 static folder icons (20 total), including Servers, Network, Cloud, Code, Database, Terminal, Documents, Downloads, Media, Mail, Finance, Tools, Devices, Web and Archive.
- Show entry identity at the left of grid tiles. Remove a duplicate Run button where the main click already launches; keep a secondary action for entries whose main click copies. Show copy/launch feedback in the fixed left icon area.
- Replace the Shortcut lightning bolt with a curved arrow leaving a rounded box in the starter, rows and grid. Normalize the visible entry shapes and use a shared 1.25px native stroke. The broader animated entry set remains a separate review, and folders/toolbars receive no icon animation.
- Align diagnostic Run/X targets inside an 8px card inset. Keep the first dismissal choice on one aligned row within the unchanged card. Save that explanation as seen on the first X click; later clicks dismiss immediately. The global switch remains in Settings.
- Limit clipboard suggestions and analysis to All items. Copying while inside a folder stays quiet; returning to All items examines only the current clipboard.
- Hand clicked diagnostic terminals foreground permission and make a bounded native activation request for classic Console Host or Windows Terminal. Stop requesting focus if the user switches applications; do not make the terminal topmost or add a background watcher.

## 0.9.5 preview — Quiet suggestions and native window behavior

- Offer DNS lookup only for dotted domains/URLs, such as `alodat.me`; ordinary single words such as `book` no longer create a DNS suggestion.
- Add a small dismissal control to each diagnostic card. Its fixed-size inline confirmation offers Only this copy or Don't show again; the latter saves the existing global off preference. New clipboard copies can produce suggestions again after a one-copy dismissal. Minimized windows do not analyze the clipboard.
- Give kept-open taskbar windows native minimize/restore capability while keeping panel dimensions fixed. Tray/hotkey opening also restores minimized panels.
- Dock to the bottom right of the current monitor when double-clicking Sable. Preserve saved positions on secondary monitors and clamp disconnected/offscreen positions to an available work area.
- Keep the proposed Kubai-based monochrome icon study separate from the application pending user review; this build retains the existing icons.

## 0.9.4 preview — Built-in network checks and remote-control typing

- Replace entry-dependent clipboard matching with built-in Ping/Test-NetConnection suggestions. Extract IPs from prose and inline or unambiguous labelled ports; reject leading-zero/zero/out-of-range ports. Retain whole-host DNS/IPv6 support.
- Bound detection to 512 characters and skip larger clipboard items entirely. Use a linear scanner rather than a regex engine, cap three targets, keep no clipboard history and retain the existing disable/sensitive-copy protections.
- Add Automatic typing using virtual-key plus scan-code events, proper modifier/AltGr information and Unicode only where needed. Migrate old Unicode defaults without changing timing; retain explicit current Unicode preferences. Keep Escape, focus-change and session-lock cancellation.
- Move Type prompts to the bottom right of the monitor containing the pointer. Verify exact typed text in isolated Chrome and native key-event delivery; live Teams forwarding requires a user-session retest.

## 0.9.3 preview — Type clipboard and Extras

- Add an optional signed Type clipboard module and on-demand tray action, including locked tray use. Preserve internal Enter/Tab, strip trailing navigation keys, never append Enter, and explain sensitive clipboard typing on first use.
- Add crosshair targeting, Escape cancellation during selection/delay/typing, foreground-window change cancellation and session-lock cancellation. Read only bounded clipboard text; do not store text, history or vault values in module/global settings.
- Add Unicode and destination-layout keyboard modes, 500 ms / 25 ms defaults, multiline confirmation and encrypted per-entry overrides of global non-secret preferences.
- Group installed tools under Extras, support optional manifest categories, and fit all four root categories without scrolling. Preserve existing module schema fingerprints and secret boundaries.
- Use a thin vector lightning bolt for Shortcut identity, keeping Run visually distinct. Keep existing 0.9.2 fixes.

## 0.9.2 preview — Restore PuTTY and clarify action feedback

- Share the generated credential-pipe name with PuTTY argument validation; accept the current Sable prefix and retained legacy prefix, and reject malformed names. Preserve process verification and password transport protections.
- Give shortcuts a distinct identity icon while keeping the right-side Run triangle. Briefly show a muted green check after successful launch acceptance; this does not claim a script completed or a remote login succeeded.
- Expose the required `$value1` input when an ordinary shortcut uses Copy/Run and copy. Highlight that input for an empty value instead of the name. Connection copy choices explicitly refer to the password.

## 0.9.1 preview — Clear entry templates and native interaction polish

- Add three window modes to the pin cycle: Tray, Always on top and Normal window. Both kept-open modes retain the panel; Normal window respects ordinary stacking and timed locking. Use one fixed-size pin with distinct orientations.
- Document current setup, entry creation, module installation, scripts, recovery and all three window modes; keep older UI and test records explicitly historical.
- Mute Change, replace connection chooser glyphs with monitor/terminal vectors, center back icons, remove the starter focus marker and apply consistent inner padding to starters and expanded options.

- Refine welcome branding and add a visibility-scoped native animation loop. Overlay recovery copy feedback inside the key box and release textbox mouse capture so navigation stays interactive.
- Show the settings checklist after three entries, dim completed steps, and align folder browse controls beside their paths.
- Simplify the module manager into Installed/Add connection rows with optional standard-template controls. Group connection settings visually and show action/script controls only when relevant.
- Name the action starter Shortcut and derive About's version from the executable.
- Add recursive folder deletion through the folder editor with two deliberate presses, scope counts, an irreversible-action notice and rapid-double-click protection.

- Replace the long template menu with flat, described starter rows: Secret or login, Shortcut and installed Connections. Add/remove username above the value with brief fade feedback. Keep an optional hybrid shortcut independent of secret copying, preserve drafts while changing starters, and share compact color/description controls across entry types. SSH/RDP options live below credentials in More options.
- Add encrypted custom PowerShell fields, opt-in variable access, a restricted first-instance local pipe verified against the launched process, and optional Windows UAC elevation. Remove diagnostics from the new-action list while preserving saved ones.
- Add recovery-key file saving and click-to-copy, with hidden-by-default presentation and quiet repeated validation.
- Add a native onboarding scene that loops only while visible and shared quick press feedback. Confirm Delete inside its original context menu.
- Size folder chips to names with a maximum width and full-name tooltips. Immediate folder drags reorder/nest with a pointer-following preview; wheel/edge scrolling reaches overflow. Save row/grid views independently per folder.

# 0.9.0 — Sable, shortcuts and clipboard suggestions

- Rename the visible application and executable to Sable. Use the renamed repository for catalog downloads while retaining verification of existing signed catalog/module bytes and legacy storage identifiers.
- Add standalone Shortcuts with no dummy secret field. Keep Secret and Login copying intact; clicking an SSH or RDP entry now launches its connection through the existing approval and credential-handling path.
- Add File/folder, Ping, Test port and DNS lookup actions. Matching diagnostic shortcuts can opt into local clipboard suggestions. Validate hosts and ports, discard URL paths/queries, exclude protected and self-owned clipboard data, and never run automatically or interpolate clipboard text into arbitrary commands.
- Add a persistent row/grid switch and a virtualized two-column layout with tile-edge drag feedback.
- Keep folders in one four-slot row, with sideways drag/wheel browsing, brief-hold or vertical-drag reordering/nesting, edge scrolling during drops and preserved browsing position. Reduce grid tiles to 68-pixel slots and refine view controls, focus states and clipboard target hierarchy.
- Replace tall icon-footer cards with low-profile text-first tiles. Remove pencil buttons from rows and tiles; Edit lives in the shared right-click menu. Keep Run on the right, show copy confirmation in that fixed slot, and add small transform-only press feedback that respects reduced motion.
- Track actual context-menu ownership so a delayed menu event cannot disable Enter on the next page.

# 0.8.8 — A real first-entry guide

- Remove the fictional welcome-card interaction and separate first-secret setup form. Finish vault creation after password, recovery and optional PIN; then invite the user to create a real Secret using the actual + menu, New entry command and editor. Highlight each target with a tooltip. Save completes the guide, Skip dismisses it, and the pending state survives a lock or restart inside encrypted preferences.
- Unify entry context menus around Edit, Duplicate, Move to folder and Delete, with applicable Run/Launch actions above them. Remove redundant RDP copy/details and Advanced options shortcuts.
- Use an opaque rounded main window on Windows 10 to avoid layered-WPF capture-affinity conflicts. Reapply and verify display affinity on show, pin and taskbar transitions; try blank-content protection if full exclusion fails. Security settings distinguish failures and fallback. Windows 10 before version 2004 cannot omit the whole window, and no API guarantees protection against every capture method.

# 0.8.7 — A warmer start and simpler entries

- Guide first-time users through password, recovery key, optional PIN and first-secret creation. Add a small interactive welcome preview, clear progress, fixed Back/Next controls, contextual tooltips, reduced-motion-aware transitions and a completion screen. A first secret can be skipped; Back preserves the draft and the vault is created only at Finish.
- Expose only Secret and Login as built-in entry choices. Upgrade legacy Text entries during unlock or the next write without changing their values, HTML, IDs, timestamps, folders, attachments or actions. Give previously unlabelled entries a neutral label. Secret clipboard, masking, search and Trash policy apply; unknown module payloads are unchanged.
- Preserve sanitized HTML formatting in Secrets, including masked whole-value paste and plain-text fallback. Editing a value invalidates mismatched formatting. Keep the legacy text identifier as an internal compatibility reader only.
- Restore keyboard focus on lock-screen creation, activation and tray/shortcut opening. On an already-visible locked panel, the shortcut focuses the PIN/password instead of hiding the window.

# 0.8.6 — Folder drag initiation

- Fix folder dragging never starting when WPF consumes mouse movement on a pressed folder button. Receive handled movement events, retain the system drag threshold, release capture before dragging and cancel pending gestures on lost capture.
- Restore sibling reordering and dropping a folder into another folder, preserving descendants, insertion feedback and fixed-size success animation.
- Extend the preview checks to exercise routed, already-handled mouse events and drag initiation, rather than testing only placement helpers. Keep browser sign-in as a researched proposal, not an implemented feature.

# 0.8.5 — Native RDP, smoother organization and inline delete

- Enable remote clipboard sharing for new and existing RDP entries. Remove the opt-in toggle and extra drive, device, audio, reconnection, cache and gateway restrictions; defer to native mstsc defaults and Windows/server policy.
- Draw the folder success checkmark in a non-layout overlay. Fade the original content without replacing it or changing alignment, size or sibling positions.
- Keep the existing encrypted credential handoff, display preference and Windows certificate choice.
- Replace the old right-aligned DELETE control with a centered muted-red confirmation inside the same row, a cancel icon and Escape support. Preserve row height and position.

# 0.8.4 — Folder organization and duplicate entries

- Drag folders to reorder siblings or nest whole subtrees. Add insertion feedback, eased placement animations and Alt+Left/Right keyboard reordering. Reject self/descendant cycles and external drag data.
- Add Move folder to the context menu and Parent folder to folder editing.
- Center the folder-drop checkmark, fade the label out/in and retain the chip's dimensions.
- Add Duplicate to entry menus. Open a separate unsaved draft, preserving content and settings with a fresh ID, independent timestamps and fresh action consent. Back cancels without creating an entry.

# 0.8.3 — Native Remote Desktop display

- Remove the forced 1280 × 800 resolution, dimension limits and forced smart sizing. Existing RDP entries automatically use native display sizing.
- Start in full screen by default, with a simple per-entry option to start windowed. Let mstsc own window resizing and full-screen switching.
- Keep the working password handoff, certificate warning/choice and clipboard settings. No module reinstall or vault migration is needed.
- Document the native client's distinction between smart sizing and dynamic resolution.

# 0.8.2 — Let Windows offer Connect anyway

- Change generated RDP settings from strict certificate refusal to Windows warning mode (authentication level 2). The user can review the certificate and decide whether to connect, subject to Windows policy.
- Keep NLA/CredSSP enabled and retain the separate unsigned-file publisher warning. No automatic certificate acceptance or system policy changes.
- Refresh first-use consent for the changed launch policy; existing entries need no editing or module reinstall.

# 0.8.1 — Windows Remote Desktop launch

- Replace the embedded session helper with the system mstsc.exe, using a fresh temporary .rdp file with a DPAPI CurrentUser-protected password for each launch. No Credential Manager write or shell.
- Add restricted local scratch storage, startup/failure/cancellation/exit cleanup, and method-specific first-use review. Document same-user decryption exposure and best-effort cleanup timing.
- Clicking an RDP entry copies its password. Add Launch / Launch & copy selection, row tooltip/icon state, and both actions in the context menu and details. Sensitive clipboard settings apply.
- Preserve existing entries and signed module compatibility. Current-Windows automatic sign-in remains unverified; no security policy is weakened to force it.

# 0.8.0 — Local Remote Desktop module

- Add a signed, offline-installable Remote Desktop ZIP and catalog entry. Saved RDP rows connect on click after first-use review; right-click offers connection details.
- Add host-owned RDP editing with masked/reveal password, domain, port, desktop size and optional clipboard sharing. Preserve entries on uninstall/reinstall and reuse encrypted vault/export/backup storage.
- Open one native Microsoft RDP control per dedicated SableLatch helper process. Deliver only the chosen connection through a bounded, single-use local pipe checked against the exact child process; no password arguments, clipboard injection, credential-store writes or .rdp files.
- Require server authentication, enable CredSSP, disable credential saving/prompting, automatic reconnection, persistent bitmap caching and default redirection. Clear owned password buffers and close the helper when its window closes.
- Add core, WPF, real ActiveX and real helper-handoff tests. Successful remote login against a disposable RDP server remains untested; the native failure path uses loopback and fictional data.

# 0.7.2 — Direct dragging and formatted text

- Align the top + menu to the right edge of its button, opening inward into the panel.
- Remove arrange mode and its toolbar button. Drag entry rows directly to reorder or drop into folder chips; drop on the parent breadcrumb to move up. Show brief folder confirmation and ease row movement. Alt+Up/Down moves a focused entry without a mouse.
- Preserve safe HTML clipboard formatting in built-in Text entries, alongside plain text. Common inline formatting, lists and tables survive copying to a supporting destination. Strip active content, external images and unsupported styles; bound size and complexity. Editing the plain text removes stale formatting.
- Document the agreed RDP helper design (not implemented in this release) and publishing/catalog procedure. Verify the live signed PuTTY catalog and ZIP hash.

# 0.7.1 — Compact navigation and smoother editing

- Smooth wheel scrolling across pages and nested editors, respecting Windows animation preferences and wheel settings; no idle timer.
- Replace the bottom Add entry button with a compact entry/folder menu on the top + button. Keep the window fixed and use the freed list space.
- Unify the type selector and keep the entry name when changing between text, secret, login and module types.
- Show installed module checkmarks and Already installed in package review and the catalog.
- Start Login Run & copy with the username, keep the panel open, then copy the password on the next row click before hiding an unpinned panel.
- Default newly selected CMD/PowerShell actions to keep their terminal open, with the option to close after completion. Preserve existing saved choices.
- Use a crisp terminal icon for PuTTY SSH entries.

# 0.7.0 — ZIP modules and protected PuTTY connections

- Install data-only module ZIPs, review community/official status, enable/disable or uninstall while preserving encrypted entries.
- Add More types, host-rendered custom fields and actions, module settings, signed official packages and an on-demand signed GitHub catalog. The included PuTTY module installs offline.
- Add PuTTY SSH entries with encrypted passwords, details and explicit Run, local first-run consent, executable signature/hash verification, and single-use local named-pipe delivery tied to the launched process.
- Advanced SSH options include port, expected host fingerprint, IP family, compression, keepalive and terminal font/size. Password-only initially; private keys follow later.
- Reject executable ZIP payloads, unsafe archive names, unknown APIs and changes that downgrade secret field schemas. No background module tasks or direct module network access.
- Provide a ready-to-install quick-note sample, beginner/AI author guide, packaging tool and official-signing helper.
- Clear mutable password transfer buffers on success, cancellation and failure; record module lifecycle events without credentials or connection details.

# 0.6.6 — quit confirmation and editor refinements

- Settings Quit now requires a second Confirm quit click; hiding the panel or leaving Settings cancels it. The button keeps a fixed width.
- Revealed values keep the same eye icon with a diagonal slash, without changing the reveal/hide behavior.
- Advanced editor footer uses a 1:2 Test action / Save entry split with the same height and alignment. Save remains full-width with Advanced off.
# 0.6.5 — consistent controls and capture protection

- Kept backup setup unchecked by default; existing saved preferences are preserved.
- Advanced reveals a closed dropdown and hides settings until an action type is selected.
- Added masked multiline secret editing, paste, eye reveal, and protected automation behavior.
- Extended Run & copy to Text, with a segmented selector and matching right-click actions.
- Aligned form/footer buttons, shrank color swatches, themed tooltips and removed the copy badge background.
- Added Keep terminal open for CMD and PowerShell, with consent and test invalidation.
- Protected native main-panel, menu, dropdown and tooltip windows from supported capture APIs, with failure status in Security settings.
- Portable archives include the runtime and verify every packaged file against its source hash.
# 0.6.4 — simpler secret and action controls

- Replaced Reveal while editing with an eye inside the value box.
- Made colors independent of Advanced; removed the redundant Show an action button checkbox.
- Advanced opens the action-type dropdown before application selection and uses the active theme accent.
- Added Run / Run & copy modes for Secret and Login actions, with a compact copy badge, sensitive clipboard handling and updated first-run approval identity.
- Added Quit to the main Settings footer beside About.
- Packaging verifies every ZIP entry against its source hash; runtime verification runs the extracted portable ZIP.
# 0.6.3 — unified settings search and local action approvals

- Combined Windows Settings and Control Panel into one 208-destination catalog, with keyword search, distinct icons/source labels and six default suggestions.
- Opened the destination picker immediately when selecting Application or Windows & Control Panel; prevented mouse-wheel dropdown selection changes.
- Moved Advanced to a compact on/off switch beside New/Edit entry.
- Added device-protected, bounded local first-run approvals keyed to exact entry and action content. Imported IDs, changed commands and new computers require review, including existing-entry tests.
- Separated one-time local review from Verify each time; imports preserve the repeat-review preference. Cancelled and failed launches never grant consent.
- Kept approval digests out of backups and exports; no resident catalog service or plaintext command history.
# 0.6.2 — action editor refinement

- Kept Test action and Save entry separate, with a dimmed, guarded Save until testing succeeds; failed tests cannot enable saving.
- Fixed row action tooltips to Run and removed the tooltip editor.
- Added a highlighted application picker with focused fixed search, executable icons and a separate Browse fallback; hidden editor scroll cues no longer leak through it.
- Added friendly Windows Settings and Control Panel pickers, plus Windows+R-style Run actions.
- Tucked starting folder into an optional control; blank starts in the Windows user folder.
- Expanded scroll fades and centered them at the viewport edges, with soft side falloff.
- Added per-field explanations after three failures, preserving PIN attempt protection and targeting the visible secret editor when revealed.
# 0.6.1 — fixed panel and action workflow

- Fixed every page at the compact folder size and softened scroll cues vertically and at both sides.
- Moved Advanced into the entry-type tabs, Plugins into main Settings, and About into its footer. Layout choices now belong only to installed plugin layouts.
- Added an on-demand desktop application picker with search and Browse fallback.
- Added precise missing-field feedback and cleared stale targets/arguments on action-type changes.
- Added Test action before saving new/changed actions, with Run action beside Save.
- Made per-launch verification optional. Imported actions enable it; local actions default to direct launch.
- Passed 129 core and 153 WPF interaction checks.
# 0.6.0 — advanced entries and simpler settings

- Added an Advanced entry button, muted row colors, and independent application/Windows settings/PowerShell/CMD actions alongside the existing content types.
- Encrypted action metadata follows normal save, Trash, backup and export flows. Copying never invokes the action; every launch has an explicit review.
- Fixed WPF taskbar registration to follow pinning, with Always and Never options in App preferences.
- Split Settings into everyday controls and an Advanced hub for less frequent vault tools.
- Attached list overflow overlays to a local layer, added contrasting edge glows, and removed unused folder-window space below Add entry.
- Added encryption round-trip, action preparation/launch, taskbar state, navigation and layout checks.
# 0.5.1 — readability and Enter support

- Increased default and bundled theme background opacity from 80% to approximately 95%; no live blur rendering added.
- Enter invokes Save/Next/Unlock in setup, PIN configuration, recovery, entry editing, folders, settings and transfer forms through one shared page-action route.
- Preserved Shift+Enter multiline input, focused-button behavior, dropdown selection and shortcut capture; ignored key repeats and busy submissions.
- Verified keyboard submission through the actual setup/PIN/entry/settings handlers, including all five failed PIN attempts.
# 0.5.0 — welcome, scroll and settings polish

- Animated minimal welcome with Create and Restore; encrypted import stays in Settings.
- Subtle text shadows and muted green recovery-key copy feedback.
- Real folder icons with an inline Customize picker; the root All items label is no longer a button.
- Scroll fades above/below all overflowing pages, correct proportional thin-thumb dragging, and unloaded-overlay cleanup.
- Resumable encrypted setup checklist for backup preference, Trash days and shortcut only.
- Double-click the title to restore default placement without a button or hand cursor.
- Fixed settings save footers; one Back prompts for unsaved changes, a second discards. Changed drafts reset this confirmation.
# 0.4.0 — setup, transfers and interaction fixes

- First-run welcome with new vault, backup restore and encrypted import paths; Back/Next setup and an initially masked recovery key with explicit saved confirmation.
- Password-only authenticated encrypted exports for entries/folders/attachments; independent random salt and Argon2id, safe additive imports and preserved destination credentials.
- Serialized five-attempt PIN gate, input clearing/disable through feedback, and background click-to-focus on the locked page.
- Fixed editor Save and settings Back positions, close list/footer spacing, bottom scroll fade, thin scrollbar, vector notepad icons and rounded checkboxes.
- Native Alt+Tab visibility follows pinning; moving to a folder opens the destination choices immediately.
# 0.3.0

- Distinct header active states; smooth whole-row hover; custom dark context menus.
- Smaller 342 × 446 popup with a maximum 4.5-row viewport.
- Centered, box-free typed PIN input; keypad removed; minimum reduced to four digits.
- Remaining-attempt hints only for the last three tries; five failures force the full password.
- Back navigation follows nested settings pages.
- Encrypted creation/edit metadata, a capped protected event journal, and on-demand static HTML audit export.

# 0.2.0

- Rounded, smaller, borderless popup; search on demand; About moved into Settings.
- Two-click login rows with username/password feedback and temporary topmost behavior between copies.
- Faded edit markers, five-second hover-to-trash transition, and red DELETE confirmation.
- Rearrangement insertion line and correct before/after positioning.
- Segmented entry types with per-type draft preservation.
- Animated red/shake validation and quieter forms.
- Full password after process start; configurable quick PIN for subsequent locks with an optional number pad.
- Press-to-record shortcut control and restore-default action.
- Additional security and interaction checks; compatible encrypted vault format v1.

External executable plugins and installer packaging remain deferred. This portable preview has not received an independent security audit.
