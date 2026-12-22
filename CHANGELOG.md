# Changelog

## 1.2.1

- Needs s&box 26.12.17 or later (tested on 26.12.18), which moved a type `import_material` uses, so earlier versions of Level Tools don't compile there. **When you update, change `Borealis.Source2` to `Borealis.Shaders` in your `.sbproj`'s `AssemblyReferences` and restart the editor:** it reads that list only when it starts.

## 1.2.0

- Supports s&box 26.12.15 and later (tested on 26.12.15a). 26.12.11 removed libraries, so Level Tools is now a source drop-in: copy `Editor/` into your game as `Editor/leveltools` (see the README's Install section), and it compiles into the game's editor assembly. The Library Manager route is gone.
- `player_drive`, `player_fits` and `player_press` name `Sandbox.Input`, so the code compiles inside a game whose editor code has `global using Editor;`.
- `terrain_set_hole` cuts or fills along a polyline of points in one step.
- `player_drive` reports an `Outcome`: arrived, stuck, or out of time.
- README: on big terrains, make terrain writes one call at a time.
- `player_press`: the check behind `Refused` matches the engine's again: the reach scales with the player, and the wider passes stop where the ray hit a solid.
- `player_drive` says that the engine now also stops look and lets go of a press while it drives.
- Terrain material edits no longer force a collider rebuild; the engine does it when the surfaces change.
- `scenecompile_run` lists the "Terrain collision" stage.
- The sbox.game package `arenula.leveltools` is a library, a project type 26.12.11 removed; use the source drop-in instead.
- New: `scripts/build-zip.ps1` builds `level-tools-<version>-editor.zip` for releases.

## 1.1.1

- Engine alignment for 26.12.08a.
