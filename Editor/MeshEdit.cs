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

    /// <summary>The other mesh of an edit that takes two, checked: another mesh of the same scene and, when the edit removes its object, one that is only a mesh.</summary>
    internal static MeshComponent SecondMesh( MeshComponent first, SceneEditorSession session, string id, string parameter, string tool, bool removed, string instead )
    {
        var (other, otherSession) = ForEdit( id );
        if ( other == first )
            throw new Exception( $"{parameter} is the same mesh as id - {tool} takes a second mesh there" );
        if ( otherSession != session )
            throw new Exception( $"id and {parameter} are in different scenes - {tool} works on meshes in one scene" );

        var go = other.GameObject;
        if ( removed && go.Children.Count > 0 )
            throw new Exception( $"'{go.Name}' has a child ('{go.Children[0].Name}'), and {tool} removes its object - move its children elsewhere first, or {instead}" );
        if ( removed && go.Components.GetAll().FirstOrDefault( c => c != other ) is { } extra )
            throw new Exception( $"'{go.Name}' has a {extra.GetType().Name} besides its mesh, and {tool} removes its object - remove the component first, or {instead}" );

        return other;
    }

    /// <summary>
    /// Put what was built aside into a component's mesh, and remove the object that went into it (null: none), in one undo step.
    /// Returns where each face went. The mesh itself stays: it holds settings of an imported map that no copy can be given.
    /// </summary>
    internal static Dictionary<FaceHandle, FaceHandle> Replace( SceneEditorSession session, MeshComponent component, string undoName, PolygonMesh mesh, GameObject removed )
    {
        using var sceneScope = session.Scene.Push();
        var undo = session.UndoScope( undoName ).WithComponentChanges( component );
        if ( removed is not null )
            undo = undo.WithGameObjectDestructions( removed );
        using ( undo.Push() )
        {
            component.Mesh.RemoveFaces( component.Mesh.FaceHandles.ToArray() );
            component.Mesh.MergeMesh( mesh, Transform.Zero, out _, out _, out var faces );
            component.RebuildMesh();
            removed?.DestroyImmediate();
            return faces;
        }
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

        var normal = WorldNormal( mesh.Transform, local );
        var turned = mesh.Transform.Rotation * axis;
        var u = (turned - normal * turned.Dot( normal )).Normal;
        return (u, u.Cross( normal ));
    }

    internal static Vector3 WorldNormal( Transform transform, Vector3 local ) => (transform.Rotation * (local / transform.Scale)).Normal;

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

    internal static void SetTextureAxes( PolygonMesh mesh, FaceHandle face, TextureAlong along, Vector2 scale, Vector2 offset = default )
    {
        var (u, v) = TextureAxes( mesh, face, along );
        mesh.SetFaceTextureParameters( face, new Vector4( u, offset.x ), new Vector4( v, offset.y ), scale );
    }

    internal static TextureAlong AlongOf( PolygonMesh mesh, FaceHandle face )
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

    /// <summary>A side of a mesh in its own space: the way it faces (null: any) and the box it lies in (null: anywhere).</summary>
    internal readonly record struct Side( Vector3? Facing, BBox? Inside );

    static readonly (string Name, Vector3 Way)[] Ways =
        [("up", new( 0, 0, 1 )), ("down", new( 0, 0, -1 )), ("+x", new( 1, 0, 0 )), ("-x", new( -1, 0, 0 )), ("+y", new( 0, 1, 0 )), ("-y", new( 0, -1, 0 ))];

    // 5 degrees; and under 0.8 degrees between two faces the edge is a line on a flat surface
    const float SameWay = 0.99619f, Flat = 0.9999f;

    /// <summary>A direction in the words facing takes.</summary>
    internal static string Look( Vector3 n ) =>
        Ways.FirstOrDefault( w => n.Dot( w.Way ) >= SameWay ).Name ?? FormattableString.Invariant( $"{n.x:0.##},{n.y:0.##},{n.z:0.##}" );

    /// <summary>The side facing and inside ask for, or null when both are blank.</summary>
    internal static Side? SideOf( string facing, string inside )
    {
        facing = facing?.Trim() ?? "";
        if ( facing == "" && string.IsNullOrWhiteSpace( inside ) )
            return null;

        Vector3? way = null;
        if ( facing != "" && !facing.Equals( "all", StringComparison.OrdinalIgnoreCase ) )
        {
            way = Ways.FirstOrDefault( w => w.Name.Equals( facing, StringComparison.OrdinalIgnoreCase ) ) is { Name: not null } named ? named.Way
                : Vector3.TryParse( facing, System.Globalization.CultureInfo.InvariantCulture, out var given ) ? given
                : throw new Exception( $"facing '{facing}' isn't a side - give up, down, +x, -x, +y, -y, all, or a direction 'x,y,z'" );
            RequireFinite( "facing", way.Value.x, way.Value.y, way.Value.z );
            if ( way.Value.IsNearlyZero() )
                throw new Exception( "facing can't be a zero direction" );
            way = way.Value.Normal;
        }

        if ( string.IsNullOrWhiteSpace( inside ) )
            return new( way, null );

        var corners = inside.Split( ';', StringSplitOptions.RemoveEmptyEntries );
        if ( corners.Length != 2 )
            throw new Exception( $"inside '{inside}' isn't a box - give two opposite corners as 'x,y,z;x,y,z'" );
        var box = corners.Select( c => McpHelpers.Point( "inside", c ) ).ToArray();
        RequireFinite( "inside", box.SelectMany( p => new[] { p.x, p.y, p.z } ).ToArray() );
        return new( way, BBox.FromPoints( box ).Grow( 0.01f ) );
    }

    static bool Looks( PolygonMesh mesh, FaceHandle face, Vector3? way )
    {
        mesh.ComputeFaceNormal( face, out var normal );
        return way is not { } w || normal.Dot( w ) >= SameWay;
    }

    internal static FaceHandle[] FacesOn( PolygonMesh mesh, Side side ) => mesh.FaceHandles.Where( f => Looks( mesh, f, side.Facing )
        && (side.Inside is not { } box || mesh.GetFaceVertices( f ).All( v => box.Contains( mesh.GetVertexPosition( v ) ) )) ).ToArray();

    /// <summary>The rim of a side: edges where one of its faces meets one that isn't. With no direction, every edge its two faces meet in at an angle.</summary>
    internal static HalfEdgeHandle[] EdgesOn( PolygonMesh mesh, Side side ) => Edges( mesh ).Where( e =>
    {
        mesh.GetFacesConnectedToEdge( e, out var a, out var b );
        if ( mesh.IsEdgeOpen( e ) || !a.IsValid || !b.IsValid )
            return false;

        mesh.ComputeFaceNormal( a, out var normalA );
        mesh.ComputeFaceNormal( b, out var normalB );
        return normalA.Dot( normalB ) < Flat && (side.Facing is null || Looks( mesh, a, side.Facing ) != Looks( mesh, b, side.Facing )) && Within( mesh, side, e );
    } ).ToArray();

    /// <summary>Whether an edge lies wholly in a side's box, when it has one.</summary>
    internal static bool Within( PolygonMesh mesh, Side side, HalfEdgeHandle e )
    {
        mesh.GetEdgeVertices( e, out var from, out var to );
        return side.Inside is not { } box || box.Contains( mesh.GetVertexPosition( from ) ) && box.Contains( mesh.GetVertexPosition( to ) );
    }

    /// <summary>The faces an edit works on: by index, or by side.</summary>
    internal static FaceHandle[] Faces( PolygonMesh mesh, int[] indices, string facing, string inside ) =>
        OneSide( "faces", indices, facing, inside ) is not { } side ? Faces( mesh, indices ) : FacesOn( mesh, side ) is { Length: > 0 } picked ? picked : throw NoneOn( mesh, side );

    internal static HalfEdgeHandle[] Edges( PolygonMesh mesh, int[] indices, string facing, string inside ) =>
        OneSide( "edges", indices, facing, inside ) is not { } side ? Edges( mesh, indices ) : EdgesOn( mesh, side ) is { Length: > 0 } picked ? picked : throw NoneOn( mesh, side );

    static Side? OneSide( string list, int[] indices, string facing, string inside )
    {
        var side = SideOf( facing, inside );
        if ( side is null == (indices is null or []) )
            throw new Exception( side is null ? $"Give {list} as indices from mesh_get_info, or pick them with facing or inside" : $"Give {list}, or facing and inside, not both" );
        return side;
    }

    /// <summary>Why a side picked nothing, with what the mesh has instead.</summary>
    internal static Exception NoneOn( PolygonMesh mesh, Side side )
    {
        var there = FacesOn( mesh, side with { Inside = null } ).Length;
        if ( there == 0 )
        {
            var ways = mesh.FaceHandles.Select( f =>
            {
                mesh.ComputeFaceNormal( f, out var n );
                return Look( n );
            } ).Distinct().ToArray();
            return new( $"No face of the mesh faces that way within 5 degrees, in the object's own space - its faces look {string.Join( "; ", ways.Take( 16 ) )}{(ways.Length > 16 ? $" and {ways.Length - 16} more ways" : "")}" );
        }

        var bounds = mesh.CalculateBounds();
        return new( side.Inside is null || FacesOn( mesh, side ).Length > 0
            ? "The faces there meet no other face at an angle, so there is no edge to pick - open edges and edges on a flat surface are left out; give edges by index for those"
            : $"Nothing to pick on that side lies wholly in the box - inside is in the object's own space, where the mesh runs from {bounds.Mins} to {bounds.Maxs}" );
    }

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
