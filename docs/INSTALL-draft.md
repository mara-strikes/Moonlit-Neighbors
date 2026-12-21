# Installing Moonlit Neighbors (draft)

Draft for the README install section. Written against the toolchain
this repo actually uses: tModLoader v2026.10.3.1, Terraria 1.4.4.9,
.NET 8. Lift into README.md on the voice pass; until then this file
is the working copy.

## For players

You need Terraria on Steam and tModLoader. That is the whole list.

1. Install Terraria from Steam if you have not already.
2. Install [tModLoader](https://store.steampowered.com/app/1281930/tModLoader/)
   from Steam. It is free for Terraria owners and shows up as its
   own entry in your library.
3. Launch tModLoader once so it creates its folders.
4. Get the mod file, `MoonlitNeighbors.tmod`, from the release page
   (or the in-game Mod Browser, once the mod is on the Workshop).
5. Put the file in the tModLoader Mods folder:
   - Windows: `Documents\My Games\Terraria\tModLoader\Mods`
   - Linux: `~/.local/share/Terraria/tModLoader/Mods`
   - macOS: `~/Library/Application Support/Terraria/tModLoader/Mods`
6. In tModLoader, open Mods from the main menu, find Moonlit
   Neighbors in the list, and enable it. Reload when it asks.
7. Start a world. The mod is on from the first night. If you want a
   quiet first run, pick the Cozy Builder preset in the mod config
   before you start building.

No dependencies. Nothing else to install, no load order to manage.
Removing the mod is the same path in reverse: disable it in the
Mods menu, and delete the file if you want it gone.

Multiplayer: everyone in the session needs the mod enabled, and
the server decides the world level settings. Personal pressure
sliders stay per player.

## For developers

The repo carries no project file of its own. tModLoader generates
what it needs, and the mod builds inside the tModLoader toolchain.
Internal mod name: `MoonlitNeighbors`.

### The in-game route (what the repo README describes)

1. Clone the repo:

   ```
   git clone https://github.com/mara-strikes/Moonlit-Neighbors.git
   ```

2. Install tModLoader from Steam (v2026.10.3.1, matching Terraria
   1.4.4.9).
3. Launch tModLoader, go to Workshop, then Develop Mods, and open
   the cloned folder there.
4. Build from inside tModLoader. It compiles the mod and drops the
   packaged `.tmod` into the Mods folder, ready to enable.

### The headless route (how the release build is cut)

The packaged build is produced without the game client, using the
.NET SDK and a tModLoader install side by side:

1. Install the .NET 8 SDK (the release build used SDK 8.0.428).
2. Clone the repo, and download tModLoader v2026.10.3.1 from its
   [releases page](https://github.com/tModLoader/tModLoader/releases).
   Unpack it next to the checkout.
3. The mod project imports `tMLMod.targets` from the tModLoader
   folder. On the build rig the checkout's `MoonlitNeighbors.csproj`
   is a thin file that points that import at the unpacked
   tModLoader install and sets the assembly name to
   `MoonlitNeighbors`; recreate the same shape if your layout
   differs.
4. Build in Release. The rig build produces
   `MoonlitNeighbors.dll` under `bin/Release/net8.0` and then
   packages the `.tmod` with tModLoader's packager. A clean build
   reports 0 errors and 0 warnings; anything else is not a release
   candidate.
5. Record the commit SHA the package was cut from. The version in
   `build.txt` is SemVer (0.1.0; see SHIPPING.md §8) and is the
   version the package carries.

### Checks

Before calling a build good, the repo's own static checks should
pass. They live in the repo:

```
python3 tools/check_csharp_structure.py
python3 tools/check_format.py
python3 tools/check_localization.py
```

The same checks run in CI on every push (`.github/workflows/
static-checks.yml`). The full release criteria, including the human
playtest gate that no build can substitute for, are in
[SHIPPING.md](../SHIPPING.md).
