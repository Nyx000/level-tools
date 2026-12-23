# Changelog

## 1.4.0

**Mesh**

- New `mesh_boolean`: cut one mesh with another (`Subtract`), join two (`Union`) or keep only where they overlap (`Intersect`). It opens a doorway, window or arch in a wall that already exists. A cutter flush with the wall works, which leaves holes with the engine's own operation; the cut takes the wall's material and texture layout; and it is one undo step. It refuses what would leave a mesh with holes, such as most balls and a join of two flush sides.

## 1.3.0

Installing needs no assembly references any more. If you added `Borealis.Slang` and `Borealis.Shaders` to your project for Level Tools, you can take them out.

**Mesh**

- `mesh_bevel_edges`, `mesh_extrude_faces` and `mesh_remove_faces` take a side in place of an index list: `facing` (up, down, +x, -x, +y, -y, all, or a direction) and `inside` (a box). "Bevel the top edges" is one call. They return what they worked on as `Picked`; a side that matches nothing is refused with the directions the mesh has.
- `mesh_get_info`: `facing` lists what those tools would pick, `inside` alone everything in the box, open and flat edges too, and `PickedTotals` counts it past `limit`. `space` World gives world positions, and `summary` gives one row per mesh in a group.
- `mesh_quad_slice_faces` returns `Cells`: each new face's source, row, column and centre.
- `mesh_set_texture_params`: `fit` lays the texture out as the editor's face tool does, with `repeat` to tile it; `from` and `fromId` carry it on from another face, on another mesh too, so planks run round a corner unbroken. With no faces given, those looking directly away are left as they are and counted in `Skipped`.

**Import**

- `import_material`: an image changed under its own name shows at once, without restarting the editor. New `compress`, `maxSize` and `mips` set how images are compiled (for every material using them). It refuses to overwrite a material with unsaved edits, and gives the compiler's reason when it can't use a shader.
- `import_model`: a `lods` entry can be a share of the triangles, such as `0.5@15`, and the engine makes the lighter mesh. The description of its switch numbers was wrong: a lighter mesh takes over about 33 units away per point (1920 wide, field of view 60), four times further than it said. New `collisionHulls`, `collisionCorners` and `collisionSimplify`. It returns `Bounds`, `PhysicsBounds`, `LodTriangles` and `CollisionCorners`.

**Navmesh**

- `navmesh_set_agent` also sets what the navmesh is built from: `generateLinks`, `excludeTags`, `includeTags`, `bounds` and `deferGeneration`. It rebuilds the navmesh over the next frames, after an undo or redo too, unless it is off or its generation is deferred. It refuses what the engine would quietly cut down: a step above the height, a jump too wide for the radius, generated links above radius 166.
- `navmesh_get_status` says which links the navmesh generated, where each link's ends meet it, and whether the bounds are custom.
- `navmesh_create_link` warns about a drop that stock NPCs refuse or get stuck on: one that starts on a slope or inside something, is blocked before or past the edge, has nowhere to land, or comes down against a sill. A two-way drop is checked from its higher end.
- `navmesh_query_path` returns `StartOffset` and `EndOffset`, how far the path's ends are from the points given, and `Warnings` when one was moved further than the edge of the ground explains, or to another level.
- Deprecated, still working in 1.3 and removed in a later release: `navmesh_create_agent` (use `add_component` with type `NavMeshAgent`, or `create_game_object` with that component; its `MaxSpeed` is the tool's `speed`) and `navmesh_set_defer_generation` (use `navmesh_set_agent` with `deferGeneration`).

**Everything else**

- `terrain_blend_materials` takes `heightBlend` and `blendSharpness`, how materials meet over the whole terrain; `terrain_get_info` returns both. With height blend on, the default, a soft-edged patch shows smaller than its brush.
- `trace_box_cast`: a box resting on a floor or against a wall starts clear, and one in the air over terrain no longer reports `StartedSolid`.
- Trace tools refuse an `ignoreId` that isn't in the traced scene. One from another open scene was accepted and nothing was ignored.
- `prefab_apply`, and `prefab_create` writing an instance back, refuse when a prefab would end up holding itself. The engine skips that write with only a console warning, and the tool reported success.
- `prefab_apply` on an instance added inside another instance adds it to the prefab of the one it is in. It rewrote the added one's own prefab file instead.
- `prefab_get_overrides` lists `RemovedObjects` and `RemovedComponents`; `prefab_apply` and `prefab_revert` return them too.
- `player_drive` and `player_press` called right after `play_start` give the player up to 2 s to appear.
- `scenecompile_run`: a dry run on an s&box version it can't read the scene from says so. It could report 0 meshes.
- `project_get_collision` and `project_set_collision_rule`: the results for two tags follow a default written with capitals, as physics does, and `Before` too.
- README: a section on jobs the editor's own tools already do, and a recipe for baking a mask from a shader graph.
- Clearer descriptions for `terrain_create`, `terrain_set_height`, `terrain_paint_material`, `terrain_add_material`, `mesh_bevel_edges`, `mesh_set_vertex_color`, `prefab_get_instances`, `scenecompile_run` and `scenecompile_set_static`.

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
