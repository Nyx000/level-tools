using System;
using System.Collections.Generic;
using System.Linq;
using Editor.Mcp;
using Sandbox;
using static LevelTools.MeshEdit;

namespace LevelTools;

[McpToolset( "mesh", "Editable polygon meshes (MeshComponent) in the scene - create blocks, planes, cylinders, spheres, wedges, arches, stairs and doorways, read their faces, edges and vertices, and edit them: extrude, clip, bevel, bridge, slice, materials, texture alignment and vertex colours. Scene meshes only: Hammer .vmap maps have the hammer toolset, and hammer_convert_to_scene turns a map into a scene these tools can edit" )]
public static class MeshTools
{
    public enum MeshPart { Faces, Edges, Vertices }

    public enum MeshSpace { Local, World }

    /// <summary>
    /// Create a game object with a box-shaped MeshComponent centred on position, set up as the editor's
    /// block tool does (static, mesh collision, textures aligned to the grid). Textures of all the mesh_create tools
    /// start at the world origin, so neighbours line up where they are made; a later move carries the texture along, and
    /// mesh_set_texture_params with offset '0,0' realigns it. The user can undo this. Returns the new object's id -
    /// mesh_get_info lists its faces, edges and vertices for the edit tools. As made, at any size and angle, faces 0 to 5
    /// face +z, -z, -y, +y, +x, -x (local); edges 0, 2, 4, 6 are the top's -y, +x, +y, -x sides, 8, 10, 12, 14 the
    /// bottom's +y, +x, -y, -x sides, 16, 18, 20, 22 the uprights at +x-y, -x-y, +x+y, -x+y. An edit can renumber them.
    /// To stand any of them on terrain: sample the footprint with terrain_get_height_region, set the base at the lowest
    /// height and make it taller by the spread so no corner floats, then paint the foot with terrain_paint_material.
    /// </summary>
    /// <param name="name">Name for the new object.</param>
    /// <param name="position">World position of the block's centre as 'x,y,z'.</param>
    /// <param name="size">Size along x, y and z as 'x,y,z'. Default 100,100,100.</param>
    /// <param name="material">Material asset path for every face, from asset_search with type 'vmat'.</param>
    /// <param name="parent">Parent game object id in the active scene, from scene_tree or find_game_objects. Empty puts the new object at the scene root. Position and angles stay in world space: the object keeps its world transform under the parent.</param>
    /// <param name="angles">World rotation as 'pitch,yaw,roll'. Empty means no rotation. The texture axes turn with the object.</param>
    /// <param name="textureScale">Texture scale of every face, in units per texel.</param>
    /// <param name="textureAlong">Axis of the object the texture's U follows on the faces that contain it, for planks, beams and posts; faces looking along it keep the default.</param>
    /// <param name="smoothing">Shade edges smooth up to this angle in degrees, 0 to 180. About 5 keeps the flat faces beside a rounded bevel flat.</param>
    /// <param name="collision">Mesh, as the editor's block tool; Hull, Sphere or Capsule fit a simpler shape (a hull closes doorways and arches); None for decoration: traces and bodies pass through it, and it is left out of the navmesh and of the collision scenecompile_run welds.</param>
    /// <param name="color">Tint of the whole mesh as 'r,g,b,a' (0-1 floats), '#rrggbb' or a name like 'red'. Empty is white, no tint.</param>
    /// <param name="textureOffset">Where the texture starts, as 'u,v' in texels, on every face. Empty is 0,0: the world origin, so neighbours line up.</param>
    [McpTool( "mesh_create_block" )]
    public static object CreateBlock( string name = "Block", string position = "", string size = "", string material = DefaultMaterial, string parent = "",
        string angles = "", float textureScale = 0.25f, TextureAlong textureAlong = TextureAlong.Default, float smoothing = 40f,
        MeshComponent.CollisionType collision = MeshComponent.CollisionType.Mesh, string color = "", string textureOffset = "" )
    {
        var h = Half( size );

        Vector3[] vertices =
        [
            new( -h.x, -h.y, -h.z ), new( h.x, -h.y, -h.z ), new( h.x, h.y, -h.z ), new( -h.x, h.y, -h.z ),
            new( -h.x, -h.y, h.z ), new( h.x, -h.y, h.z ), new( h.x, h.y, h.z ), new( -h.x, h.y, h.z ),
        ];

        // Every face is wound counter-clockwise seen from outside
        int[][] faces = [[4, 5, 6, 7], [3, 2, 1, 0], [0, 1, 5, 4], [7, 6, 2, 3], [1, 2, 6, 5], [4, 7, 3, 0]];

        return Created( Create( name, position, material, vertices, faces, parent, new( angles, textureScale, textureAlong, smoothing, collision, color, textureOffset ) ) );
    }

