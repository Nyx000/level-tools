using System;
using System.Collections.Generic;
using System.Linq;
using Editor;
using HalfEdgeMesh;
using Sandbox;
using Sandbox.Helpers;
using static LevelTools.McpHelpers;

namespace LevelTools;

internal readonly record struct MeshCounts( int Faces, int Vertices, int Edges );

/// <summary>Which of the object's axes a texture's U runs along; Default is the engine's grid axes.</summary>
public enum TextureAlong { Default, X, Y, Z }

internal readonly record struct CreateOptions( string Angles, float TextureScale, TextureAlong Along, float Smoothing,
    MeshComponent.CollisionType Collision, string Color, string Offset );

internal static class MeshEdit
{
    internal const string DefaultMaterial = "materials/dev/reflectivity_30.vmat";

    internal static MeshComponent ForRead( string id )
    {
        var go = FindByGuid( id );
        var mesh = go.Components.Get<MeshComponent>( FindMode.EverythingInSelf )
            ?? throw new Exception( $"'{go.Name}' has no MeshComponent - the mesh_create tools make one" );

        if ( mesh.Mesh is null )
            throw new Exception( $"'{go.Name}' has a MeshComponent with no mesh in it - make one with the mesh_create tools" );

        return mesh;
    }

    internal static (MeshComponent Mesh, SceneEditorSession Session) ForEdit( string id )
    {
        var mesh = ForRead( id );

        // A disabled MeshComponent builds no model, so an edit could be neither seen nor collided with
        if ( !mesh.Active )
            throw new Exception( $"'{mesh.GameObject.Name}' is disabled - enable it with set_game_object before editing it" );

        return (mesh, SessionOf( mesh.GameObject ));
    }

    /// <summary>
    /// Run an edit with the component snapshot the engine's own mesh tools take, so undo and redo
    /// restore the whole mesh and find the component by id themselves. When the edit throws or
    /// succeeded says it failed, the entry this call recorded is restored and removed and the redo
    /// history it cleared is put back, so the mesh and both undo stacks are as they were - only then
    /// does this return or rethrow. If that can't be done (no entry was recorded, or restoring it
    /// threw) it throws instead, saying the mesh may be partly changed. Refuse predictable failures
    /// before calling this, so they never touch the undo history.
    /// </summary>
    internal static T Edit<T>( SceneEditorSession session, MeshComponent component, string undoName, Func<PolygonMesh, T> edit, Func<T, bool> succeeded = null, Action rebuilt = null )
    {
        var history = session.UndoSystem;
        history.Back.TryPeek( out var before );
        var redo = history.Forward.ToArray();
        var unsaved = session.HasUnsavedChanges;
        T result;

        try
        {
            using var sceneScope = session.Scene.Push();
            using var undoScope = session.UndoScope( undoName ).WithComponentChanges( component ).Push();

            result = edit( component.Mesh );
            component.RebuildMesh();
            rebuilt?.Invoke();
        }
        catch ( Exception e )
        {
            RollBack( session, before, redo, unsaved, $"{undoName} failed ({e.Message})", e );
            throw;
        }

        if ( succeeded?.Invoke( result ) == false )
            RollBack( session, before, redo, unsaved, $"{undoName} was refused", null );

        return result;
    }

    static void RollBack( SceneEditorSession session, UndoSystem.Entry before, UndoSystem.Entry[] redo, bool unsaved, string failure, Exception cause )
    {
        var history = session.UndoSystem;

        // When the scope's snapshot throws it records nothing, and the top entry is then the user's own
        if ( !history.Back.TryPeek( out var failed ) || ReferenceEquals( failed, before ) )
            throw new Exception( $"{failure} and recorded no undo entry to roll back with, so the mesh may be partly changed - check it with mesh_get_info", cause );

        // Not UndoSystem.Undo(): it logs and swallows a failed restore, and would leave the failed edit on the redo stack
        try
        {
            failed.Undo();
        }
        catch ( Exception e )
        {
            throw new Exception( $"{failure}, and rolling it back failed ({e.Message}), so the mesh may be partly changed - the edit stays on the undo stack; check the mesh with mesh_get_info", cause ?? e );
        }

        history.Back.Pop();

        // Recording the failed edit cleared the redo history; with the mesh restored those entries apply again
        history.Forward.Clear();
        foreach ( var entry in redo.Reverse() )
            history.Forward.Push( entry );

        // Recording it also marked the scene unsaved
        if ( !unsaved )
            session.HasUnsavedChanges = false;
    }

