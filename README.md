# Level Tools

Level Tools is an s&box editor add-on that adds 81 tools to the editor's built-in MCP server, so an AI agent connected to the editor can build levels with the engine's own systems: native Terrain, editable `MeshComponent` geometry, the navmesh, prefabs and their overrides, filtered physics traces, static flags and the scene compiler, the project's collision rules with the object tags they act on, checks with the player's own body, movement and input, and materials and models imported from files. It is made for precise edits a person asks for (raise this hill, bevel that edge, make this a prefab and apply the change to every copy), not for procedural content generation.

## Why not just `run_csharp`?

The editor's own MCP server already lets an agent run arbitrary C# with `run_csharp`, which can reach every one of these systems. Level Tools exists because that route has three gaps:

- **Undo.** Scene edits go through the editor's undo system, so the person working with the agent can step back through each change with Ctrl+Z. Code run through `run_csharp` creates no undo steps. The tools that can't be undone, such as those that write files (a prefab, a heightmap, the collision config), say so in their description and in the Undo column below, and the file writers say what they replaced.
- **Validation.** Inputs are checked before anything changes: vectors that don't parse, NaN and infinite numbers, paths that escape the project, sizes of zero, tags with spaces, a prefab break on a nested instance. Each refusal says what to do instead, which an agent can act on.
- **Discoverable schemas.** Every tool has a typed signature and a description, so an agent finds the right tool with `search_tools` and `describe_toolset` instead of guessing engine APIs.

## Install

Level Tools is source code you drop into your game project. It compiles into the game's editor assembly, and its tools register with the editor's built-in MCP server. It needs s&box 26.12.17 or later and a game project (a `.sbproj` whose `Type` is `game`). The Library Manager route is gone: 26.12.11 removed libraries.

1. Download `level-tools-<version>-editor.zip` from the [releases page](https://github.com/Nyx000/level-tools/releases), or clone this repository.
2. Copy the zip's `Editor` folder (or the clone's `Editor` folder) to `<your game>/Editor/leveltools`, so that `<your game>/Editor/leveltools/TerrainTools.cs` exists.
3. Restart the editor, or let it recompile. MCP must be on in Project Settings > AI > Enable MCP Communication (it is by default). Check it loaded: `list_toolsets` should show the `terrain`, `mesh`, `navmesh`, `prefab`, `trace`, `scenecompile`, `project`, `player` and `import` toolsets. An agent reaches the tools through `search_tools`, `describe_toolset` and `call_tool`.

### Keeping it updated

Level Tools before 1.3 asked for the Borealis names (`Borealis.Slang` with `Borealis.Shaders` or `Borealis.Source2`) in your `.sbproj`'s `AssemblyReferences`. It no longer uses them: take them out, unless your own code does.

To update a copy, delete `Editor/leveltools` and copy the new `Editor` folder in its place, so files Level Tools has removed don't stay behind. To follow the repository instead, clone it and link the folder rather than copying it, then `git pull` to update. From the game's root, in a Windows command prompt:

```
mklink /J Editor\leveltools <path to the clone>\Editor
```

or `ln -s <path to the clone>/Editor Editor/leveltools` on macOS and Linux. Add `Editor/leveltools` to your game's `.gitignore` if the link or copy shouldn't be committed.

## Tested engine build

**26.12.18**. Each engine release can change the APIs these tools use. If an update breaks the compile, the game's whole editor assembly stops hotloading until Level Tools is updated or `Editor/leveltools` is removed, so check this line before updating the engine on a project you care about.

## Tools

Coordinates follow s&box: units are inches, +Z is up, and vectors are written `"x,y,z"`. Objects are identified by the GUIDs that `scene_tree` and `find_game_objects` return.

### Terrain

