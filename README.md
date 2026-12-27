<img src="assets/snipium.png" width="72" alt="">

# Snipium

**Press Print Screen, drag a box, and mark it up, free, on your own computer.**

A screenshot and markup tool for Windows, macOS and Linux that lives in the tray. Capture an area,
a window or a whole screen, then add arrows, boxes, numbered steps and blur before you share it.
Its AI tools (erasing objects, blurring faces, hiding email addresses and card numbers, cutting
out backgrounds, reading text) run on your own machine: nothing leaves your computer, and the
only thing Snipium ever asks the internet is whether a newer version exists.

[![Latest release](https://img.shields.io/github/v/release/levinium/Snipium?label=download&color=0F7F8C)](https://github.com/levinium/Snipium/releases/latest)
[![Downloads](https://img.shields.io/github/downloads/levinium/Snipium/total?color=0F7F8C)](https://github.com/levinium/Snipium/releases)
![Platform](https://img.shields.io/badge/platform-Windows%20%7C%20macOS%20%7C%20Linux-555)
[![CI](https://github.com/levinium/Snipium/actions/workflows/ci.yml/badge.svg)](https://github.com/levinium/Snipium/actions/workflows/ci.yml)
[![Sponsor](https://img.shields.io/badge/sponsor-%E2%99%A5-0F7F8C)](https://github.com/sponsors/levinium)

<p align="center"><b>Press Print Screen and drag…</b><br>
<img src="docs/screenshots/select.png" alt="Dragging a box over a blog post, with a magnifying lens beside the pointer showing the corner of a chart bar, its size and colour under it, and a crosshair with X and Y tags"></p>

<p align="center"><b>…then point things out, and paste it anywhere.</b><br>
<img src="docs/screenshots/editor.png" alt="The same blog post in Snipium's editor, with a red box round a sentence, a speech bubble asking about it, and a red arrow and label pointing at a bar in a chart"></p>

## Download

| For | Download |
| --- | --- |
| Windows, 64-bit (Intel or AMD) | **[Snipium-win-x64-Setup.exe](https://github.com/levinium/Snipium/releases/latest/download/Snipium-win-x64-Setup.exe)** |
| Windows on ARM | **[Snipium-win-arm64-Setup.exe](https://github.com/levinium/Snipium/releases/latest/download/Snipium-win-arm64-Setup.exe)** |
| Mac with Apple silicon (M1 and later) | **[Snipium-osx-arm64-Setup.pkg](https://github.com/levinium/Snipium/releases/download/v0.3.0/Snipium-osx-arm64-Setup.pkg)** (0.3.0; updates itself when a newer Mac version is out) |
| Mac with an Intel processor | **[Snipium-osx-x64-Setup.pkg](https://github.com/levinium/Snipium/releases/download/v0.2.1/Snipium-osx-x64-Setup.pkg)** (0.2.1; updates itself when a newer Mac version is out) |
| Linux, 64-bit | **[Snipium-linux-x64.AppImage](https://github.com/levinium/Snipium/releases/latest/download/Snipium-linux-x64.AppImage)** |
| Linux on ARM | **[Snipium-linux-arm64.AppImage](https://github.com/levinium/Snipium/releases/latest/download/Snipium-linux-arm64.AppImage)** |

The downloads are large for a screenshot tool, because the .NET runtime and the AI models are
inside them. Nothing else needs installing first, and nothing is downloaded later.

Not sure which Mac you have? Open the Apple menu and choose **About This Mac**. A chip whose name
starts with "Apple M" means Apple silicon; a processor whose name includes Intel means Intel.

The [release page](https://github.com/levinium/Snipium/releases/latest) also has a Windows `.msi`
for installing across an organization, and a `Portable.zip` for Windows and Mac that runs from any
folder without installing.

### Windows

Run the Setup file. It installs for you alone, so it needs no administrator password, starts
Snipium in the tray and puts it in the Start menu. Remove it from **Settings**, then **Apps**, like
any other app.

Snipium takes over the **Print Screen** key. Windows 11 normally opens its own Snipping Tool on
that key, so Snipium switches that shortcut off (the same switch as **Settings > Accessibility >
Keyboard > Use the Print screen key to open screen capture**). Turn **Use Print Screen for
Snipium** off in Snipium's Settings to give the key back.

The installer is not code-signed yet, so Windows may say it protected your PC. Choose
**More info**, then **Run anyway**.

### Mac

Open the `.pkg` and follow the installer. Snipium goes into **Applications** and runs in the menu
bar, with no Dock icon.

Macs have no Print Screen key, so Snipium uses **F13**, which is where Print Screen sits on a PC
keyboard plugged into a Mac. Choose any other shortcut in Settings.

macOS asks for **Screen Recording** permission the first time you capture. Allow it in **System
Settings > Privacy & Security > Screen & System Audio Recording**, then quit and reopen Snipium.
Without it macOS only lets an app see the desktop wallpaper and its own windows.

The installer is not notarized by Apple yet, so the first time macOS says it cannot verify it.
You only need to allow it once:

1. Choose **Done** (not Move to Trash).
2. Open **System Settings**, then **Privacy & Security**, and scroll down.
3. Choose **Open Anyway** next to the message about Snipium, and confirm with your password.

### Linux

Make the AppImage runnable and open it:

```sh
chmod +x Snipium-linux-x64.AppImage
./Snipium-linux-x64.AppImage
```

AppImages need FUSE 2. Most desktops have it; on Ubuntu 24.04 and later install `libfuse2t64`.
Without it, run it with `APPIMAGE_EXTRACT_AND_RUN=1` in front.

On X11, Print Screen works as on Windows. On Wayland, apps may not listen to the keyboard on their
own: Snipium asks the desktop for its shortcuts through the GlobalShortcuts portal (KDE Plasma and
recent GNOME have it) and captures through the Screenshot portal, which may ask you to confirm. If
your desktop has no GlobalShortcuts portal, bind Print Screen to this command in its keyboard
settings instead:

```sh
snipium --capture region
```

(`snipium --help` lists the other captures, such as `window`, `fullscreen` and `text`.) Use the full
path of the AppImage if it isn't on your `PATH`.

### Updates

Installed copies keep themselves up to date. Snipium checks when it starts and every few hours, and
whenever you choose **Check for updates…** in the tray menu, which opens a small window that shows
the check, then says you have the latest version or offers **Install and restart**. A new version
downloads in the background, usually only the part that changed. Nothing changes until you choose it
or quit Snipium.

The check is one request for a public file in this repository (the list of releases, kept on its
own branch), not for the release itself, so checking never counts as a download. Nothing about
you, your computer or your screenshots is sent. Turn it off in Settings and Snipium makes no
network requests at all.

---

### If it earns a place on your keyboard

Snipium is free and open source, and will stay that way: no paid version, no account, no
watermark, and nothing held back.

If it saves you the price of a licence for something else, you can put something toward keeping
it working.

[![Sponsor on GitHub](https://img.shields.io/badge/%E2%9D%A4%20%20Sponsor%20on%20GitHub-0F7F8C?style=for-the-badge&labelColor=0A3440)](https://github.com/sponsors/levinium)

Not at all expected. Starring the repo, or pointing someone at it the next time they paste a
photo of their screen, helps just as much.

---

## What it does

### Print Screen, then drag

Press **Print Screen** and the screen freezes under a dim layer. Drag a box over what you want.
A lens beside the pointer shows the pixels under it enlarged, with the size of the box so far and
the colour under the pointer beneath it, and a crosshair with the X and Y at the screen's
edges, so an edge can be hit exactly. Prefer the magnifier right on the pointer, square, bigger,
or in another colour? **Settings > Capture > Magnifier and crosshair** has a live preview.
Hover a window and it lights up: click to take just that window. Arrow keys nudge the
box a pixel at a time; **Esc** cancels.

| Capture | Windows and Linux | Mac |
| --- | --- | --- |
| An area | `Print Screen` | `F13` |
| A window | `Alt+Print Screen` | `Option+F13` |
| The whole screen | `Ctrl+Print Screen` | `Ctrl+F13` |
| The same area as last time | `Shift+Print Screen` | `Shift+F13` |
| An area, after a few seconds (to open a menu first) | `Ctrl+Shift+Print Screen` | `Ctrl+Shift+F13` |
| The text in an area, copied as text | `Ctrl+Alt+Print Screen` | `Ctrl+Option+F13` |

The monitor under the pointer and **Edit the clipboard** have no key to start with. Every
shortcut can be changed or cleared in Settings, and every capture is also in the tray menu.

### Then save, copy, edit or pin

<img src="docs/screenshots/preview.png" width="520" align="right" alt="The preview in the corner of the screen, with Save to Downloads, Copied, Edit, Pin to screen and Copy text">

A small preview appears in the corner. **Save** puts the picture in your Downloads folder (or a
folder you choose, named the way you choose), **Edit** opens the editor, and **Pin** keeps it on
screen. Snipium copies each capture to the clipboard straight away, so it's ready to paste
whatever you pick; the preview says **Copied** to show it. Or have every capture saved or opened
in the editor without asking.

A short camera shutter (a real Nikon F4, recorded) tells you the picture was taken. Switch it off
in Settings if you'd rather work in silence.

**Capture text** reads the words in the area you drag and puts them on the clipboard as text: an
error message, a line from a video, a table in a picture.
<br clear="right">

### Mark it up

| Tool | What it does |
| --- | --- |
| **Arrow**, **Line** | Straight, with a choice of heads, colour and thickness |
| **Box**, **Circle** | Outlined or filled, with rounded corners if you like |
| **Pen**, **Highlighter**, **Highlight box** | Freehand, or a see-through marker like the real thing |
| **Text**, **Speech bubble** | Words on the picture, or in a bubble pointing at something |
| **Numbered step** | Circles that count 1, 2, 3 by themselves, for walking someone through a screen |
| **Pixelate**, **Blur**, **Black out** | Hide part of the picture in blocks, softly, or under a solid box |
| **Spotlight**, **Magnifier** | Darken everything but one part, or show a detail bigger |
| **Crop**, **Resize**, **Rotate** | Trim to what matters, scale it, turn it or flip it |
| **Frame** | A shadow, rounded corners, a border or padding, for pasting into documents |

Everything you add stays editable until you save: click it to move it, recolour it or delete it.
Undo and redo go back as far as the capture. Blur, pixelate and black out are burned into the
pixels when you save or copy, so what was under them is gone from the file, not just covered.

<table>
<tr>
<td width="50%"><img src="docs/screenshots/color-picker.png" alt="The colour picker open beside the editor's colour swatches, with a saturation square, hue and opacity strips, and HSB, RGB and hex fields"></td>
<td width="50%"><img src="docs/screenshots/light.png" alt="The editor in the light theme with a speech bubble selected"></td>
</tr>
<tr>
<td>Pick any colour the way you would in a design tool: drag in the square, type a hex code or
the RGB values, set the opacity, or take one from the picture with the eyedropper.</td>
<td>Dark or light, following your system or your choice.</td>
</tr>
</table>

### AI that stays on your computer

| Tool | What it does |
| --- | --- |
| **Erase** | Paint over something (a stray window, a notification, a person) and it is filled in from what's around it |
| **Blur faces** | Finds every face and blurs it, or does so for every capture if you like |
| **Hide personal info** | Reads the picture and blacks out email addresses, phone numbers, card numbers, IP addresses and keys, tokens or passwords; you pick which |
| **Remove background** | Keeps the subject and makes the rest transparent |
| **Copy text** | Reads all the words in the picture onto the clipboard |

They run on your own processor with open models that come inside the download
([YuNet](https://github.com/opencv/opencv_zoo/tree/main/models/face_detection_yunet) for faces,
[LaMa](https://github.com/advimman/lama) for erasing,
[BiRefNet](https://github.com/ZhengPeng7/BiRefNet) for backgrounds and
[PaddleOCR](https://github.com/PaddlePaddle/PaddleOCR) for text). Nothing leaves your computer:
there is no account and no server to send a picture to, and they work with the network unplugged.

![Hide personal info has blacked out the phone number and email address on a booking page, with its list of what to look for open](docs/screenshots/hide-personal-info.png)

Text recognition can miss things, so look over the picture before you share it. Pixelate is
there for anything it didn't catch.

### And the rest

- **Open** a picture from the clipboard, a file, or the **History** of recent captures, and edit
  it like a capture.
- **Pin** a capture to the screen: it floats above other windows and can be dragged anywhere,
  handy for copying from one window into another.
- **Screen colour**: while dragging out a capture, press **C** to copy the colour under the
  pointer as a hex code instead.
- **History** keeps your recent captures (100 by default, or none at all) to reopen, copy or save
  later.
- **Light and dark themes** follow your system, or pick one.
- **Starts with your computer**, quietly in the tray, unless you turn that off. Every capture is
  in the tray menu too.
- **Settings** for every shortcut, where captures are saved and how they're named, what happens
  after a capture, and which AI tools run by themselves.

<table>
<tr>
<td width="62%"><img src="docs/screenshots/settings.png" alt="Snipium's Settings on the Shortcuts page, with a key for each kind of capture"></td>
<td width="38%"><img src="docs/screenshots/tray-menu.png" alt="The tray menu with each kind of capture and its shortcut, Open image, Recent captures, Settings and Quit"></td>
</tr>
</table>

## Building from source

Needs the [.NET 10 SDK](https://dotnet.microsoft.com/download) and PowerShell 7 (`pwsh`), which
fetches the AI models; they are not kept in git.

```sh
pwsh tools/fetch-models.ps1
dotnet build Snipium.slnx
dotnet test tests/Snipium.Tests
dotnet run --project src/Snipium.App
```

`tools/fetch-models.ps1` downloads each model from its project's own repository, pinned to a
commit, and checks it against a SHA-256 before it is used.

### How it is put together

```
src/Snipium.Core/              settings, hotkeys, history, file names, images; no UI and no OS calls
src/Snipium.Ai/                the on-device models: faces, text, erasing, backgrounds
src/Snipium.Platform.Windows/  capture, hotkeys and Print Screen on Windows
src/Snipium.Platform.MacOS/    capture, hotkeys and permissions on macOS
src/Snipium.Platform.Linux/    capture and hotkeys on X11 and Wayland (portals)
src/Snipium.App/               the Avalonia tray, overlay, preview, editor and settings
tests/Snipium.Tests/           the tests; they run on Windows, macOS and Linux
tools/Snipium.UiCheck/         drives the real windows headlessly and checks what they show
tools/Snipium.Screenshots/     draws this page's screenshots, over a made-up desktop
tools/icon/                    draws the icons
```

### How releases are checked

Every push builds and tests on Windows, macOS and Linux. Before a release, the UI check opens
the real tray menu, overlay, preview, editor and settings windows headlessly, clicks through them
and checks what they show. Every package, on all six platforms, then
runs its own self-check from the finished installer before it is published: it loads the AI
models and runs text recognition and face detection on a picture it draws itself.

### Where settings live

`%APPDATA%\Snipium` on Windows, `~/.config/Snipium` on macOS and Linux. It holds `settings.json`,
the capture history and logs. Captures themselves go to Downloads unless you choose a folder.

## Third-party components

| Package | Licence | Used for |
| --- | --- | --- |
| [Avalonia](https://avaloniaui.net/) | MIT | the windows and controls, on every platform |
| [SkiaSharp](https://github.com/mono/SkiaSharp) | MIT | drawing and pictures |
| [ONNX Runtime](https://onnxruntime.ai/) | MIT | running the AI models |
| [RapidOcrNet](https://github.com/BobLd/RapidOcrNet) with [PaddleOCR](https://github.com/PaddlePaddle/PaddleOCR) models | Apache 2.0 | reading text |
| [YuNet](https://github.com/opencv/opencv_zoo/tree/main/models/face_detection_yunet) | MIT | finding faces |
| [LaMa](https://github.com/advimman/lama), ONNX export by [Carve](https://huggingface.co/Carve/LaMa-ONNX) | Apache 2.0 | the object eraser |
| [BiRefNet](https://github.com/ZhengPeng7/BiRefNet) lite, ONNX export by [onnx-community](https://huggingface.co/onnx-community/BiRefNet_lite-ONNX) | MIT | removing backgrounds |
| [CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet) | MIT | view models |
| [FluentIcons.Avalonia](https://github.com/davidxuang/FluentIcons) | MIT | icons |
| [Velopack](https://velopack.io/) | MIT | installers and updates |
| ["nikonf4.aif"](https://freesound.org/people/Heigh-hoo/sounds/16071/) by Heigh-hoo on Freesound | CC0 | the shutter sound (cleaned up and trimmed, see [assets/sounds](assets/sounds/README.md)) |

## License

MIT. See [LICENSE](LICENSE).
