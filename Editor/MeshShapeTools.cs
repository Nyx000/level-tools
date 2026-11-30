using System;
using System.Collections.Generic;
using System.Linq;
using Editor.Mcp;
using Editor.MeshEditor;
using Sandbox;
using static LevelTools.MeshEdit;
using static LevelTools.MeshTools;

namespace LevelTools;

[McpToolset( "mesh" )]
public static class MeshShapeTools
{
    /// <summary>
    /// Create a game object with a staircase MeshComponent filling size and centred on position, the shape the
    /// editor's Stairs tool makes: equal steps climbing toward +x, solid sides and back, open underneath. The sides
    /// are one face a step, so their edges are open too. A step is size.z / steps high; a player climbs one no higher
    /// than its StepHeight (player_fits; returned in world units). As made, with step i counted from the bottom, faces 4i to 4i+3 are its tread,
    /// riser, -y side and +y side, and face 4*steps the back. The user can undo this. Returns the new object's id, the
    /// StepHeight, and in world space Bottom, the foot of the first riser, and Top, the middle of the top tread, both
    /// midway across: a route for player_drive, or where a landing or the next flight meets it.
    /// </summary>
    /// <param name="name">Name for the new object.</param>
    /// <param name="position">World position of the staircase's centre as 'x,y,z'.</param>
    /// <param name="size">Run along x, width along y and rise along z as 'x,y,z'. Default 100,100,100.</param>
    /// <param name="steps">Number of steps, 2 to 64.</param>
    /// <param name="material">Material asset path, from asset_search with type 'vmat'.</param>
    /// <param name="parent">Parent game object id in the active scene, from scene_tree or find_game_objects. Empty puts the new object at the scene root. Position and angles stay in world space: the object keeps its world transform under the parent.</param>
    /// <param name="angles">World rotation as 'pitch,yaw,roll'. Empty means no rotation. The texture axes turn with the object.</param>
    /// <param name="textureScale">Texture scale of every face, in units per texel.</param>
    /// <param name="textureAlong">Axis of the object the texture's U follows on the faces that contain it, for planks, beams and posts; faces looking along it keep the default.</param>
    /// <param name="smoothing">Shade edges smooth up to this angle in degrees, 0 to 180. About 5 keeps the flat faces beside a rounded bevel flat.</param>
    /// <param name="collision">Mesh, as the editor's block tool; Hull, Sphere or Capsule fit a simpler shape (a hull closes doorways and arches); None for decoration: traces and bodies pass through it, and it is left out of the navmesh and of the collision scenecompile_run welds.</param>
    /// <param name="color">Tint of the whole mesh as 'r,g,b,a' (0-1 floats), '#rrggbb' or a name like 'red'. Empty is white, no tint.</param>
    /// <param name="textureOffset">Where the texture starts, as 'u,v' in texels, on every face. Empty is 0,0: the world origin, so neighbours line up.</param>
    [McpTool( "mesh_create_stairs" )]
    public static object CreateStairs( string name = "Stairs", string position = "", string size = "",
        [Sandbox.Range( 2, 64 )] int steps = 8, string material = DefaultMaterial, string parent = "",
        string angles = "", float textureScale = 0.25f, TextureAlong textureAlong = TextureAlong.Default, float smoothing = 40f,
        MeshComponent.CollisionType collision = MeshComponent.CollisionType.Mesh, string color = "", string textureOffset = "" )
    {
        var builder = new StairsPrimitive { NumberOfSteps = steps, AlignToCamera = false };
        var h = Half( size );
        var made = FromPrimitive( builder, h * 2, name, position, material, parent, new( angles, textureScale, textureAlong, smoothing, collision, color, textureOffset ) );
        var world = made.WorldTransform;
        var result = Created( made );
        // In world units, as Bottom and Top are: the object can be scaled
        result["StepHeight"] = h.z * 2 / steps * world.Scale.z;
        result["Bottom"] = world.PointToWorld( new Vector3( -h.x, 0, -h.z ) );
        result["Top"] = world.PointToWorld( new Vector3( h.x - h.x / steps, 0, h.z ) );
        return result;
    }