    /// <summary>
    /// Create a game object with a single flat, upward-facing quad MeshComponent centred on position. It
    /// has no thickness and is one-sided: seen, and stopping traces and bodies, from its front only - use a thin block,
    /// or mesh_thicken_faces, for a wall. As made, its face is 0 and edges 0, 2, 4, 6 are its -y, +x, +y, -x sides.
    /// The user can undo this. Returns the new object's id.
    /// </summary>
    /// <param name="name">Name for the new object.</param>
    /// <param name="position">World position of the plane's centre as 'x,y,z'.</param>
    /// <param name="size">Size along x and y as 'x,y'. Default 100,100.</param>
    /// <param name="material">Material asset path, from asset_search with type 'vmat'.</param>
    /// <param name="parent">Parent game object id in the active scene, from scene_tree or find_game_objects. Empty puts the new object at the scene root. Position and angles stay in world space: the object keeps its world transform under the parent.</param>
    /// <param name="angles">World rotation as 'pitch,yaw,roll'. Empty means no rotation. The texture axes turn with the object.</param>
    /// <param name="textureScale">Texture scale of every face, in units per texel.</param>
    /// <param name="textureAlong">Axis of the object the texture's U follows on the faces that contain it, for planks, beams and posts; faces looking along it keep the default.</param>
    /// <param name="smoothing">Shade edges smooth up to this angle in degrees, 0 to 180. About 5 keeps the flat faces beside a rounded bevel flat.</param>
    /// <param name="collision">Mesh, as the editor's block tool; Hull, Sphere or Capsule fit a simpler shape (a hull closes doorways and arches); None for decoration: traces and bodies pass through it, and it is left out of the navmesh and of the collision scenecompile_run welds.</param>
    /// <param name="color">Tint of the whole mesh as 'r,g,b,a' (0-1 floats), '#rrggbb' or a name like 'red'. Empty is white, no tint.</param>
    /// <param name="textureOffset">Where the texture starts, as 'u,v' in texels, on every face. Empty is 0,0: the world origin, so neighbours line up.</param>
    [McpTool( "mesh_create_plane" )]
    public static object CreatePlane( string name = "Plane", string position = "", string size = "", string material = DefaultMaterial, string parent = "",
        string angles = "", float textureScale = 0.25f, TextureAlong textureAlong = TextureAlong.Default, float smoothing = 40f,
        MeshComponent.CollisionType collision = MeshComponent.CollisionType.Mesh, string color = "", string textureOffset = "" )
    {
        var s = McpHelpers.OptionalVector<Vector2>( "size", size, "100,100" ) ?? new Vector2( 100 );
        McpHelpers.RequirePositive( "size", new Vector3( s.x, s.y, 1 ) );
        float x = s.x / 2, y = s.y / 2;

        return Created( Create( name, position, material, [new( -x, -y, 0 ), new( x, -y, 0 ), new( x, y, 0 ), new( -x, y, 0 )], [[0, 1, 2, 3]], parent, new( angles, textureScale, textureAlong, smoothing, collision, color, textureOffset ) ) );
    }

