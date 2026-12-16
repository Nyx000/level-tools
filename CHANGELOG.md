# Changelog

## 1.3.0 (unreleased)

- `navmesh_create_agent` is deprecated and will be removed in a later release: use `add_component` with type `NavMeshAgent` on an existing object, or `create_game_object` with that component for a new one (its `MaxSpeed` is the tool's `speed`). It still works in 1.3.
- README: a section on jobs the editor's own tools already do (a Hammer map, a shot from a set viewpoint, screenshot alpha, colliders on spawned models, selection).
- Descriptions: `terrain_create` says a timeout on a big terrain may still have made it; `terrain_set_height` gives the falloff band a bank of a given angle needs; `terrain_paint_material` how to base-coat a whole terrain; `mesh_bevel_edges` how to get a true mitre round a recess; `mesh_set_vertex_color` that colour can't lighten a material; the mesh toolset points Hammer maps to the hammer tools. Mesh edits that return indices name a tool that takes them.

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
