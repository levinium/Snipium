# Changelog

What changed in each version of Snipium. Installed copies update themselves; the
[releases page](https://github.com/levinium/Snipium/releases) has every version's packages.

## How versioning works here

The version lives in one place: `<Version>` in `src/Snipium.App/Snipium.App.csproj`. A pushed
version tag (`v0.1.0`) makes a release with that number; any other build of `main` is marked
`0.1.0-ci.<run>` and never offered as an update.

**To release a new version:**

1. Set `<Version>` in `src/Snipium.App/Snipium.App.csproj`.
2. Move the notes below from Unreleased into a section for the version.
3. Commit, then tag and push: `git tag v0.1.0` and `git push origin main v0.1.0`.
4. The Packages workflow builds and self-checks all six platforms, publishes the GitHub release,
   and then adds the new version to the update lists on the `updates` branch, which is what
   installed copies read.

Numbering follows the usual three parts, `MAJOR.MINOR.PATCH`: PATCH for fixes only, MINOR for new
capability, MAJOR for a change that breaks an existing setup, such as settings that will not load
or default shortcuts moving under someone who has learned them.

## Unreleased

- Selecting an area: the magnifier is now a lens on the pointer, magnifying exactly what it's
  on, with the size and colour just under it. It shrinks while the pointer moves fast. The
  crosshair is a thin line that shows on light and dark screens, and tags at the screen's edges
  give the pointer's X and Y.
- The lens keeps up with the mouse: the system pointer is hidden while the lens is on it, and a
  move only redraws the marks, not the whole frozen screen.
- **Settings > Capture > Magnifier and crosshair**, with a live preview: the magnifier on or
  beside the pointer, round or square, its size and zoom, the crosshair across the screen or
  short, the crosshair through the magnifier (on by default, for lining up edges), the position
  tags, and their colour (matching the theme by default). Magnifier or
  crosshair switched off in 0.1.0 stays off.
- Speech bubbles no longer show a **Filled** box that did nothing; a bubble's colour is set under
  **Bubble colour**.

## 0.1.0 — 20 December 2026

The first release.

### Capturing

- **Print Screen** freezes the screen and lets you drag out an area, with a magnifier and
  crosshair showing the position, size and colour under the pointer. Hover a window to take just
  that window.
- Window, full-screen, monitor, last-area and delayed captures, each on its own shortcut and in
  the tray menu.
- **Capture text** reads the words in an area onto the clipboard.
- A preview after each capture: **Save** (to Downloads by default), **Copy**, **Edit** or **Pin**.
- A real camera shutter sound (a recorded Nikon F4) on each capture, the same on every platform;
  switch it off or hear it in Settings → Capture.
- Windows: takes over Print Screen, switching off Windows 11's own Snipping Tool shortcut while
  it does. macOS: F13 (a PC keyboard's Print Screen), a menu-bar icon and no Dock icon. Linux:
  X11 and Wayland, through the desktop portals, or `snipium --capture region` bound to a key.

### Editing

- Arrows, lines, boxes, ellipses, pen, highlighter, text, speech-bubble callouts and numbered
  steps, all editable until saved.
- Blur, pixelate and solid redaction, burned into the saved picture.
- Spotlight, magnifier and highlight box.
- A full colour picker (saturation square, hue and opacity, HSB, RGB and hex) beside the swatches,
  plus an eyedropper for colours in the picture.
- Crop, resize, rotate, and a frame (shadow, rounded corners, border, padding); undo and redo.

### On-device AI

- Object eraser, face blur, **Hide personal info** (emails, phone numbers, card numbers, IP
  addresses, keys, tokens and passwords; pick which), background removal and text recognition, all running locally with
  models that come inside the download.

### Everything else

- Open from the clipboard, a file or the capture history; pin captures to the screen; colour
  picker.
- Light and dark themes; customisable shortcuts; starts with your computer.
- Updates itself. The update check reads a list kept on this repository's `updates` branch, so
  checking never counts as a release download.
