# Releasing Moonlit Neighbors

Prepared by the releases lane, 2026-12-21. NOT yet adopted.
Moonlit versions are **SemVer** (currently 0.1.0 in build.txt), not the
fleet CalVer default: the tModLoader ecosystem (in-game mod browser,
Steam Workshop) expects SemVer, and that ecosystem rule wins here.

## Flow

1. Finish the milestone's fix list. Rule learned 2026-12-21 the hard way:
   **no merge without a native rig compile.** PR #271 merged on a partial
   handback and broke main for every later head until #276 restored it.
2. Native compile on the tModLoader rig (z820 `/root/hysteria-rig`
   preferred, z270 original as fallback):
   sync source into `save/ModSources/MoonlitNeighbors/`, then
   `dotnet tModLoader.dll -server -tmlsavedirectory save -build <path>`
   with `LD_LIBRARY_PATH=tml/Libraries/Native/Linux`.
   Bar: 0 errors, package produced.
3. Bump `version` in build.txt (SemVer). Tag the exact built commit:
   `git tag v0.1.0 && git push origin v0.1.0` (tag push is a human step
   until the release workflow exists).
4. Create the GitHub release as a **draft** with the built
   `MoonlitNeighbors.tmod` attached and notes from the commit log since
   the previous tag. A human reviews and publishes.
5. Distribute through the tModLoader in-game browser / Workshop per
   tModLoader norms; the GitHub release is the canonical archive copy.

## Current state (2026-12-21)

- Version 0.1.0, never formally released. One untagged draft release
  (the RC1 draft) exists on GitHub.
- Main compiles again as of #276 (Cinder's #271 correction).
- Gameplay validation is still owed for the release bar; a compile-green
  build is necessary, not sufficient. Do not package static-green C#.