    /// <summary>
    /// Create a game object with a closed wall MeshComponent centred on position with a doorway through it along x,
    /// the shape the editor's Doorway tool makes: the opening stands on the wall's base, midway along y. As made, the
    /// faces are the -x side's pieces (four, and the head's: one, or with an arch archSegments + 1), the same on the +x
    /// side, two on each end, three on top, two underneath, then RevealFaces: the -y and +y jambs and the head, one face
    /// or one an arch segment, looking into the opening. The user can undo this. Returns the new object's id, Opening,
    /// the world axis-aligned bounds (Mins, Maxs) of the opening's box: exact when the doorway is turned in steps of 90
    /// degrees, larger and taking in wall at other angles; with an arch it runs to the apex at full width - for
    /// player_fits, a door or a frame. And RevealFaces, to paint or trim the reveal with mesh_set_face_material.
    /// </summary>
    /// <param name="name">Name for the new object.</param>
    /// <param name="position">World position of the wall's centre as 'x,y,z'.</param>
    /// <param name="size">Wall thickness along x, length along y and height along z as 'x,y,z'. Default 16,128,128.</param>
    /// <param name="doorWidth">Width of the opening, less than the wall's length.</param>
    /// <param name="doorHeight">Height of the opening to its highest point, less than the wall's height.</param>
    /// <param name="archHeight">How much of the opening's height is a half-ellipse arch, less than doorHeight. 0 is a flat top.</param>
    /// <param name="archSegments">Segments around the arch, 2 to 32.</param>
    /// <param name="material">Material asset path, from asset_search with type 'vmat'.</param>
    /// <param name="parent">Parent game object id in the active scene, from scene_tree or find_game_objects. Empty puts the new object at the scene root. Position and angles stay in world space: the object keeps its world transform under the parent.</param>
    /// <param name="angles">World rotation as 'pitch,yaw,roll'. Empty means no rotation. The texture axes turn with the object.</param>
    /// <param name="textureScale">Texture scale of every face, in units per texel.</param>
    /// <param name="textureAlong">Axis of the object the texture's U follows on the faces that contain it, for planks, beams and posts; faces looking along it keep the default.</param>
    /// <param name="smoothing">Shade edges smooth up to this angle in degrees, 0 to 180. About 5 keeps the flat faces beside a rounded bevel flat.</param>
    /// <param name="collision">Mesh, as the editor's block tool; Hull, Sphere or Capsule fit a simpler shape (a hull closes doorways and arches); None for decoration: traces and bodies pass through it, and it is left out of the navmesh and of the collision scenecompile_run welds.</param>
    /// <param name="color">Tint of the whole mesh as 'r,g,b,a' (0-1 floats), '#rrggbb' or a name like 'red'. Empty is white, no tint.</param>
    /// <param name="textureOffset">Where the texture starts, as 'u,v' in texels, on every face. Empty is 0,0: the world origin, so neighbours line up.</param>
    [McpTool( "mesh_create_doorway" )]
    public static object CreateDoorway( string name = "Doorway", string position = "", string size = "", float doorWidth = 56f, float doorHeight = 112f,
        float archHeight = 0f, [Sandbox.Range( 2, 32 )] int archSegments = 8, string material = DefaultMaterial, string parent = "",
        string angles = "", float textureScale = 0.25f, TextureAlong textureAlong = TextureAlong.Default, float smoothing = 40f,
        MeshComponent.CollisionType collision = MeshComponent.CollisionType.Mesh, string color = "", string textureOffset = "" )
    {
        // Below this the engine's builder clamps the opening, or builds nothing, without a word
        const float least = 0.1f;

        var s = McpHelpers.OptionalPoint( "size", size, "16,128,128" ) ?? new Vector3( 16, 128, 128 );
        McpHelpers.RequirePositive( "size", s );
        RequireFinite( "doorWidth, doorHeight and archHeight", doorWidth, doorHeight, archHeight );
        if ( s.x < least )
            throw new Exception( $"size {s} is too thin - keep x, the wall's thickness, at {least} or more" );
        if ( doorWidth < least || doorWidth > s.y - 2 * least )
            throw new Exception( $"doorWidth {doorWidth} doesn't fit a {s.y} long wall - keep it {least} to {s.y - 2 * least}, or give a larger size" );
        if ( doorHeight < least || doorHeight > s.z - least )
            throw new Exception( $"doorHeight {doorHeight} doesn't fit a {s.z} high wall - keep it {least} to {s.z - least}, or give a larger size" );
        if ( archHeight < 0 || archHeight > doorHeight - least )
            throw new Exception( $"archHeight {archHeight} is part of the opening's height - keep it 0 to {doorHeight - least}" );

        var builder = new DoorwayPrimitive { DoorWidth = doorWidth, DoorHeight = doorHeight, ArchHeight = archHeight, ArchSegments = archSegments, AlignToCamera = false };
        var made = FromPrimitive( builder, s, name, position, material, parent, new( angles, textureScale, textureAlong, smoothing, collision, color, textureOffset ) );

        // The builder adds the jambs and then the head (one face, or one an arch segment) last
        var opening = BBox.FromPositionAndSize( new Vector3( 0, 0, doorHeight / 2 - s.z / 2 ), new Vector3( s.x, doorWidth, doorHeight ) );
        var corners = opening.Corners.Select( c => made.WorldTransform.PointToWorld( c ) ).ToArray();
        var faces = made.Mesh.FaceHandles.Select( f => f.Index ).ToArray();
        var result = Created( made );
        var box = BBox.FromPoints( corners );
        result["Opening"] = new { box.Mins, box.Maxs };
        result["RevealFaces"] = faces[^(2 + (archHeight > 0 ? archSegments : 1))..];
        return result;
    }