    /// <summary>
    /// Create a game object with a capped cylinder MeshComponent standing along z and centred on position.
    /// Different x and y sizes make an elliptical cylinder. As made, with n segments and corner k at 360k/n degrees
    /// from +x toward +y: face 0 is the bottom cap, 1 the top, 2+k the side from corner k to k+1; edge 2(n+k) is the
    /// top rim from k to k+1, 2((n-2-k) mod n) the bottom rim's, and 4n+2k the upright at k, except that 4n is at
    /// corner 1 and 4n+2 at corner 0. The user can undo this. Returns the new object's id.
    /// </summary>
    /// <param name="name">Name for the new object.</param>
    /// <param name="position">World position of the cylinder's centre as 'x,y,z'.</param>
    /// <param name="size">Diameter along x and y and height along z as 'x,y,z'. Default 100,100,100.</param>
    /// <param name="segments">Sides around the cylinder, 3 to 64.</param>
    /// <param name="material">Material asset path, from asset_search with type 'vmat'.</param>
    /// <param name="parent">Parent game object id in the active scene, from scene_tree or find_game_objects. Empty puts the new object at the scene root. Position and angles stay in world space: the object keeps its world transform under the parent.</param>
    /// <param name="angles">World rotation as 'pitch,yaw,roll'. Empty means no rotation. The texture axes turn with the object.</param>
    /// <param name="textureScale">Texture scale of every face, in units per texel.</param>
    /// <param name="textureAlong">Axis of the object the texture's U follows on the faces that contain it, for planks, beams and posts; faces looking along it keep the default.</param>
    /// <param name="smoothing">Shade edges smooth up to this angle in degrees, 0 to 180. About 5 keeps the flat faces beside a rounded bevel flat.</param>
    /// <param name="collision">Mesh, as the editor's block tool; Hull, Sphere or Capsule fit a simpler shape (a hull closes doorways and arches); None for decoration: traces and bodies pass through it, and it is left out of the navmesh and of the collision scenecompile_run welds.</param>
    /// <param name="color">Tint of the whole mesh as 'r,g,b,a' (0-1 floats), '#rrggbb' or a name like 'red'. Empty is white, no tint.</param>
    /// <param name="textureOffset">Where the texture starts, as 'u,v' in texels, on every face. Empty is 0,0: the world origin, so neighbours line up.</param>
    [McpTool( "mesh_create_cylinder" )]
    public static object CreateCylinder( string name = "Cylinder", string position = "", string size = "",
        [Sandbox.Range( 3, 64 )] int segments = 16, string material = DefaultMaterial, string parent = "",
        string angles = "", float textureScale = 0.25f, TextureAlong textureAlong = TextureAlong.Default, float smoothing = 40f,
        MeshComponent.CollisionType collision = MeshComponent.CollisionType.Mesh, string color = "", string textureOffset = "" )
    {
        var h = Half( size );

        // Vertex 2i is on the bottom ring, 2i + 1 above it on the top ring
        var vertices = new List<Vector3>();
        for ( var i = 0; i < segments; i++ )
        {
            var angle = MathF.Tau * i / segments;
            var ring = new Vector3( MathF.Cos( angle ) * h.x, MathF.Sin( angle ) * h.y, 0 );
            vertices.Add( ring.WithZ( -h.z ) );
            vertices.Add( ring.WithZ( h.z ) );
        }

        var faces = new List<int[]>
        {
            Enumerable.Range( 0, segments ).Select( i => 2 * (segments - 1 - i) ).ToArray(),
            Enumerable.Range( 0, segments ).Select( i => 2 * i + 1 ).ToArray()
        };

        for ( var i = 0; i < segments; i++ )
        {
            var next = (i + 1) % segments;
            faces.Add( [2 * i, 2 * next, 2 * next + 1, 2 * i + 1] );
        }

        return Created( Create( name, position, material, vertices.ToArray(), faces.ToArray(), parent, new( angles, textureScale, textureAlong, smoothing, collision, color, textureOffset ) ) );
    }

