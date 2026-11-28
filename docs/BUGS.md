# Bugs we hit

Bugs met while building Level Tools and its Christmas Showcase gallery: what we saw, why it happened and what fixed it. The gallery shows the same entries on each station's sign. Code is quoted verbatim from the fix or from the s&box engine source at tag 26.11.24, with tabs as four spaces and the common indent removed. The bugs in s&box that we reported to Facepunch link their issue or pull request.

## Terrain

### An empty stroke end painted toward the world origin

2026-11-26 · Level Tools review of terrain paint strokes · found in review · in Level Tools

**What we saw.** terrain_paint_material with its stroke end 'to' left empty, meant as one circle, painted a stroke from the brush toward the world origin.

**Why.** 'to' was a Vector3? argument, and an empty string bound to it as the world origin instead of as no value.

**Fix.** 'to' is now text: blank or absent paints one circle, and anything else must read as a position or is refused. Caught before release. (Level Tools commit `9899c43`)

before: `Editor/TerrainMaterialTools.cs:113` (level-tools 9899c43^)

```csharp
Vector3? to = null, string id = "" )
```

after: `Editor/TerrainEdit.cs:157-160` (level-tools 9899c43)

```csharp
internal static Vector3? StrokeEnd( string to )
{
    if ( string.IsNullOrWhiteSpace( to ) )
        return null;
```

### Regional noise that clipped made a plateau with a hard edge

2026-11-26 · Level Tools review of regional noise and erosion · found in review · in Level Tools

**What we saw.** Add-mode terrain_noise that pushed past the terrain's height range flattened into a plateau with a hard rim instead of ramping down to the edge of its region.

**Why.** The new height was blended in with the falloff before it was clamped to the terrain's range, so near the centre every point hit the ceiling and the falloff only showed at the rim.

**Fix.** The new height is clamped to the terrain's range first, then faded in with the falloff. Caught before release. (Level Tools commit `29b02a4`)

before: `Editor/TerrainEdit.cs:201-202` (level-tools 29b02a4^)

```csharp
var current = HeightOf( terrain, map[i] );
var full = processed( i, current );
```

### Terrain materials with no textures were accepted, then painted as the error checker

2026-11-26 · Building the terrain station · found while building · in Level Tools