    internal static MeshComponent Create( string name, string position, string material, Vector3[] vertices, int[][] faces, string parent, CreateOptions options )
    {
        var at = OptionalPoint( "position", position, "the origin" ) ?? Vector3.Zero;
        RequireFinite( "position", at.x, at.y, at.z );
        var turn = OptionalVector<Angles>( "angles", options.Angles, "no rotation" ) ?? default;
        RequireFinite( "angles", turn.pitch, turn.yaw, turn.roll );
        RequireFinite( "textureScale", options.TextureScale );
        if ( options.TextureScale <= 0 )
            throw new Exception( $"textureScale {options.TextureScale} must be above 0 - the editor's default is 0.25" );
        RequireSmoothing( options.Smoothing );
        var offset = OptionalVector<Vector2>( "textureOffset", options.Offset, "0,0" ) ?? default;
        RequireFinite( "textureOffset", offset.x, offset.y );
        var tint = string.IsNullOrWhiteSpace( options.Color ) ? Color.White : ColorOf( options.Color );
        // a number binds to the enum unchecked, and one with no shape behind it would be a mesh that reports collision and has none
        if ( !Enum.IsDefined( options.Collision ) )
            throw new Exception( $"collision {(int)options.Collision} is not one of {string.Join( ", ", Enum.GetNames<MeshComponent.CollisionType>() )}" );

        var (session, parentGo) = CreationTarget( parent );
        var mat = LoadMaterial( material );

        var mesh = new PolygonMesh();
        var handles = mesh.AddVertices( vertices );
        // Built before the object and its undo step exist, so a face the engine refuses leaves nothing behind
        for ( var f = 0; f < faces.Length; f++ )
        {
            var face = mesh.AddFace( faces[f].Select( i => handles[i] ).ToArray() );
            if ( !face.IsValid )
                throw new Exception( $"The engine couldn't add face {f} ({string.Join( ",", faces[f] )}), so nothing was made - at one of its corners the faces before it meet only at that point, or already close round it. If the face order is yours, list each face after one it shares an edge with" );
            mesh.SetFaceMaterial( face, mat );
        }

        using var sceneScope = session.Scene.Push();
        using var undoScope = session.UndoScope( $"Create {name}" ).WithGameObjectCreations().Push();

        // The same setup as the editor's block tool (PrimitiveTool.Create)
        var go = CreateObject( name, at, parentGo, turn.ToRotation() );
        go.IsStatic = true;

        // The mesh has to know its place before its textures are laid out, or each would start at its own centre
        mesh.SetTransform( go.WorldTransform );
        foreach ( var face in mesh.FaceHandles )
            SetTextureAxes( mesh, face, options.Along, options.TextureScale, offset );

        var component = go.Components.Create<MeshComponent>( false );
        component.Mesh = mesh;
        component.SmoothingAngle = options.Smoothing;
        component.Collision = options.Collision;
        component.Color = tint;
        component.Enabled = true;

        return component;
    }

    internal static Color ColorOf( string text ) =>
        Color.Parse( text ) ?? throw new Exception( $"'{text}' isn't a colour - give 'r,g,b,a' as 0-1 floats, '#rrggbb' or a name" );

    // A dictionary, so a create can add what only it knows
    internal static Dictionary<string, object> Created( MeshComponent component )
    {
        var go = component.GameObject;
        return new() { ["Id"] = go.Id, ["Name"] = go.Name, ["Parent"] = ParentOf( go ), ["Position"] = component.WorldPosition, ["Mesh"] = Counts( component.Mesh ) };
    }

    /// <summary>Most indices a result lists, beside a ...Total with the full count, so a large edit's reply stays short.</summary>
    internal const int MostListed = 64;

    internal static int[] Capped( int[] all ) => all.Take( MostListed ).ToArray();

    internal static void RequireSmoothing( float angle )
    {
        RequireFinite( "smoothing", angle );
        if ( angle < 0 || angle > 180 )
            throw new Exception( $"smoothing {angle} must be 0 to 180 degrees - the editor's default is 40" );
    }