    /// <summary>
    /// Create a game object with a wedge MeshComponent centred on position: a triangular prism with a flat
    /// base and a ridge along y at the top, like a roof. As made, face 0 is the base, 1 and 2 the -y and +y ends, 3
    /// and 4 the -x and +x slopes; edges 0, 2, 4, 6 are the base's +y, +x, -y, -x sides, 8 and 10 the -y end's +x and
    /// -x sides, 12 and 14 the +y end's, 16 the ridge. The user can undo this. Returns the new object's id.
    /// </summary>
    /// <param name="name">Name for the new object.</param>
    /// <param name="position">World position of the wedge's centre as 'x,y,z'.</param>
    /// <param name="size">Base width along x, length along y and ridge height along z as 'x,y,z'. Default 100,100,100.</param>
    /// <param name="material">Material asset path, from asset_search with type 'vmat'.</param>
    /// <param name="parent">Parent game object id in the active scene, from scene_tree or find_game_objects. Empty puts the new object at the scene root. Position and angles stay in world space: the object keeps its world transform under the parent.</param>
    /// <param name="angles">World rotation as 'pitch,yaw,roll'. Empty means no rotation. The texture axes turn with the object.</param>
    /// <param name="textureScale">Texture scale of every face, in units per texel.</param>
    /// <param name="textureAlong">Axis of the object the texture's U follows on the faces that contain it, for planks, beams and posts; faces looking along it keep the default.</param>
    /// <param name="smoothing">Shade edges smooth up to this angle in degrees, 0 to 180. About 5 keeps the flat faces beside a rounded bevel flat.</param>
    /// <param name="collision">Mesh, as the editor's block tool; Hull, Sphere or Capsule fit a simpler shape (a hull closes doorways and arches); None for decoration: traces and bodies pass through it, and it is left out of the navmesh and of the collision scenecompile_run welds.</param>
    /// <param name="color">Tint of the whole mesh as 'r,g,b,a' (0-1 floats), '#rrggbb' or a name like 'red'. Empty is white, no tint.</param>
    /// <param name="textureOffset">Where the texture starts, as 'u,v' in texels, on every face. Empty is 0,0: the world origin, so neighbours line up.</param>
    [McpTool( "mesh_create_wedge" )]
    public static object CreateWedge( string name = "Wedge", string position = "", string size = "", string material = DefaultMaterial, string parent = "",
        string angles = "", float textureScale = 0.25f, TextureAlong textureAlong = TextureAlong.Default, float smoothing = 40f,
        MeshComponent.CollisionType collision = MeshComponent.CollisionType.Mesh, string color = "", string textureOffset = "" )
    {
        var h = Half( size );

        Vector3[] vertices =
        [
            new( -h.x, -h.y, -h.z ), new( h.x, -h.y, -h.z ), new( h.x, h.y, -h.z ), new( -h.x, h.y, -h.z ),
            new( 0, -h.y, h.z ), new( 0, h.y, h.z ),
        ];

        return Created( Create( name, position, material, vertices, [[3, 2, 1, 0], [0, 1, 4], [5, 2, 3], [0, 4, 5, 3], [1, 2, 5, 4]], parent, new( angles, textureScale, textureAlong, smoothing, collision, color, textureOffset ) ) );
    }

