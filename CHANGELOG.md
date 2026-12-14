# Changelog

## 1.2.0

- Supports s&box 26.12.11. That release removed libraries, so Level Tools is now a source drop-in: copy `Editor/` into your game as `Editor/leveltools` (see the README's Install section), and it compiles into the game's editor assembly. The Library Manager route is gone.
- `player_drive`, `player_fits` and `player_press` name `Sandbox.Input`, so the code compiles inside a game whose editor code has `global using Editor;`.
- `terrain_set_hole` cuts or fills along a polyline of points in one step.
- `player_drive` reports an `Outcome`: arrived, stuck, or out of time.
- README: on big terrains, make terrain writes one call at a time.
- New: `scripts/build-zip.ps1` builds `level-tools-<version>-editor.zip` for releases.

## 1.1.1

- Engine alignment for 26.12.08a.
