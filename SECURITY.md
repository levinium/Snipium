# Security

## Reporting a vulnerability

Please report security issues privately through
**[GitHub's private vulnerability reporting](https://github.com/levinium/Snipium/security/advisories/new)**
rather than opening a public issue.

You should get an acknowledgement within a week. This is a single-maintainer project, so please
allow reasonable time for a fix before disclosing publicly.

## Why a screenshot tool needs the access it asks for

Snipium sees your screen and listens for its shortcuts. Both deserve a plain explanation rather than a
reassurance.

**The screen.** Capturing is the whole point, so Snipium reads the screen's pixels, but only when
you start a capture (a shortcut, the tray menu or `snipium --capture`). It does not watch or
record the screen in the background. On macOS this is the **Screen Recording** permission; on
Wayland the desktop's Screenshot portal, which may ask you each time.

**The keyboard on macOS and Linux.** Snipium registers its shortcuts with the system's own hotkey
mechanism (`RegisterEventHotKey` on macOS, key grabs on X11, the GlobalShortcuts portal on
Wayland). The system tells Snipium only when one of *its* shortcuts is pressed; no other keystroke
ever reaches it.

**The keyboard on Windows.** Here Snipium installs a `WH_KEYBOARD_LL` low-level keyboard hook,
the same mechanism a keylogger uses, so it needs saying why. Windows 11 lets Print Screen through
to the shell even when another app has registered it with `RegisterHotKey`, and Snipping Tool then
opens on top of Snipium's selection. A low-level hook sits ahead of the shell and can stop the key
there. The callback compares each key with the table of Snipium's shortcuts and decides one thing:
act on it or pass it on. Keystrokes are not logged, buffered, counted or sent anywhere; a key that
matches no shortcut leaves no trace of any kind. The code is in
`src/Snipium.Platform.Windows/Hotkeys/WindowsGlobalHotkeys.cs`.

**Print Screen on Windows 11.** To own the key, Snipium switches off Windows' own "Use the Print
screen key to open screen capture" setting, a per-user value under
`HKEY_CURRENT_USER\Control Panel\Keyboard`. Turning **Take over Print Screen** off in Settings gives
the key back.

## What leaves the machine

Under normal use, nothing but the update check.

The AI tools (object eraser, face blur, text redaction, background removal, text recognition) run
on your own processor with models that come inside the download. No picture, no text read from a
picture, and nothing about what is on your screen is ever sent anywhere. They work with the
network unplugged.

The update check is a request for a public file: the list of releases, which installed copies
read from this repository's `updates` branch. It carries no identifier, no machine details, no
settings and no usage data, and the comparison happens on your machine. When a newer version
exists, the update itself is downloaded from the GitHub release. **Check for updates** can be
turned off in Settings, and with it off Snipium makes no network requests at all.

There is no telemetry, no analytics, no crash reporting and no account.

## What stays on the machine

| What | Where |
| --- | --- |
| Captures you save | your Downloads folder, or the folder you chose |
| Settings | `settings.json` in `%APPDATA%\Snipium` (Windows) or `~/.config/Snipium` (macOS, Linux) |
| Capture history | `history/` in the same folder; turn **Keep history** off to keep none |
| Logs and crash reports | `logs/` in the same folder |

The history holds copies of your recent captures, which can include whatever was on screen.
Clearing it in Settings deletes those files.

## Updating itself

Snipium installs and updates with [Velopack](https://velopack.io/). Updates come only from this
repository's GitHub releases, over HTTPS, and each package's SHA-256 is checked against the
release list before it is applied.

Be clear about what that does and does not establish: the list is published from the same place
as the packages, so it proves the update arrived intact, not that the release is trustworthy.
**Code signing is what would establish that**, and the builds are not signed yet, which is why
Windows SmartScreen and macOS Gatekeeper warn before the first run.

## Reproducing a release

Releases are built by GitHub Actions from a tagged commit, never from a maintainer's machine. The
workflow is `.github/workflows/release.yml` and its logs are public. The AI models are downloaded
by `tools/fetch-models.ps1` from each project's own repository, pinned to a commit, and checked
against a SHA-256 written in that script, so a changed model fails the build rather than ships.
Every package runs a self-check from the finished installer before it is published.