    /// <summary>
    /// Create a game object with a closed arch MeshComponent: a half-ellipse band of the given thickness
    /// standing on the xy plane, open underneath, running through along y. Its base sits at position. As made, with
    /// n segments and step i counted from the -x foot over the top, faces 4i to 4i+3 are that step's outer, inner, -y
    /// and +y faces, 4n and 4n+1 the -x and +x feet. The user can undo this. Returns the new object's id.
    /// </summary>
    /// <param name="name">Name for the new object.</param>
    /// <param name="position">World position of the middle of the arch's base as 'x,y,z'.</param>
    /// <param name="size">Outer width along x, depth along y and outer height along z as 'x,y,z'. Default 100,50,100.</param>
    /// <param name="thickness">Thickness of the band, less than half the width and less than the height.</param>
    /// <param name="segments">Segments around the curve, 3 to 32.</param>
    /// <param name="material">Material asset path, from asset_search with type 'vmat'.</param>
    /// <param name="parent">Parent game object id in the active scene, from scene_tree or find_game_objects. Empty puts the new object at the scene root. Position and angles stay in world space: the object keeps its world transform under the parent.</param>
    /// <param name="angles">World rotation as 'pitch,yaw,roll'. Empty means no rotation. The texture axes turn with the object.</param>
    /// <param name="textureScale">Texture scale of every face, in units per texel.</param>
    /// <param name="textureAlong">Axis of the object the texture's U follows on the faces that contain it, for planks, beams and posts; faces looking along it keep the default.</param>
    /// <param name="smoothing">Shade edges smooth up to this angle in degrees, 0 to 180. About 5 keeps the flat faces beside a rounded bevel flat.</param>
    /// <param name="collision">Mesh, as the editor's block tool; Hull, Sphere or Capsule fit a simpler shape (a hull closes doorways and arches); None for decoration: traces and bodies pass through it, and it is left out of the navmesh and of the collision scenecompile_run welds.</param>
    /// <param name="color">Tint of the whole mesh as 'r,g,b,a' (0-1 floats), '#rrggbb' or a name like 'red'. Empty is white, no tint.</param>
    /// <param name="textureOffset">Where the texture starts, as 'u,v' in texels, on every face. Empty is 0,0: the world origin, so neighbours line up.</param>
    [McpTool( "mesh_create_arch" )]
    public static object CreateArch( string name = "Arch", string position = "", string size = "", float thickness = 20f,
        [Sandbox.Range( 3, 32 )] int segments = 8, string material = DefaultMaterial, string parent = "",
        string angles = "", float textureScale = 0.25f, TextureAlong textureAlong = TextureAlong.Default, float smoothing = 40f,
        MeshComponent.CollisionType collision = MeshComponent.CollisionType.Mesh, string color = "", string textureOffset = "" )
    {
        var s = McpHelpers.OptionalPoint( "size", size, "100,50,100" ) ?? new Vector3( 100, 50, 100 );
        McpHelpers.RequirePositive( "size", s );
        RequireFinite( "thickness", thickness );

        if ( thickness <= 0 || thickness >= s.x / 2 || thickness >= s.z )
            throw new Exception( $"Thickness {thickness} doesn't fit a {s.x} wide, {s.z} high arch - keep it above 0, under half the width and under the height" );

        float hx = s.x / 2, hy = s.y / 2;

        // Four vertices per step along the curve: outer front, outer back, inner front, inner back
        var vertices = new List<Vector3>();
        for ( var i = 0; i <= segments; i++ )
        {
            var angle = MathF.PI * i / segments;
            float c = -MathF.Cos( angle ), sin = MathF.Sin( angle );
            vertices.Add( new( c * hx, -hy, sin * s.z ) );
            vertices.Add( new( c * hx, hy, sin * s.z ) );
            vertices.Add( new( c * (hx - thickness), -hy, sin * (s.z - thickness) ) );
            vertices.Add( new( c * (hx - thickness), hy, sin * (s.z - thickness) ) );
        }

        var faces = new List<int[]>();
        for ( var i = 0; i < segments; i++ )
        {
            int a = 4 * i, b = 4 * (i + 1);
            faces.Add( [a, b, b + 1, a + 1] );
            faces.Add( [a + 2, a + 3, b + 3, b + 2] );
            faces.Add( [a, a + 2, b + 2, b] );
            faces.Add( [a + 1, b + 1, b + 3, a + 3] );
        }

        var end = 4 * segments;
        faces.Add( [0, 1, 3, 2] );
        faces.Add( [end, end + 2, end + 3, end + 1] );

        return Created( Create( name, position, material, vertices.ToArray(), faces.ToArray(), parent, new( angles, textureScale, textureAlong, smoothing, collision, color, textureOffset ) ) );
    }

