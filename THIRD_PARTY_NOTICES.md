# Third-party notices

This repository contains only project source and scripts. It does not include
game files, BepInEx binaries, or any other third-party binaries.

When you assemble a distributable package, the following components may be
included and their licenses/notices must be preserved:

## Overcooked / Overcooked!

- Copyright Ghost Town Games / Team17.
- This project is unofficial and is not affiliated with or endorsed by the
  game's developers or publishers.
- No game assets or executable files are included in this repository. Users
  must own a legitimate copy of the game.

## BepInEx 5.4.23.6 (x86)

- License: LGPL-2.1 (see the BepInEx repository for the exact license and
  notices).
- Homepage: <https://github.com/BepInEx/BepInEx>
- BepInEx distributions also bundle HarmonyX, MonoMod, Mono.Cecil and related
  libraries; retain their upstream license files when redistributing a
  packaged build.

## ws (Node.js WebSocket library)

- License: MIT.
- Homepage: <https://github.com/websockets/ws>
- Used by `relay/relay.js`; install it through `npm install` (not vendored here).

## .NET Framework

- The bridge and plugin build scripts use the C# compiler that ships with
  .NET Framework 4.x on Windows. The .NET Framework itself is not included.
