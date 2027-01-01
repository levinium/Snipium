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

Each release adds 0.0.1 to the last, for fixes and new features alike. The larger numbers are for
a change that breaks an existing setup, such as settings that will not load or default shortcuts
moving under someone who has learned them.

## 0.4.2 — 1 January 2027

- On Windows, **Set up again** on the note that Snipium isn't running as administrator now ends with a
  note that it is, instead of opening Settings. Settings also says when Snipium is running that way.

## 0.4.1 — 1 January 2027

- On Windows, shortcuts now work while a program running as administrator is in front, such as a
  game started by a launcher that needs administrator rights. There, Print Screen on its own also
  puts a picture of the whole screen on the clipboard, Esc doesn't cancel a selection until you've
  clicked (right-click does), and other single keys such as F9 don't work.
- **Settings > General > Run as administrator** (Windows, off by default) removes those limits. Windows
  asks once, and Snipium then starts that way by itself.

## 0.4.0 — 27 December 2026

- The magnifier now sits beside the pointer by default, so what you're pointing at stays in view.
  If you've saved your settings since 0.2.0, yours stays where it was: choose **On the pointer** or
  **Beside the pointer** in **Settings > Capture > Magnifier and crosshair**.

## 0.3.0 — 22 December 2026

- **Check for updates…** in the tray opens a small window that shows the check, then says you have
  the latest version or downloads the new one and offers to install it and restart.
- On Windows the crosshair keeps closer to the mouse. Each frame is now drawn just before the
  screen refreshes, from where the pointer is at that moment, instead of up to a whole refresh
  earlier.
- The crosshair sits exactly on the pointer's pixel at every display scale. Above 100% it could be
  a pixel or two off and move in uneven steps.
- The mouse pointer is hidden whenever the crosshair is on, not only with the magnifier on the
  pointer, so nothing on screen moves ahead of the lines. A small mark shows the exact pixel.
- The bar at the top while capturing is redrawn: keys look like keys, and the mouse actions have
  their own icons.
- Enter while capturing always takes the whole screen, as the bar says. Over a window it used to
  take only the window, which a click does.
- A download that fails is no longer reported as a failed check for updates.

## 0.2.2 — 22 December 2026

- Selecting an area is smooth on large and multiple monitors. With three 4K monitors on an
  entry-level graphics card the crosshair updated about 5 times a second; now it follows at the
  screen's full 60. On Windows the frozen desktop is painted once, and the lines, lens and
  selection are moved over it by Windows itself.
- The label with a window's title shows only on the monitors that window is on.

## 0.2.1 — 21 December 2026

- **Start with Windows** (or macOS, or Linux) now works from the first run. It showed as on, but
  Snipium was only added to the system's start-up list after switching it off and on again.
- Linux: the start-up entry points at the AppImage itself, not the temporary folder it runs from.
- Windows: uninstalling removes Snipium from the start-up list.

## 0.2.0 — 21 December 2026

### Selecting an area

- The magnifier is now a lens on the pointer: it magnifies exactly what you're on, with the size
  and colour just under it, and the crosshair runs through it for lining up an edge.
- The crosshair is a thin line that shows on light and dark screens, and tags at the screen's
  edges give the pointer's X and Y.
- The lens stays latched to the mouse: the system pointer is hidden while the lens is on it, and
  a move only redraws what's on top of the frozen screen.
- **Settings > Capture > Magnifier and crosshair**, with a live preview: the magnifier on or
  beside the pointer, round or square, its size, zoom and colour (matching the theme by default),
  the crosshair across the screen or short, in the magnifier or not, and the position tags. A
  magnifier or crosshair switched off in 0.1.0 stays off.

### Editing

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
