# Changelog

## 1.3.0 (unreleased)

- `navmesh_create_agent` is deprecated and will be removed in a later release: use `add_component` with type `NavMeshAgent` on an existing object, or `create_game_object` with that component for a new one (its `MaxSpeed` is the tool's `speed`). It still works in 1.3.
- README: a section on jobs the editor's own tools already do (a Hammer map, a shot from a set viewpoint, screenshot alpha, colliders on spawned models, selection).
- Descriptions: `terrain_create` says a timeout on a big terrain may still have made it; `terrain_set_height` gives the falloff band a bank of a given angle needs; `terrain_paint_material` how to base-coat a whole terrain; `mesh_bevel_edges` how to get a true mitre round a recess; `mesh_set_vertex_color` that colour can't lighten a material; the mesh toolset points Hammer maps to the hammer tools. Mesh edits that return indices name a tool that takes them.
- Trace tools refuse an `ignoreId` that isn't in the traced scene. One from another open scene was accepted and nothing was ignored.
- `prefab_apply`, and `prefab_create` writing an instance back, refuse when a prefab would end up holding itself. The engine skips that write with only a console warning, and the tool reported success.
- `prefab_get_overrides` lists `RemovedObjects` and `RemovedComponents`; `prefab_apply` and `prefab_revert` return them too.
- `navmesh_query_path` returns `StartOffset` and `EndOffset`, how far the path's ends are from the points given, and `Warnings` when one was moved further than the edge of the ground explains, or to another level.
- `navmesh_set_agent` rebuilds the navmesh over the next frames, after an undo or redo too, unless it is off or its generation is deferred. `navmesh_generate` still waits for it.
- `player_drive` and `player_press` called right after `play_start` give the player up to 2 s to appear.
- `project_get_collision` and `project_set_collision_rule`: the results for two tags follow a default written with capitals, as physics does.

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
- The Level Tools package on sbox.game is a library, a project type 26.12.11 removed; use the source drop-in instead.
- New: `scripts/build-zip.ps1` builds `level-tools-<version>-editor.zip` for releases.

## 1.1.1

- Engine alignment for 26.12.08a.