    // A missing path loads as the error material instead of failing, so check the file first
    internal static Material LoadMaterial( string path )
    {
        if ( string.IsNullOrWhiteSpace( path ) || !Sandbox.FileSystem.Mounted.FileExists( path ) && !Sandbox.FileSystem.Mounted.FileExists( path + "_c" ) )
        {
            throw new Exception( AssetSystem.FindByPath( path ) is not null
                ? $"Material '{path}' is listed, but its compiled file isn't mounted in this project - pick another, or install its package"
                : $"No material '{path}' - find materials with asset_search with type 'vmat'" );
        }

        return Material.Load( path );
    }

    // The engine's grid: PolygonMesh.ComputeTextureAxes and its tables are private
    static readonly (Vector3 Normal, Vector3 U, Vector3 V)[] GridAxes =
    [
        (new( 0, 0, 1 ), new( 1, 0, 0 ), new( 0, -1, 0 )),
        (new( 0, 0, -1 ), new( 1, 0, 0 ), new( 0, -1, 0 )),
        (new( 0, -1, 0 ), new( 1, 0, 0 ), new( 0, 0, -1 )),
        (new( 0, 1, 0 ), new( -1, 0, 0 ), new( 0, 0, -1 )),
        (new( -1, 0, 0 ), new( 0, -1, 0 ), new( 0, 0, -1 )),
        (new( 1, 0, 0 ), new( 0, 1, 0 ), new( 0, 0, -1 )),
    ];

    /// <summary>U along one of the object's axes, in the face's plane and in world space; null on a face that looks along it.</summary>
    internal static (Vector3 U, Vector3 V)? AxesAlong( PolygonMesh mesh, FaceHandle face, TextureAlong along )
    {
        var axis = along switch { TextureAlong.X => new Vector3( 1, 0, 0 ), TextureAlong.Y => new Vector3( 0, 1, 0 ), _ => new Vector3( 0, 0, 1 ) };
        mesh.ComputeFaceNormal( face, out var local );
        if ( MathF.Abs( local.Dot( axis ) ) > 0.99f )
            return null;

        var (rotation, scale) = (mesh.Transform.Rotation, mesh.Transform.Scale);
        var normal = (rotation * (local / scale)).Normal;
        var turned = rotation * axis;
        var u = (turned - normal * turned.Dot( normal )).Normal;
        return (u, u.Cross( normal ));
    }

    // The grid axes of the face's local normal turn with the object, so equally turned neighbours share one grid
    static (Vector3 U, Vector3 V) TextureAxes( PolygonMesh mesh, FaceHandle face, TextureAlong along )
    {
        if ( along != TextureAlong.Default && AxesAlong( mesh, face, along ) is { } axes )
            return axes;

        // On a 45 degree face the engine picks the last of equals, MaxBy the first
        mesh.ComputeFaceNormal( face, out var normal );
        var (_, u, v) = Enumerable.Reverse( GridAxes ).MaxBy( x => x.Normal.Dot( normal ) );
        return (mesh.Transform.Rotation * u, mesh.Transform.Rotation * v);
    }

    static void SetTextureAxes( PolygonMesh mesh, FaceHandle face, TextureAlong along, Vector2 scale, Vector2 offset = default )
    {
        var (u, v) = TextureAxes( mesh, face, along );
        mesh.SetFaceTextureParameters( face, new Vector4( u, offset.x ), new Vector4( v, offset.y ), scale );
    }

    static TextureAlong AlongOf( PolygonMesh mesh, FaceHandle face )
    {
        mesh.GetFaceTextureParameters( face, out var u, out _, out _ );
        return Enum.GetValues<TextureAlong>().FirstOrDefault( x => MathF.Abs( TextureAxes( mesh, face, x ).U.Dot( ((Vector3)u).Normal ) ) > 0.999f );
    }

