# Sounds

## shutter.wav

The capture sound: one press of a Nikon F4 (the shutter, then the motor winding on).

- **Source:** "nikonf4.aif" by Heigh-hoo on Freesound,
  <https://freesound.org/people/Heigh-hoo/sounds/16071/>
- **Licence:** [CC0 1.0](https://creativecommons.org/publicdomain/zero/1.0/) (public domain). No
  credit is required; it's given here anyway.
- **Changes:** the press at 2.3 s was cut out (367 ms). Rumble below 60 Hz was filtered off and
  the background hiss lowered by about 22 dB with spectral gating, using a noise profile taken
  from the quiet gaps between presses. It has a 2 ms fade-in and a 40 ms fade-out, peaks at 70% of
  full scale, and is saved as 16-bit mono 44.1 kHz PCM.

Snipium embeds this file (see `src/Snipium.Core/Platform/ShutterSound.cs`) and plays the same
sound on Windows, macOS and Linux.