**What we saw.** terrain_add_material accepted any of the six materials/terrain/*.tmat files, which then painted as the purple error checker.

**Why.** Those six are compiled stubs with no textures (BCRTexture is null). The tool neither refuses nor warns about a material without textures, and its own doc example (TerrainMaterialTools.cs:23) is materials/terrain/snow_02.tmat, one of the stubs.

**Fix.** Open. The station uses the cloud package facepunch.terrain_snow_a2 instead.

## Mesh

### Changing only a face's texture scale also shifted it

2026-11-26 · Building the gallery hall · found while building · in Level Tools

**What we saw.** mesh_set_texture_params with only scale given shrank the texture and moved it too.

**Why.** Only the arguments you give change, so the old offset stays. It was worked out for the old scale, and at the new scale the same offset lands somewhere else.

**Fix.** Works as documented: the tool's description says only the arguments you give change and each face keeps the rest (MeshSurfaceTools.cs:39-40). Give offset together with scale.

cause: `Editor/MeshSurfaceTools.cs:69-72` (level-tools acc3452)

```csharp
// The engine keeps the offset in each axis' w component
var newU = new Vector4( uAxis ?? (Vector3)axisU, offset?.x ?? axisU.w );
var newV = new Vector4( vAxis ?? (Vector3)axisV, offset?.y ?? axisV.w );
mesh.SetFaceTextureParameters( face, newU, newV, scale ?? faceScale );
```

### Adjacent blocks showed texture seams

2026-11-25 · Level Tools release review; seen again building the gallery hall · found in review · in Level Tools

**What we saw.** Wall blocks side by side showed a seam where their textures met. Working round it in the hall cost about 60 extra calls.

**Why.** Each block's texture is anchored at its own centre (the default offset is minus the centre over the scale). mesh_set_texture_params offsets are in world space, which no tool description said.

**Fix.** Open. Workaround: one offset, scale and vAxis on every wall face. The tool docs now say texture axes are world space.

### Bevelled corners got smeared bright strips

2026-11-26 · Building the gallery hall · found while building · in Level Tools

**What we saw.** Corners rounded with mesh_bevel_edges showed smeared bright strips.

**Why.** The new bevel faces don't inherit the aligned texture parameters of the faces beside them.

**Fix.** Open. Workaround: set the texture parameters on each corner's faces, picked by their normals from mesh_get_info.

## Navmesh

### The navmesh sampler gave points beside a ledge the ledge's height

2026-11-26 · Level Tools review of navmesh_sample_grid · found in review · in Level Tools

**What we saw.** Points about 40 units outside a block turned 45 degrees read the block's height instead of nothing, and beside a turned deck 100 units above a floor, a grid centred at the deck read the deck's height where only the floor is.

**Why.** The engine's nearest-polygon query takes every polygon whose bounds touch the search box, then the nearest point on its edges at any sideways distance. A ledge's edge near the box's centre height could beat the floor under the point.

**Fix.** A hit counts only within 1 unit sideways, searched in step-tall slabs, keeping the one nearest the centre height. Caught before release. (Level Tools commit `13c2d2c`)

cause: `engine/Sandbox.Navigation/Query/NavQuery.Nearest.cs:231-232` (sbox-public 26.11.24)

```csharp
closest = ClosestOnEdges( v[..n], point );
distance = Vector3.DistanceSquared( point, closest );
```

### A new link reported the type you asked for, not the one it got

2026-11-26 · Level Tools review of navmesh link types · found in review · in Level Tools

**What we saw.** navmesh_create_link's response Type repeated the requested name instead of reading the link's actual type.

**Why.** The response built Type from the parsed request, not from the link.

**Fix.** Type is read back from the link: the resource name of the type it holds. Caught before release. (Level Tools commit `2df70f6`)

before: `Editor/NavmeshTools.cs:132` (level-tools 2df70f6^)

```csharp
Type = link.Type is null ? null : linkType.Name };
```

after: `Editor/NavmeshTools.cs:132` (level-tools 2df70f6)

```csharp
Type = link.Type?.ResourceName };
```

### The elf stopped in mid-air on a drop link

2026-11-26 · Building the navmesh station: the elf's Try it · found while building · in the gallery

**What we saw.** On a drop link from a window sill, the elf stopped in mid-air at z 42 instead of landing.

**Why.** Our link: its landing sat 10 units in front of the sill, inside the elf's 16-unit radius, so the falling body hit the sill. The engine stops an obstructed drop where it hits, by design: its own test, AnObstructedDropStopsInsteadOfMovingThroughTheObstacle, expects exactly that.

**Fix.** The landing moved 32 units forward, clear of the sill. Nothing to report upstream: the engine behaves as designed.

cause: `engine/Sandbox.Engine/Scene/Components/Game/Npc/Layers/NavigationLayer.cs:464-475` (sbox-public 26.11.24)

```csharp
if ( KindOf( t.Type ) == Crossing.Drop )
{
    var trace = TraceDrop( WorldPosition, position );
    if ( trace.Hit || trace.StartedSolid )
    {
        if ( !trace.StartedSolid )
        {
            Agent.SetAgentPosition( trace.EndPosition );
            Npc.WorldPosition = trace.EndPosition;
        }
        AbortLinkTraversal();
        return;
```

## Prefabs

### A brand-new prefab was empty for a few seconds

2026-11-26 · Level Tools prefab smoke suite · found by a smoke test · in the s&box engine · outside MCP untested

**What we saw.** A nested prefab placed right after prefab_create had no children: the smoke suite failed 2 runs in 3, and outside the suite the recipe failed 14 times in 16.

**Why.** As we traced it: the new PrefabFile is still a load promise when ConvertGameObjectToPrefab returns. About 8 frames later the compiled placeholder loads over the new content and the cached scene refreshes to an empty root. It heals within a few seconds. One step of this (the file-watcher branch) is unconfirmed, and why the compiler defers is open.

**Fix.** Found and reported to Facepunch. Level Tools' prefab_create now returns Loading with a Warning to wait a few seconds before placing the prefab. (Facepunch issue [#12447](https://github.com/Facepunch/sbox-public/issues/12447))

### Placing a prefab under a parent treated a world position as local

2026-11-27 · Building the prefab station · found while building · in s&box's own MCP tools · only through MCP

**What we saw.** The first-party create_game_object, given a prefab, a parent and a position, put the copy in the opposite bay. Its description says position is world.

**Why.** Without a prefab the tool parents first and then sets the world position. With a prefab it calls GameObject.Clone with the parent: Clone sets the root's local transform from the given one, then assigns the parent, which keeps the local transform.

**Fix.** Found and reported to Facepunch; only the MCP tool reaches it. The station converts to its parent's local space and checks the world position before recording. (Facepunch issue [#12456](https://github.com/Facepunch/sbox-public/issues/12456))

cause: `engine/Sandbox.Engine/Scene/GameObject/GameObject.Clone.cs:55-59` (sbox-public 26.11.24)

```csharp
// Set config overrides
if ( cloneConfig.Parent is not null )
{
    clone.Parent = cloneConfig.Parent;
}
```

cause: `engine/Sandbox.Engine/Scene/GameObject/GameObject.Clone.cs:108` (sbox-public 26.11.24)

```csharp
LocalTransform = transform;
```

### Undo after Revert Changes didn't bring the overrides back

2026-11-25 · Level Tools prefab smoke suite · found by a smoke test · in the s&box engine · not only through MCP

**What we saw.** After prefab_revert, undo left the instance unmodified: the revert recorded no undo step for component overrides, and undo popped the earlier set_component instead.

**Why.** The undo scope recorded GameObjectUndoFlags.Properties, which is 0: it snapshots only the object's own fields, not its components or children. The editor's own Revert Changes menu uses the same flag.

**Fix.** Found and reported to Facepunch, with a fix in pull request #12431. Level Tools' prefab_revert records GameObjectUndoFlags.All. (Facepunch issue [#12429](https://github.com/Facepunch/sbox-public/issues/12429)) (Facepunch pull request [#12431](https://github.com/Facepunch/sbox-public/pull/12431))

cause: `engine/Sandbox.Engine/Scene/Scene/Scene.Editor.cs:96-102` (sbox-public 26.11.24)

```csharp
public enum GameObjectUndoFlags
{
    Properties = 0,
    Components = 1,
    Children = 2,
    All = Properties | Components | Children
}
```

## Traces

### A bevelled top that rays fell straight through

2026-11-27 · Building the trace station's snow bank · found while building · in the s&box engine · not only through MCP

**What we saw.** Rays aimed down at the snow bank's top fell through to the floor: 12 of 14 missed. We first wrote that the top still rendered; a probe showed the folded top has no triangles at all, so it neither renders nor collides.

**Why.** mesh_bevel_edges at distance 8 on a narrow 16-sided oval. The engine's bevel moves each new corner to where the neighbouring cuts cross and never checks that they stay in order. Past a limit the top folds into a bow-tie face the engine can't triangulate (it lands in PolygonMesh.BadFaces).

**Fix.** Found and reported to Facepunch; the editor's Bevel tool makes the same call. Level Tools' mesh_bevel_edges now refuses a distance that would fold a face and names the largest that fits (6.58 here). (Facepunch issue [#12458](https://github.com/Facepunch/sbox-public/issues/12458))

cause: `engine/Sandbox.Engine/Scene/Components/Mesh/PolygonMesh.Bevel.cs:498-499` (sbox-public 26.11.24)

```csharp
var vIntersectionPoint = (vPointOnAB + vPointOnCD) * 0.5f;
SetVertexPosition( hInsetVertex, vIntersectionPoint );
```

after: `Editor/MeshEdgeTools.cs:36-37` (level-tools acc3452)

```csharp
var (limit, edge, face) = FoldLimit( component.Mesh, handles );
if ( distance >= limit )
```

### Stepping back from Try it never brought the recorded traces back

2026-11-27 · Building the trace station · found while building · in the gallery

**What we saw.** After the snowball Try it, stepping back through the steps never showed the recorded traces again.

**Why.** The demo disables the station's trace overlay while it runs. Stopping it looked the overlay up with GetComponent<TraceOverlay>(), which skips disabled components, so it found nothing to turn back on.

**Fix.** Fixed in the gallery: the lookup passes includeDisabled: true.

before: `Code/TryIt/SnowballThrow.cs:68` (gallery, before the fix)

```csharp
if ( GetComponent<TraceOverlay>() is { } overlay ) overlay.Enabled = true;
```

## Collision rules

### Tag defaults seemed not to reach physics bodies (our misreading)

2026-11-27 · Collision station: the default-rule step and its review · found in review · in the gallery

**What we saw.** Setting the chimney's default to Ignore let traces through but changed nothing for falling bodies. We first wrote that bodies ignore tag defaults.

**Why.** Native 3D physics shapes carry a hidden 'solid' tag (the engine's comment beside it: "Native 3D physics shapes carry this tag even when their GameObject has no tags"). The project's stock solid and solid Collide pair therefore applies to any two bodies, and the engine falls back to tag defaults only when no pair has an explicit rule (CollisionRules.cs:247-283). Traces read only the objects' own tags, so they took the default.

**Fix.** Fixed in the gallery: the station's last step re-taken, saying every body is also 'solid' and a pair beats a default. The rules board marks such a default 'traces only'.

cause: `engine/Sandbox.Engine/Systems/Physics/2d/PhysicsWorld2d.Trace.cs:12` (sbox-public 26.11.24)

```csharp
static readonly uint SolidTag = StringToken.FindOrCreate( "solid" );
```

### Presents grazed the roof on their way down the chimney

2026-11-27 · Exploring the collision station · found while building · in the gallery

**What we saw.** Presents dropped down the chimney grazed the roof's front overhang.

**Why.** The roof overhung the front wall, right under the chute.

**Fix.** Designed out in the gallery's first take: the roof's front sits flush with the wall, and the chimney stands in front of it.

### Stockings rendered as the red and black error checker

2026-11-27 · Building the collision station · found while building · in a cloud package

**What we saw.** The cloud stocking model rendered as the engine's red and black error checker.

**Why.** The package (nightstudio.christmas_stocking) was built for an older engine's shader format; the log says "Old shader needs to be recompiled, will not load". The model itself reports as compiled, so no tool result warns.

**Fix.** Replaced with a wreath in the collision bay. The hall's and the lounge's stockings keep the model, with our own knitted-wool material over it.

## The gallery hall

### Square patches on every bay stage

2026-11-26 · Lighting the hall, while re-taking the terrain station · found while building · in the gallery

**What we saw.** Square patches on every bay's stage, first taken for blotchy snow.

**Why.** The hall's moonlight cast hard shadows through the window panes; the patches went away with the light off.

**Fix.** Fixed in the gallery: moonlight dimmed from 0.9 to 0.45 with shadows off, a cool fill; later to 0.2, so the lounge reads darker from its doorway.

### Try it threw on stations with no demo

2026-11-26 · Review of the gallery hall · found in review · in the gallery

**What we saw.** Pressing Try it on the terrain or mesh station threw an exception.

**Why.** The Try it button counted as available on every station, and pressing it on one with no demo threw.

**Fix.** Fixed in the gallery: Try it is unavailable on a station with no demo, and the sign hides its pill there.

before: `Code/Steps/StationButton.cs:29-31` (gallery, before the fix)

```csharp
    StationAction.Next => cursor.CanNext,
    _ => true,
};
```

after: `Code/Steps/StationButton.cs:30-32` (gallery fix)

```csharp
    StationAction.Next => cursor.CanNext,
    _ => Stepper.GetComponent<ITryIt>() is not null,
};
```

### The build records would have been left out of the published game

2026-11-26 · Review of the step-through · found in review · in the gallery

**What we saw.** publishing_preview listed the step records as excluded from the package.

**Why.** The game reads the records by path, and nothing told the publisher to ship them: the project had no Resources pattern for them.

**Fix.** Fixed in the gallery: the project's Resources ship /showcase/records/*.

### A chair offered Sit but seated nobody

2026-11-27 · Building the fireside lounge's seats · found while building · in the s&box engine · not only through MCP

**What we saw.** The engine's chair showed its Sit tooltip and took the press, but the player stayed standing. Seated directly from code, the player couldn't stand up again. Nothing was logged.

**Why.** The chair's press and leave calls return early unless the player's network owner made the call. In a game with no lobby the player has no owner, while a local call's caller is the local connection, so the two never match.

**Fix.** Found and reported to Facepunch. The lounge's chairs are a small subclass that calls the engine's own Sit and Eject. Network-spawning the player also works, even with no lobby. (Facepunch issue [#12469](https://github.com/Facepunch/sbox-public/issues/12469))

cause: `engine/Sandbox.Engine/Scene/Components/Game/BaseChair.cs:88-89` (sbox-public 26.11.24)

```csharp
if ( player.Network.Owner != Rpc.Caller )
    return;
```
