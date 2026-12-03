# Changelog

Each release has a `## vX.Y.Z (YYYY-MM-DD)` section. The release workflow copies the section of the
tagged version into the GitHub release notes, and OK-Manager shows it as the update notes.

## v0.1.12 (2026-12-03)
- Startup apps are now kept from starting in the child session for up to 3 minutes while it logs on, including Startup folder items that could raise UAC prompts there. Original settings are restored afterwards, also after a crash.
- Added a "Don't start in child session" list in Settings: selected logon tasks of your account (such as Clash Verge) are disabled temporarily while connecting, so they no longer pop up on the main desktop.
- Fixed the child session agent sometimes running as SYSTEM instead of the current user. The log now shows the agent's account and warns when it is not your account or lacks administrator rights.
- Child Session now checks whether the Windows version supports it and prompts to upgrade when it does not.
- "Check All Updates" changes to a highlighted "Update All (N)" button when updates are found.
- Redesigned the queue toggle as a switch, restyled the confirmation dialogs, and added a "Don't ask again" option to the close prompt.

## v0.1.11 (2026-12-03)
- Added a "Download from Netdisk" option (Baidu & Quark Netdisk links) in the Choose Source dialog, and sized the dialog to fit all options without a scrollbar.
- Implemented online updates for "Use Existing Local Install" projects (incremental git updates for ok-script pyappify apps, and MirrorChyan/GitHub updates for other projects).
- Added missing MirrorChyan download sources for OK-GF2, OK-KES, and OK-Onmyoji.
- Clicking the window close button now prompts whether to minimize to the system tray or exit (default: exit), and asks for confirmation to stop running tasks before exiting.

## v0.1.10 (2026-12-03)
- Added ZenlessZoneZero-OneDragon (`zzz-od`) support with dual-launcher fallback.
- Added Start with Windows setting (enabled by default; never auto-starts inside a Windows Child Session).
- Added a system tray icon with quick Show Window, Start/Stop Queue, and Exit actions (closing the window minimizes to the tray).
- Added a queue auto-run schedule dropdown (Never, Immediately after app starts, 15 minutes after app starts, 1 hour after app starts, or after 15 minutes computer is idle), running at most once per day respecting the Daily Reset Hour.
- Added a "Shutdown PC after all tasks done" checkbox to the run queue (default off).

## v0.1.8 (2026-12-02)
- Added English, Simplified Chinese and Traditional Chinese interface languages, switchable in Settings. The Chinese app name is now OK脚本管家.
- New OK tiger icon for the app, its windows and the installer.
- Added search to the Add Project dialog.
- MirrorChyan CDKs are now validated before they are saved, with a clear error message when a CDK is invalid.
- Auto-discovery now also recognizes desktop/Start Menu shortcuts that point to a git source checkout.
- Rewrote the README as a user guide; developer documentation moved to docs/DEVELOPMENT.md.

## v0.1.7 (2026-12-02)
- Added support for all game automation projects from ok-script.com (OK-NTE, OK-EndField, OK-GF2, OK-AP, OK-BD2, OK-KES, OK-Star-Resonance, OK-Onmyoji, OK-DNA) with project icons, MirrorChyan/GitHub sources, and ok-script task integration.
- Added Emulator tab and MAA / MaaFramework run adapters for sequential multi-target execution across desktop sessions and Android emulator instances.
- Added async startup loading, desktop/Start Menu shortcut discovery, and game-aware project prioritization in the Add Project picker.
- Added day-grouped Reports tab with 7-day run history and automatic daily status refresh on project cards.
- Improved queue execution: prioritizes child-session reuse, skips projects already completed today when starting the queue, and refines status indicators.
- Improved UI polish: elevated modal dialog border/shadow contrast and added right padding so scrollbars no longer overlap project card borders.

## v0.1.6 (2026-12-01)
- OK-Manager self-update now checks and downloads from MirrorChyan first when a CDK is configured, falling back to GitHub Releases on error or when a full package is needed.

## v0.1.5 (2026-12-01)
- Added March7thAssistant and BetterGI support (MirrorChyan and GitHub sources, including Windows child-session execution and wrapped Kachina installer packages).
- Added run reports (retained for up to 7 days), per-card queue task selection (including console-mode ok-script tasks), and drag-to-reorder project cards.
- Simplified project cards with MirrorChyan icons, removed the separate git sync-dependencies button, and stopped waiting on the game when a script leaves it running.
- Added MirrorChyan release distribution and release-note sync to CI.

## v0.1.4 (2026-11-28)
- The window title shows the running version.
- After an update, the first start says "OK-Manager updated from vX to vY" in the status bar and the log.

## v0.1.3 (2026-11-28)
- In-app updates download only the files changed since the previous release: about 0.3 MB instead of about 60 MB. Unchanged files such as the .NET runtime are no longer downloaded again; when versions were skipped and local files differ, the full package is used instead.
- Release packages are 7z: `-update.7z` (update) and `-full.7z` (the whole app, also usable as a portable copy). v0.1.2 and earlier cannot read the new format; upgrade once with the installer.

## v0.1.2 (2026-11-28)
- The sidebar shows the running version under the title.

## v0.1.1 (2026-11-28)
- First release: install, update and run automation projects (OK-WW, MAA) on the main desktop or in a Windows child session.
- Full installer (`OK-Manager-vX.Y.Z-setup.exe`) and an update-only package (`OK-Manager-vX.Y.Z-update.zip`).
- In-app update: Settings → "Check for updates" downloads the update package, applies it and restarts OK-Manager.