| Tool | What it does | Undo |
|---|---|---|
| `terrain_add_material` | Add a terrain material (.tmat) to a terrain's material list; one without textures is refused, one without a height image warned about. | yes |
| `terrain_blend_materials` | Set a two-material blend over a circle or along a stroke: a base material, an overlay material and how much of the overlay shows, fading out at the rim unless asked for a hard edge; a polyline of points in one step. Also turns the terrain's height blend on or off and sets its sharpness. | yes |
| `terrain_clear_clutter` | Remove every object a ClutterComponent has scattered. | no |
| `terrain_create` | Create a game object with a flat Terrain whose data is embedded in the scene, as adding a Terrain in the editor does, flat at a base height. | yes |
| `terrain_erode` | Hydraulic erosion over the whole heightmap or a soft-edged circle of it: simulated water droplets carve channels and deposit sediment downhill (Hans Theobald Beyer's particle method); returns the world Bounds it could change. | yes |
| `terrain_export_heightmap` | Write the heightmap to a file in the project, replacing any file already there - this cannot be undone. | no (writes a file) |
| `terrain_get_height` | The terrain height at a world position, read between the four texel centres round it (a trace down agrees except on twisted squares and in the outer half texel), and whether it is a hole. | read only |
| `terrain_get_height_region` | Sample a square grid of terrain heights centred on a position, with the lowest, highest and average; null off the terrain and in holes; BaseZ, the world z those heights are above. | read only |
| `terrain_get_info` | A terrain's size, maximum height, resolution, clipmap settings, the range of heights it holds, how its materials blend, and those materials with the index each one paints with. | read only |
| `terrain_get_material_at` | The materials at a world position: the base and overlay material with their indices, the blend between them (0 all base, 1 all overlay), which one dominates, and whether the spot is a hole. | read only |
| `terrain_import_heightmap` | Replace the whole heightmap from a file in the project; warns when the source is 8-bit. | yes |
| `terrain_noise` | Fill the heightmap with fractal Perlin noise, all of it or a soft-edged circle; returns the world Bounds it could change. | yes |
| `terrain_paint_material` | Paint one material over a circle or along a stroke, fading out at the rim or hard-edged, or only where the ground is steep enough or level enough, or high or low enough (heights above the terrain's base); a polyline of points in one step; a .tmat not yet listed is added in the same undo. | yes |
| `terrain_regenerate_clutter` | Regenerate the objects a ClutterComponent scatters; what a .clutter holds, and that disabling the component erases its scatter. | no |
| `terrain_remove_material` | Remove a material from a terrain's list; texels painted with later materials are renumbered so they still show them, and traces report the new list's surfaces. | yes |
| `terrain_set_height` | Sculpt a circle of the heightmap, or a stroke along a line for stream beds, roads and trenches, meeting the ground with no crease; a level pad with a soft edge, or a bed that falls along its length; a polyline of points with a height at each, joints as deep as the legs; returns the world Bounds it could change. | yes |
| `terrain_set_hole` | Cut a hole through the terrain over a circle, or along a stroke, or fill one back in; a polyline of points in one step; returns its centre, radius and box and, on request, the rim of the whole hole as surface points, counter-clockwise. | yes |
| `terrain_stamp` | Press a landform into the heightmap: a Gaussian Hill, a Crater with a rim, a flat-topped Mesa or Plateau, or a Ridge or Valley line turned by angle, each meeting the ground with no step; Set keeps the ground at the rim, tops reach the height, Crater and Valley dips the terrain's floor; returns the world Bounds it could change. | yes |

On a 4096 to 8192 terrain every terrain write stages an upload of the whole map, and a few dozen in one `call_tools` batch have run the editor out of memory. Call them one at a time there.

### Mesh

| Tool | What it does | Undo |
|---|---|---|
| `mesh_add_face` | Add a face through existing vertices, such as to close a hole left by mesh_remove_faces. | yes |
| `mesh_bevel_edges` | Round off edges, given by index or as the rim of a side (`facing`, `inside`): replace each with a band of faces cut distance back into its neighbours, the texture wrapped round it. | yes |
| `mesh_bevel_vertices` | Cut corners off: replace each vertex with a small face whose corners sit distance along each edge that met there, textured from its neighbours; returns the corner faces. | yes |
| `mesh_boolean` | Cut one mesh with another, join two into one, or keep only their overlap, as the editor's Boolean Tool does: open a doorway, window or arch in a wall that is already there, flush sides included. The cut takes the wall's material; a result with holes is refused. | yes |
| `mesh_bridge_edges` | Join two open edges with a new face, or several pairs in one step, on one mesh or across two (the second is merged in, as the editor's bridge tool does); new faces are textured from their neighbours. | yes |
| `mesh_clip_faces` | Cut faces along a plane in the object's local space, splitting every face it crosses; returns the edges along the cut. | yes |
| `mesh_connect_vertices` | Split a face by adding an edge between two of its vertices. | yes |
| `mesh_create` | Create a game object with a MeshComponent from your own points and faces, for mouldings, sills and roofs no primitive makes; refuses bad indices, repeated points, faces wound against their neighbours and edges on more than two faces before anything is made, and reports open edges and their indices. | yes |
| `mesh_create_arch` | Create a game object with a closed arch MeshComponent: a half-ellipse band of the given thickness standing on the xy plane, open underneath, running through along y. | yes |
| `mesh_create_block` | Create a game object with a box-shaped MeshComponent centred on position, set up as the editor's block tool does (static, mesh collision, textures aligned to the grid), textures starting at the world origin so neighbours line up. Every `mesh_create_*` also takes `collision` (None for decoration), `color` and `textureOffset`, and the descriptions of block, plane, wedge and cylinder give the face and edge order they make (arch, sphere, stairs and doorway: faces). The description also says how to stand one on terrain. | yes |
| `mesh_create_cylinder` | Create a game object with a capped cylinder MeshComponent standing along z and centred on position. | yes |
| `mesh_create_doorway` | Create a game object with a closed wall MeshComponent centred on position with a doorway through it along x, flat-topped or arched; returns the opening's world box and the faces lining it. | yes |
| `mesh_create_plane` | Create a game object with a single flat, upward-facing, one-sided quad MeshComponent centred on position. | yes |
| `mesh_create_sphere` | Create a game object with a closed sphere or ellipsoid MeshComponent centred on position. | yes |
| `mesh_create_stairs` | Create a game object with a staircase MeshComponent centred on position, climbing toward +x, as the editor's Stairs tool makes it (open underneath); returns the step height and the world points at its foot and top. | yes |
| `mesh_create_wedge` | Create a game object with a wedge MeshComponent centred on position: a triangular prism with a flat base and a ridge along y at the top, like a roof. | yes |
| `mesh_dissolve_edges` | Remove edges and merge the faces either side of each into one; vertices left in a straight line are removed too. | yes |
| `mesh_extend_edges` | Grow new faces out of open edges, each extended amount units outward in the plane of its face - to widen a floor or continue a wall - its texture continued. | yes |
| `mesh_extrude_faces` | Extrude faces, given by index or by side (`facing`, `inside`): move them out and join them to where they were with new side faces. | yes |
| `mesh_flip_faces` | Turn every face of the mesh inside out, reversing its normals - for a mesh that renders inside out or that should be seen from inside, like a room. | yes |
| `mesh_get_info` | A mesh's faces, edges and vertices with the indices the other mesh tools take, each face's texture projection and each vertex's paint, plus its collision type, smoothing angle and bounds, in local or world space; `facing` and `inside` list one side or what is in a box, with totals, `include` picks which kinds to list, `offset` pages a large mesh, and `summary` gives one row per mesh in a group. | read only |
| `mesh_quad_slice_faces` | Slice faces into a grid of cutsX by cutsY extra cuts, measured along each face's own corners; returns each new face's row, column and centre. | yes |
| `mesh_remove_faces` | Delete faces, given by index or by side (`facing`, `inside`), leaving a hole with open edges; returns the hole's rim edges. | yes |
| `mesh_scale_mesh` | Scale the mesh's vertices about the object's origin, changing its geometry rather than the object's transform (set_game_object does that); the texture stretches with it. | yes |
| `mesh_set_face_material` | Paint faces with a material, recomputing their texture coordinates as the editor's material tool does; `along` lays the grain along one of the object's axes. | yes |
| `mesh_set_texture_params` | Change how a texture is projected onto faces: the U and V axes it runs along (world space, or along one of the object's axes), its offset in texels and its scale in units per texel; or `fit` it to each face, or carry it on `from` another face round a corner, on another mesh too; returns the id, how many faces changed and how many `from` skipped. | yes |
| `mesh_set_vertex_blend` | Set the blend weights of vertices, on every face corner that uses them - what the editor's vertex paint tool writes in Blend mode for materials that blend several layers. | yes |
| `mesh_set_vertex_color` | Set the vertex colour of vertices, on every face corner that uses them. | yes |
| `mesh_set_vertex_position` | Move one or several vertices to new positions in the object's local space; the faces using them follow. Several return only a count. Warns of faces the move bent. | yes |
| `mesh_split_edges` | Cut the mesh open along edges: each edge becomes two open edges with vertices of their own, so the faces either side are no longer joined there. | yes |
| `mesh_thicken_faces` | Give faces thickness: copies them amount units back along their normals and joins the copy to the original with side faces - a plane becomes a slab. | yes |

### Navmesh

| Tool | What it does | Undo |
|---|---|---|
| `navmesh_create_agent` | Deprecated, removed in a later release: use `add_component` with type `NavMeshAgent` on an existing object, or `create_game_object` with that component for a new one. Adds a NavMeshAgent to an existing game object when id is given, otherwise to a new one. | yes |
| `navmesh_create_area` | Create a game object with a NavMeshArea - a box volume that blocks the navmesh (the default) or marks it with an area definition. A blocker removes exactly its box; an optional margin keeps agents a wall's distance from it. | yes |
| `navmesh_create_link` | Create a game object with a NavMeshLink - an off-mesh connection such as a jump, drop or ladder between two points near the navmesh; warns about an end that won't connect to it, and about a drop stock NPCs can't take. | yes |
| `navmesh_generate` | Build the active scene's whole navmesh from its static and keyframed colliders, leaving out bodies tagged `nonav` by default, and wait for it to finish. | no |
| `navmesh_generate_tile` | Queue navmesh tiles for rebuilding over the next frames - the tile at a position, or every tile overlapping a box. | no |
| `navmesh_get_status` | The navigation state of the active scene - whether the navmesh is on, generating or dirty, deferred generation, its agent and generated-link settings and bounds, and the NavMeshAgent, NavMeshArea and NavMeshLink counts, disabled components included, and the body tags generation leaves out or keeps; lists the agents, and the links with their type, ends, whether each end is on the navmesh and whether the navmesh generated it. | read only |
| `navmesh_query_path` | Find a path across the active scene's navmesh between two points, as an agent would walk it, with how far its ends are from the points given and a warning when one landed elsewhere. | read only |
| `navmesh_sample_grid` | Where the active scene's navmesh is, sampled on an evenly spaced grid: the navmesh's height at each point, or null where there is none. | read only |
| `navmesh_set_agent` | Set the agent the active scene's navmesh is built for (height, radius, step, slope, drops and jumps) and what it is built from (generated links, body tags to leave out or keep, bounds, deferred generation); returns them before and after. The navmesh rebuilds itself over the next frames; `navmesh_generate` waits for it. | yes |
| `navmesh_set_defer_generation` | Deprecated, removed in a later release: use `navmesh_set_agent` with `deferGeneration`. Turn deferred navmesh generation on or off for the active scene. | yes |
| `navmesh_unload_tile` | Remove navmesh tiles - the tile at a position, or every tile overlapping a box - to free memory in open worlds. | no |

### Prefab

| Tool | What it does | Undo |
|---|---|---|
| `prefab_apply` | Write an instance's overrides back into its prefab file, so every instance picks them up, or add an object or instance to the prefab it was added to; refused when that would put the prefab inside itself. | no (writes the prefab file) |
| `prefab_break` | Unlink a prefab instance so it becomes ordinary game objects; prefabs nested inside it stay linked. | yes |
| `prefab_create` | Save a game object and its children as a new prefab file with its .meta, and turn the object into an instance of it; returns once the prefab can be placed. Overwrites only when no instance would be left unlinked. | scene yes, file no |
| `prefab_get_instances` | List the prefab instances in the open scene. An instance that is part of another's prefab isn't counted; one added inside an instance in the scene is. | read only |
| `prefab_get_overrides` | Show how a prefab instance differs from its prefab: the properties overridden on each object and component, and the objects and components added to the instance or removed from it. | read only |
| `prefab_revert` | Throw away an instance's overrides on this object and everything under it, so it matches its prefab again. | yes |

### Trace

| Tool | What it does | Undo |
|---|---|---|
| `trace_box_cast` | Sweep a box from one point to another and report the first thing it touches - checks whether a footprint fits before placing something - with where it stopped and a point it touched. | read only |
| `trace_multi_ray` | Trace up to 256 rays with the same filters in one call; Results keep the input order. | read only |
| `trace_ray` | Trace a ray through the open scene's physics and report the first thing it hits, with tag, object and trigger filters. Traces see colliders only. | read only |
| `trace_sample_grid` | Sample ground height on an evenly spaced grid by tracing straight down - for finding flat spots to place things or reading the shape of the ground; optionally the object hit at each point. | read only |
| `trace_sphere_cast` | Sweep a sphere from one point to another and report the first thing it touches - checks whether something of that size fits along a path - with where it stopped and the point it touched. | read only |

### Scene compile

| Tool | What it does | Undo |
|---|---|---|
| `scenecompile_run` | Run the editor's Compile Scene on the saved scene, all stages or the named ones, and wait for it; `dryRun` reports whether it is current, what would run, and what is skipped with the engine's reason. | no (writes compiled files) |
| `scenecompile_set_static` | Mark objects and everything under them as static, or clear it; whatever has to move is refused by name with everything under it. | yes |

### Project

| Tool | What it does | Undo |
|---|---|---|
| `project_get_collision` | Read the project's collision rules: each tag's default result, every tag pair's explicit result, and what two tags come to for traces and for bodies. | read only |
| `project_set_collision_rule` | Set a collision rule and save it to ProjectSettings/Collision.config immediately. | no (returns the old value) |
| `project_set_tags` | Add and remove a game object's own tags, which collision rules and trace filters act on; on a prefab instance the change is an override. | yes |

### Player

| Tool | What it does | Undo |
|---|---|---|
| `player_drive` | In play, drive the game's own PlayerController along a route at walk or run speed and report whether it arrives, sticks or runs out of time and what stopped it, and its path when asked; its controls, position, angles and velocity are put back. | no (play mode) |
| `player_fits` | Whether the player's body fits at a spot or along a line on flat ground, standing or ducked, over one step, and what stops it; with no position, only the player's size, step height, walkable slope, speeds and tags. | read only |
| `player_press` | In play, hold an input action such as use or jump for a moment, aiming the player's eyes at a target first, and report what took the press or why nothing did; the action is let go and the eyes put back. | no (play mode) |

### Import

| Tool | What it does | Undo |
|---|---|---|
| `import_material` | Write and compile a material from images or numbers: colour, normal, roughness, metalness, emission, translucency or cut-out, tint, texture scale, world size, two-sided drawing, and the images' own compression, largest size and mips. For any shader, with its own features and inputs set by name (glass, blends, your own Slang shaders; an old-format shader works only if the engine can convert it, and the tool says why when it can't). Returns once its colour texture loads. | no (writes the material file) |
| `import_model` | Write and compile a model from an FBX, OBJ or DMX file, with scale, hull or mesh collision (one hull or one a piece, simplified on request), materials, and LODs from files or made by the engine, and read back its bounds, the triangles of each level and unmapped materials. | no (writes the model file) |

## Working with the editor's own tools

Level Tools adds to the editor's MCP tools and doesn't repeat them. A few jobs come up in most builds and need only those tools, used in a particular way:

- **A Hammer map.** The mesh tools edit scene meshes, not Hammer brushes. `hammer_convert_to_scene` turns a `.vmap` into a new scene of editable meshes and leaves the map as it was; the mesh, trace and navmesh tools then work on that scene.
- **A shot from a set viewpoint.** Make a camera with `create_game_object` (components `CameraComponent`), set its `IsMainCamera` to false with `set_component` so it doesn't take over the game's view, place and aim it with `set_game_object`, take the picture with `camera_screenshot` and the camera's id, and remove it with `delete_game_object`. The same camera gives the same frame each time, which makes before and after shots comparable.
- **Screenshots carry alpha.** `camera_screenshot` returns RGBA. Hair, fur and other cut-out or blended surfaces can leave pixels half transparent, which an image viewer shows against white. Flatten the image onto an opaque background before judging it.
- **A model you can collide with.** `spawn_model` and `spawn_models` add a `ModelRenderer` only, so the player and traces pass through the result. Read the ids it returns and give each a `ModelCollider` with `add_component`, or a `BoxCollider` for a model with no physics shape of its own, such as `models/dev/box.vmdl`. Check it with `trace_ray`.
- **Pointing at a part.** `get_selection` reads what the person has selected in the editor, and `set_selection` selects objects for them to look at, which is quicker than describing where something is.
- **A mask from a shader graph.** The editor can draw a mask, and `import_material` puts it to use:
  1. `shadergraph_create` with `path="materials/wear.shdrgrph"`. It returns the revision the next step needs.
  2. `shadergraph_build_nodes` with nodes `[{"Key":"noise","Type":"FractalNoise2D","Inputs":{"Scale":[6]}},{"Key":"mask","Type":"SmoothStep","Inputs":{"Edge1":[0.45],"Edge2":[0.6]}}]` and connections `[{"From":"noise","To":"mask","Input":"Input"}]`. It returns each node's id; `shadergraph_render` shows one before you bake it.
  3. `shadergraph_bake` with the `mask` node's id and `destination="materials/wear.png"`.
  4. `import_material` with a `color` image, a `tint` such as `.55,.2,.08`, and `settings=["F_TINT_MASK=1","TextureTintMask=materials/wear.png"]`: the tint lands where the mask is white. Without a colour image the tint is the whole colour, and the mask does nothing.

  Noise doesn't repeat cleanly, so give `worldSize` at least the size of the surface, or a seam shows where the image starts again.

## Changed since 1.0

Each line: what changed, and how to get the 1.0 result.

- `terrain_paint_material` and `terrain_blend_materials`: `falloff` defaults to `Smooth` (was `None`, a hard stair-stepped edge). Pass `falloff="None"`.
- `terrain_set_height`: `falloff` defaults to `Smooth` (was `Linear`, a crease at the rim and a point at the centre). Pass `falloff="Linear"`.
- `terrain_stamp` Hill fades to the ground over the outer fifth of its radius (was 1.1% of its height at the rim, a small step). No argument restores it; only that outer fifth differs, by at most 1.5% of the height.
- `terrain_stamp` Plateau rounds both ends of its slope (was straight from 0.6 of the radius, a crease at each end). `terrain_set_height` mode `Raise` (for Subtract, `Lower`) with `hardness=0.6`, `falloff="Linear"` gives the old Add shape.
- `terrain_stamp` mode `Set` moves heights toward the shape by how much of it is there, so the rim keeps the ground (was heights set to the shape, the rim dropped to height 0): a Hill, Mesa, Plateau or Ridge top becomes `height`; a Crater or Valley dip moves toward minus `height`, so its deepest part reaches the terrain's floor, as before. Over ground at height 0 the result is the same as before; for the old result elsewhere, first `terrain_set_height` mode `Set`, `height=0`, `falloff="None"` over the same circle.
- `terrain_get_height` reads between the four texel centres round the position (was the texel under it, up to half a texel's climb off). For the old value, `terrain_get_height_region` with `samples=2`, `regionSize=0`: every sample is the texel under the position, to 2 decimals, and null in a hole (where `terrain_get_height` still gave a height).
- `terrain_remove_material` renumbers texels painted with later materials, in the same undo step (was: they showed the next material in the list). No argument restores it: those texels showed the wrong material.
- `terrain_add_material`, `terrain_remove_material` and a paint that adds a material rebuild the terrain's collider, so traces report each material's surface (was: the surfaces of the list the collider was built with, until the scene reloaded). No argument restores it.

## Licence

MIT. See [LICENSE](LICENSE).