    /// <summary>
    /// A mesh's faces, edges and vertices with the indices the other mesh tools take, plus its collision
    /// type, smoothing angle and local bounds. Positions, normals and bounds are in the object's local space, the space
    /// every mesh edit tool works in, unless space is World. facing and inside list only one side or the
    /// contents of a box; PickedTotals then counts all of those, past limit too, and is null without them. For a group of meshes, summary gives one row each. An edge is listed by one of its two half-edge indices; either works.
    /// Each edge lists the faces it borders, up to two and without repeats: one for an open edge, two otherwise;
    /// an edge on no face lists none and is open. Indices can have gaps after faces or vertices are removed.
    /// Each face also gives its texture projection as mesh_set_texture_params takes it; each vertex its paint
    /// (Color and Blend as r,g,b,a, stored 8 bits a channel; an unpainted corner reads 0,0,0,0), null when its face
    /// corners disagree. UAxis and VAxis are in world space, unlike the local Normal; the engine derives axes, offset
    /// and scale again from the face's UVs on load, clone and any transform change, so they can then read differently
    /// from what was set (axes in the face's plane, unit length) while mapping the same.
    /// </summary>
    /// <param name="id">Game object id of the mesh.</param>
    /// <param name="limit">Most faces, edges and vertices to list of each kind. Default 100, max 1000. The counts are always complete. Each kind is cut off on its own, so a listed edge can name a face past the limit; it is still a valid index.</param>
    /// <param name="include">Which kinds to list: Faces, Edges, Vertices. Empty lists all three; one left out is null. A large mesh's full listing runs to hundreds of KB.</param>
    /// <param name="offset">How many of each kind to skip first, in listing order, to read a mesh over limit in pages: offset 0, then limit, and so on.</param>
    /// <param name="facing">List only one side: the faces that face this way, the edges of its rim that mesh_bevel_edges would round, and their vertices. up, down, +x, -x, +y, -y, all, or a direction 'x,y,z', always in the object's own space; within 5 degrees.</param>
    /// <param name="inside">List only the faces and edges wholly in a box, given as two corners 'x,y,z;x,y,z', always in the object's own space. On its own it lists every edge there, open ones and those on a flat surface too, which the edit tools' inside leaves out; with facing, both apply and only the rim is listed.</param>
    /// <param name="space">Local, or World for positions, face centres, normals and bounds in world space, as the trace tools and scene_tree give them. The edit tools take Local.</param>
    /// <param name="summary">One row per mesh at or under id instead: id, name, world bounds, face count, open edges and materials, with no listings. limit and offset page the rows. id can be a group with no mesh of its own.</param>
    [McpTool.ReadOnly( "mesh_get_info" )]
    public static object GetInfo( string id, [Sandbox.Range( 0, 1000 )] int limit = 100, MeshPart[] include = null, int offset = 0,
        string facing = "", string inside = "", MeshSpace space = MeshSpace.Local, bool summary = false )
    {
        if ( offset < 0 )
            throw new Exception( $"offset {offset} can't be below 0" );

        var side = SideOf( facing, inside );
        if ( summary )
            return side is null && include is null or [] ? Summary( id, limit, offset )
                : throw new Exception( "summary lists no faces, edges or vertices - leave out facing, inside and include, or read one mesh without summary" );

        bool Listed( MeshPart part ) => include is null or [] || include.Contains( part );

        var component = ForRead( id );
        var mesh = component.Mesh;
        var world = space == MeshSpace.World;
        var place = world ? component.WorldTransform : Transform.Zero;
        var bounds = mesh.CalculateBounds( place );

        var (faces, edges, vertices) = (mesh.FaceHandles, Edges( mesh ), mesh.VertexHandles);
        if ( side is { } picked )
        {
            // A box alone is a question of what is there; the rim is for a side
            var (on, rim) = (FacesOn( mesh, picked ), string.IsNullOrWhiteSpace( facing ) ? Edges( mesh ).Where( e => Within( mesh, picked, e ) ).ToArray() : EdgesOn( mesh, picked ));
            if ( on.Length + rim.Length == 0 )
                throw NoneOn( mesh, picked );
            var corners = on.SelectMany( mesh.GetFaceVertices ).Concat( rim.SelectMany( e =>
            {
                mesh.GetEdgeVertices( e, out var a, out var b );
                return new[] { a, b };
            } ) ).ToHashSet();
            (faces, edges, vertices) = (on, rim, mesh.VertexHandles.Where( corners.Contains ));
        }

        return new
        {
            Id = component.GameObject.Id,
            Name = component.GameObject.Name,
            Position = component.WorldPosition,
            component.Collision,
            component.SmoothingAngle,
            Mesh = Counts( mesh ),
            PickedTotals = side is null ? (MeshCounts?)null : new MeshCounts( faces.Count(), vertices.Count(), edges.Count() ),
            Bounds = new { bounds.Mins, bounds.Maxs },
            Faces = !Listed( MeshPart.Faces ) ? null : faces.Skip( offset ).Take( limit ).Select( f =>
            {
                mesh.ComputeFaceNormal( f, out var normal );
                mesh.GetFaceTextureParameters( f, out var axisU, out var axisV, out var scale );
                return new
                {
                    f.Index,
                    Material = mesh.GetFaceMaterial( f )?.ResourcePath,
                    Normal = world ? WorldNormal( place, normal ) : normal,
                    Center = place.PointToWorld( mesh.GetFaceCenter( f ) ),
                    Vertices = mesh.GetFaceVertices( f ).Select( v => v.Index ).ToArray(),
                    UAxis = (Vector3)axisU,
                    VAxis = (Vector3)axisV,
                    Offset = new Vector2( axisU.w, axisV.w ),
                    Scale = scale
                };
            } ).ToArray(),
            Edges = !Listed( MeshPart.Edges ) ? null : edges.Skip( offset ).Take( limit ).Select( e =>
            {
                mesh.GetEdgeVertices( e, out var a, out var b );
                mesh.GetFacesConnectedToEdge( e, out var faceA, out var faceB );
                return new { e.Index, Vertices = new[] { a.Index, b.Index }, Open = mesh.IsEdgeOpen( e ), Faces = Indices( [faceA, faceB] ).Distinct().ToArray() };
            } ).ToArray(),
            Vertices = !Listed( MeshPart.Vertices ) ? null : vertices.Skip( offset ).Take( limit ).Select( v =>
            {
                var corners = mesh.GetFaceVerticesConnectedToVertex( v, out var all ) ? all.Where( c => mesh.GetHalfEdgeFace( c ).IsValid ).ToArray() : [];
                return new { v.Index, Position = place.PointToWorld( mesh.GetVertexPosition( v ) ), Color = Agreed( corners, mesh.GetVertexColor ), Blend = Agreed( corners, mesh.GetVertexBlend ) };
            } ).ToArray()
        };
    }

