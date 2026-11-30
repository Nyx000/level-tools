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
    /// than its StepHeight (player_fits). The user can undo this. Returns the new object's id.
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
    [McpTool( "mesh_create_stairs" )]
    public static object CreateStairs( string name = "Stairs", string position = "", string size = "",
        [Sandbox.Range( 2, 64 )] int steps = 8, string material = DefaultMaterial, string parent = "",
        string angles = "", float textureScale = 0.25f, TextureAlong textureAlong = TextureAlong.Default, float smoothing = 40f,
        MeshComponent.CollisionType collision = MeshComponent.CollisionType.Mesh, string color = "" )
    {
        var builder = new StairsPrimitive { NumberOfSteps = steps, AlignToCamera = false };
        return FromPrimitive( builder, Half( size ) * 2, name, position, material, parent, new( angles, textureScale, textureAlong, smoothing, collision, color ) );
    }

    /// <summary>
    /// Create a game object with a closed wall MeshComponent centred on position with a doorway through it along x,
    /// the shape the editor's Doorway tool makes: the opening stands on the wall's base, midway along y. The user can
    /// undo this. Returns the new object's id.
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
    [McpTool( "mesh_create_doorway" )]
    public static object CreateDoorway( string name = "Doorway", string position = "", string size = "", float doorWidth = 56f, float doorHeight = 112f,
        float archHeight = 0f, [Sandbox.Range( 2, 32 )] int archSegments = 8, string material = DefaultMaterial, string parent = "",
        string angles = "", float textureScale = 0.25f, TextureAlong textureAlong = TextureAlong.Default, float smoothing = 40f,
        MeshComponent.CollisionType collision = MeshComponent.CollisionType.Mesh, string color = "" )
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
        return FromPrimitive( builder, s, name, position, material, parent, new( angles, textureScale, textureAlong, smoothing, collision, color ) );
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
    [McpTool( "mesh_create_sphere" )]
    public static object CreateSphere( string name = "Sphere", string position = "", string size = "",
        [Sandbox.Range( 3, 64 )] int segments = 16, [Sandbox.Range( 2, 32 )] int rings = 8, string material = DefaultMaterial, string parent = "",
        string angles = "", float textureScale = 0.25f, TextureAlong textureAlong = TextureAlong.Default, float smoothing = 40f,
        MeshComponent.CollisionType collision = MeshComponent.CollisionType.Mesh, string color = "" )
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

        return Created( Create( name, position, material, vertices.ToArray(), faces.ToArray(), parent, new( angles, textureScale, textureAlong, smoothing, collision, color ) ) );
    }

    static object FromPrimitive( PrimitiveBuilder builder, Vector3 size, string name, string position, string material, string parent, CreateOptions options )
    {
        var built = new PrimitiveBuilder.PolygonMesh();
        builder.SetFromBox( BBox.FromPositionAndSize( Vector3.Zero, size ) );
        builder.Build( built );

        return Created( Create( name, position, material, built.Vertices.ToArray(), built.Faces.Select( f => f.Indices.ToArray() ).ToArray(), parent, options ) );
    }
}