    /// <summary>
    /// Texture new faces as the face each grew out of, where the engine lays them on the world grid at scale 0.25: its whole
    /// projection where both look the same way, else its scale and the axis rule its U follows. A neighbour not in
    /// lastChoice is the better source: an extrusion's side continues the face it stands on, not the face that moved.
    /// </summary>
    internal static void CarryTexture( PolygonMesh mesh, IEnumerable<FaceHandle> added, IEnumerable<FaceHandle> lastChoice = null )
    {
        var left = (added ?? []).Where( f => f.IsValid ).ToHashSet();
        var late = (lastChoice ?? []).ToHashSet();

        while ( left.Count > 0 )
        {
            var found = left.Select( f => (Face: f, Source: Neighbours( mesh, f ).Where( n => !left.Contains( n ) ).OrderBy( late.Contains ).FirstOrDefault()) )
                .Where( x => x.Source.IsValid ).ToArray();
            if ( found.Length == 0 )
                return;

            foreach ( var (face, source) in found )
            {
                mesh.GetFaceTextureParameters( source, out var u, out var v, out var scale );
                mesh.ComputeFaceNormal( face, out var normal );
                mesh.ComputeFaceNormal( source, out var sourceNormal );

                if ( normal.Dot( sourceNormal ) > 0.9999f )
                    mesh.SetFaceTextureParameters( face, u, v, scale );
                else
                    SetTextureAxes( mesh, face, AlongOf( mesh, source ), scale );

                left.Remove( face );
            }
        }
    }

    internal static List<FaceHandle> Neighbours( PolygonMesh mesh, FaceHandle face ) => mesh.GetFacesConnectedToFace( face, out var faces ) ? faces : [];

    /// <summary>One half-edge per edge, the lower index of the pair - the index get_info shows.</summary>
    internal static IEnumerable<HalfEdgeHandle> Edges( PolygonMesh mesh ) => mesh.HalfEdgeHandles.Where( h => FullEdge( mesh, h ) == h );

    /// <summary>The half-edge an edge is known by: the lower index of the pair, as the engine's own full-edge lookup picks.</summary>
    internal static HalfEdgeHandle FullEdge( PolygonMesh mesh, HalfEdgeHandle h )
    {
        var opposite = mesh.GetOppositeHalfEdge( h );
        return opposite.IsValid && opposite.Index < h.Index ? opposite : h;
    }

    internal static int[] Indices( IEnumerable<FaceHandle> faces ) => faces?.Where( f => f.IsValid ).Select( f => f.Index ).ToArray() ?? [];

    internal static Exception Refused( string what ) =>
        new( $"The engine couldn't {what}. The mesh is unchanged - check the indices with mesh_get_info" );

    internal static MeshCounts Counts( PolygonMesh mesh ) => new( mesh.FaceHandles.Count(), mesh.VertexHandles.Count(), Edges( mesh ).Count() );

    internal static FaceHandle[] Faces( PolygonMesh mesh, int[] indices ) => Handles( indices, "face", mesh.FaceHandleFromIndex, h => h.IsValid );

    internal static FaceHandle[] FacesOrAll( PolygonMesh mesh, int[] indices ) => indices is { Length: > 0 } ? Faces( mesh, indices ) : mesh.FaceHandles.ToArray();

    internal static VertexHandle[] Vertices( PolygonMesh mesh, int[] indices ) => Handles( indices, "vertex", mesh.VertexHandleFromIndex, h => h.IsValid );

    // The engine matches its results against full edges, and would act twice on an edge given by both halves
    internal static HalfEdgeHandle[] Edges( PolygonMesh mesh, int[] indices ) =>
        Handles( indices, "edge", mesh.HalfEdgeHandleFromIndex, h => h.IsValid ).Select( h => FullEdge( mesh, h ) ).DistinctBy( h => h.Index ).ToArray();

    // The mesh tool files import only MeshEdit statically, so they reach the shared check through here
    internal static void RequireFinite( string name, params float[] values ) => McpHelpers.RequireFinite( name, values );

    static T[] Handles<T>( int[] indices, string kind, Func<int, T> fromIndex, Func<T, bool> isValid )
    {
        if ( indices is null || indices.Length == 0 )
            throw new Exception( $"Give at least one {kind} index - mesh_get_info lists them" );

        return indices.Distinct().Select( i =>
        {
            var handle = i >= 0 ? fromIndex( i ) : default;
            return i >= 0 && isValid( handle ) ? handle : throw new Exception( $"The mesh has no {kind} {i} - mesh_get_info lists its {kind} indices" );
        } ).ToArray();
    }
}