    /// <summary>
    /// Create a game object with a closed sphere MeshComponent centred on position: rings of quads with a triangle
    /// fan at each pole. Different sizes make an ellipsoid. As made, face i*rings + b lies in segment i, counted from +x
    /// toward +y, and band b from the top: 0 and rings-1 are the pole triangles. The user can undo this. Returns the new object's id.
    /// </summary>
    /// <param name="name">Name for the new object.</param>
    /// <param name="position">World position of the sphere's centre as 'x,y,z'.</param>
    /// <param name="size">Diameter along x, y and z as 'x,y,z'. Default 100,100,100.</param>
    /// <param name="segments">Sides around the z axis, 3 to 64.</param>
    /// <param name="rings">Bands from pole to pole, 2 to 32.</param>
    /// <param name="material">Material asset path, from asset_search with type 'vmat'.</param>
    /// <param name="parent">Parent game object id in the active scene, from scene_tree or find_game_objects. Empty puts the new object at the scene root. Position and angles stay in world space: the object keeps its world transform under the parent.</param>
    /// <param name="angles">World rotation as 'pitch,yaw,roll'. Empty means no rotation. The texture axes turn with the object.</param>
    /// <param name="textureScale">Texture scale of every face, in units per texel.</param>
    /// <param name="textureAlong">Axis of the object the texture's U follows on the faces that contain it, for planks, beams and posts; faces looking along it keep the default.</param>
    /// <param name="smoothing">Shade edges smooth up to this angle in degrees, 0 to 180. About 5 keeps the flat faces beside a rounded bevel flat.</param>
    /// <param name="collision">Mesh, as the editor's block tool; Hull, Sphere or Capsule fit a simpler shape (a hull closes doorways and arches); None for decoration: traces and bodies pass through it, and it is left out of the navmesh and of the collision scenecompile_run welds.</param>
    /// <param name="color">Tint of the whole mesh as 'r,g,b,a' (0-1 floats), '#rrggbb' or a name like 'red'. Empty is white, no tint.</param>
    /// <param name="textureOffset">Where the texture starts, as 'u,v' in texels, on every face. Empty is 0,0: the world origin, so neighbours line up.</param>
    [McpTool( "mesh_create_sphere" )]
    public static object CreateSphere( string name = "Sphere", string position = "", string size = "",
        [Sandbox.Range( 3, 64 )] int segments = 16, [Sandbox.Range( 2, 32 )] int rings = 8, string material = DefaultMaterial, string parent = "",
        string angles = "", float textureScale = 0.25f, TextureAlong textureAlong = TextureAlong.Default, float smoothing = 40f,
        MeshComponent.CollisionType collision = MeshComponent.CollisionType.Mesh, string color = "", string textureOffset = "" )
    {
        var h = Half( size );

        // The poles first, then the circles between the rings, from the top down
        var vertices = new List<Vector3> { new( 0, 0, h.z ), new( 0, 0, -h.z ) };
        for ( var ring = 1; ring < rings; ring++ )
        {
            var down = MathF.PI * ring / rings;
            for ( var i = 0; i < segments; i++ )
            {
                var around = MathF.Tau * i / segments;
                vertices.Add( new Vector3( MathF.Sin( down ) * MathF.Cos( around ), MathF.Sin( down ) * MathF.Sin( around ), MathF.Cos( down ) ) * h );
            }
        }

        int At( int circle, int i ) => 2 + circle * segments + i % segments;

        var faces = new List<int[]>();
        for ( var i = 0; i < segments; i++ )
        {
            faces.Add( [0, At( 0, i ), At( 0, i + 1 )] );
            for ( var circle = 0; circle < rings - 2; circle++ )
                faces.Add( [At( circle, i ), At( circle + 1, i ), At( circle + 1, i + 1 ), At( circle, i + 1 )] );
            faces.Add( [1, At( rings - 2, i + 1 ), At( rings - 2, i )] );
        }

        return Created( Create( name, position, material, vertices.ToArray(), faces.ToArray(), parent, new( angles, textureScale, textureAlong, smoothing, collision, color, textureOffset ) ) );
    }