    static object Summary( string id, int limit, int offset )
    {
        var go = McpHelpers.FindByGuid( id );
        var all = go.Components.GetAll<MeshComponent>( FindMode.EverythingInSelfAndDescendants ).Where( c => c.Mesh is not null ).ToArray();
        return new
        {
            go.Id,
            go.Name,
            Total = all.Length,
            Meshes = all.Skip( offset ).Take( limit ).Select( c =>
            {
                var bounds = c.Mesh.CalculateBounds( c.WorldTransform );
                return new
                {
                    c.GameObject.Id,
                    c.GameObject.Name,
                    Bounds = new { bounds.Mins, bounds.Maxs },
                    Faces = c.Mesh.FaceHandles.Count(),
                    OpenEdges = Edges( c.Mesh ).Count( c.Mesh.IsEdgeOpen ),
                    Materials = c.Mesh.FaceHandles.Select( f => c.Mesh.GetFaceMaterial( f )?.ResourcePath ).Distinct().ToArray()
                };
            } ).ToArray()
        };
    }

    // Paint lives on face corners; the paint tools write every corner of a vertex, so one value is the usual case
    static Vector4? Agreed( HalfEdgeMesh.HalfEdgeHandle[] corners, Func<HalfEdgeMesh.HalfEdgeHandle, Color32> read )
    {
        var values = corners.Select( c => read( c ) ).Distinct().ToArray();
        return values.Length == 1 ? (Vector4)values[0].ToColor() : null;
    }

    internal static Vector3 Half( string size )
    {
        var s = McpHelpers.OptionalPoint( "size", size, "100,100,100" ) ?? new Vector3( 100 );
        McpHelpers.RequirePositive( "size", s );
        return s / 2;
    }
}