    const int MaxPoints = 4096;

    /// <summary>
    /// Create a game object with a MeshComponent from your own points and faces, for a shape the other mesh_create tools
    /// don't make: a moulding, skirting or cornice profile, a sill, a hip roof, a ramp that narrows. Use a primitive when one
    /// fits: it needs no points and states its own order. Vertices are local to the object, around position. Each face lists
    /// vertex indices counter-clockwise seen from the side it faces, so on a closed shape every face winds counter-clockwise
    /// seen from outside, as the block's do. Indices follow the order given: face i is faces[i], vertex i is vertices[i], and
    /// edge 2k is the k-th distinct edge met walking the faces in order, each from corner j to j+1. Refused before anything
    /// is made: an index out of range, a face with fewer than three or repeated corners or no area, the same face twice, a
    /// vertex no face uses, two vertices at one point, an edge
    /// on more than two faces, and two faces running a shared edge the same way (one is wound backwards). A face the engine
    /// can't join on is refused too, with nothing left behind. Returns what the other creates return, plus OpenEdges: edges
    /// with a face on one side only, 0 for a closed shape, and OpenEdgeIndices (the first 64; OpenEdgeIndicesTotal counts
    /// them all) for mesh_thicken_faces, mesh_extend_edges or mesh_bridge_edges. The user can undo this.
    /// </summary>
    /// <param name="vertices">Corner positions as 'x,y,z', local to the object.</param>
    /// <param name="faces">Each face as a list of vertex indices, counter-clockwise seen from the side it faces, e.g. [[0,1,2,3],[3,2,5,4]].</param>
    /// <param name="name">Name for the new object.</param>
    /// <param name="position">World position of the object's origin, the local 0,0,0 of vertices, as 'x,y,z'.</param>
    /// <param name="material">Material asset path for every face, from asset_search with type 'vmat'.</param>
    /// <param name="parent">Parent game object id in the active scene, from scene_tree or find_game_objects. Empty puts the new object at the scene root. Position and angles stay in world space: the object keeps its world transform under the parent.</param>
    /// <param name="angles">World rotation as 'pitch,yaw,roll'. Empty means no rotation. The texture axes turn with the object.</param>
    /// <param name="textureScale">Texture scale of every face, in units per texel.</param>
    /// <param name="textureAlong">Axis of the object the texture's U follows on the faces that contain it, for planks, beams and posts; faces looking along it keep the default.</param>
    /// <param name="smoothing">Shade edges smooth up to this angle in degrees, 0 to 180. About 5 keeps the flat faces beside a rounded bevel flat.</param>
    /// <param name="collision">Mesh, as the editor's block tool; Hull, Sphere or Capsule fit a simpler shape (a hull closes doorways and arches); None for decoration: traces and bodies pass through it, and it is left out of the navmesh and of the collision scenecompile_run welds.</param>
    /// <param name="color">Tint of the whole mesh as 'r,g,b,a' (0-1 floats), '#rrggbb' or a name like 'red'. Empty is white, no tint.</param>
    /// <param name="textureOffset">Where the texture starts, as 'u,v' in texels, on every face. Empty is 0,0: the world origin, so neighbours line up.</param>
    [McpTool( "mesh_create" )]
    public static object CreateFromPoints( string[] vertices, int[][] faces, string name = "Mesh", string position = "", string material = DefaultMaterial,
        string parent = "", string angles = "", float textureScale = 0.25f, TextureAlong textureAlong = TextureAlong.Default, float smoothing = 40f,
        MeshComponent.CollisionType collision = MeshComponent.CollisionType.Mesh, string color = "", string textureOffset = "" )
    {
        var points = (vertices ?? []).Select( ( v, i ) => McpHelpers.Point( $"vertices[{i}]", v ) ).ToArray();
        foreach ( var p in points ) RequireFinite( "vertices", p.x, p.y, p.z );
        if ( points.Length < 3 ) throw new Exception( $"Give at least three vertices, as 'x,y,z' - there are {points.Length}" );
        if ( faces is not { Length: > 0 } ) throw new Exception( "Give at least one face, as a list of vertex indices" );

        // every pair is compared below, so the count is capped where that is still instant
        if ( points.Length > MaxPoints ) throw new Exception( $"{points.Length} vertices is over the {MaxPoints} limit - make it as several meshes" );
        for ( var i = 0; i < points.Length; i++ )
            for ( var j = i + 1; j < points.Length; j++ )
                if ( (points[i] - points[j]).Length < 0.001f )
                    throw new Exception( $"Vertices {i} and {j} are both at {points[i]} - give each point once and use its index in every face that meets there" );

        for ( var f = 0; f < faces.Length; f++ )
        {
            var face = faces[f] ?? [];
            if ( face.Length < 3 ) throw new Exception( $"Face {f} has {face.Length} corners - a face needs three or more" );
            var outside = face.Where( i => i < 0 || i >= points.Length ).ToArray();
            if ( outside.Length > 0 ) throw new Exception( $"Face {f} uses vertex {outside[0]}, but the vertices are 0 to {points.Length - 1}" );
            if ( face.Distinct().Count() < face.Length ) throw new Exception( $"Face {f} ({string.Join( ",", face )}) uses a vertex twice - each corner once" );

            // Newell's sum: twice the face's area along its normal, zero for corners in a line or a figure of eight
            var area = face.Select( ( a, k ) => Vector3.Cross( points[a], points[face[(k + 1) % face.Length]] ) ).Aggregate( Vector3.Zero, ( sum, c ) => sum + c );
            if ( area.Length < 0.0001f ) throw new Exception( $"Face {f} ({string.Join( ",", face )}) has no area - its corners lie in a line or cross over" );
            if ( faces.Take( f ).Select( ( other, o ) => (other, o) ).FirstOrDefault( x => x.other.Length == face.Length && !x.other.Except( face ).Any() ) is { other: not null } twin )
                throw new Exception( $"Faces {twin.o} and {f} have the same corners - list each face once" );
        }

        // An edge is the same both ways round; two faces share it properly only when they run it in opposite directions
        var runs = faces.SelectMany( ( face, f ) => face.Select( ( a, k ) => (From: a, To: face[(k + 1) % face.Length], Face: f) ) );
        foreach ( var edge in runs.GroupBy( e => (Math.Min( e.From, e.To ), Math.Max( e.From, e.To )) ) )
        {
            var on = edge.ToArray();
            if ( on.Length > 2 )
                throw new Exception( $"The edge between vertices {edge.Key.Item1} and {edge.Key.Item2} is on faces {string.Join( ", ", on.Select( e => e.Face ) )} - an edge borders two faces at most" );
            if ( on.Length == 2 && on[0].From == on[1].From )
                throw new Exception( $"Faces {on[0].Face} and {on[1].Face} both run the edge from vertex {on[0].From} to {on[0].To} the same way, so one is wound backwards - list each face's corners counter-clockwise seen from outside" );
        }

        var unused = Enumerable.Range( 0, points.Length ).Except( faces.SelectMany( face => face ) ).ToArray();
        if ( unused.Length > 0 ) throw new Exception( $"Vertex {unused[0]} is in no face - a loose point would stretch the mesh's bounds; leave it out" );

        var made = Create( name, position, material, points, faces, parent, new( angles, textureScale, textureAlong, smoothing, collision, color, textureOffset ) );
        var open = Edges( made.Mesh ).Where( made.Mesh.IsEdgeOpen ).Select( e => e.Index ).ToArray();
        var result = Created( made );
        result["OpenEdges"] = open.Length;
        result["OpenEdgeIndices"] = Capped( open );
        result["OpenEdgeIndicesTotal"] = open.Length;
        return result;
    }

    static MeshComponent FromPrimitive( PrimitiveBuilder builder, Vector3 size, string name, string position, string material, string parent, CreateOptions options )
    {
        var built = new PrimitiveBuilder.PolygonMesh();
        builder.SetFromBox( BBox.FromPositionAndSize( Vector3.Zero, size ) );
        builder.Build( built );

        return Create( name, position, material, built.Vertices.ToArray(), built.Faces.Select( f => f.Indices.ToArray() ).ToArray(), parent, options );
    }
}
