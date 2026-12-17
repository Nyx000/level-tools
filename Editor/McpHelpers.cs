using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Editor;
using Sandbox;

namespace LevelTools;

// The first-party tools keep equivalents of these private to their own classes, so this library carries its own copy
internal static class McpHelpers
{
    internal static SceneEditorSession ActiveSession()
    {
        return SceneEditorSession.Active ?? throw new Exception( "No scene is open in the editor" );
    }

    // Undo and unsaved changes belong to the session that owns the object, not whichever tab is active
    internal static SceneEditorSession SessionOf( GameObject go )
    {
        return go.Scene?.Editor as SceneEditorSession ?? ActiveSession();
    }

    // Read-only tools also work on the running game's scene when no editor session is active
    internal static Scene ReadScene()
    {
        return SceneEditorSession.Active?.Scene ?? Game.ActiveScene ?? throw new Exception( "No scene is open in the editor" );
    }

    // Active session first, so an id shared by duplicated scenes means the object in the tab being looked at
    internal static GameObject FindByGuid( string id )
    {
        if ( !Guid.TryParse( id, out var guid ) )
            throw new Exception( $"'{id}' isn't a guid - scene_tree and find_game_objects show object ids" );

        foreach ( var session in SceneEditorSession.All.OrderBy( x => x != SceneEditorSession.Active ) )
        {
            var found = session.Scene?.Directory?.FindByGuid( guid );

            // A tool handed the scene's id would act on the whole scene. A loaded scene is in its own directory, a new one isn't
            if ( found is Scene || session.Scene?.Id == guid )
                throw new Exception( $"{guid} is the scene itself, not a game object in it - scene_tree shows object ids" );

            if ( found is not null ) return found;
        }

        throw new Exception( $"No game object {guid} in any open scene" );
    }

    // One scene only, where FindByGuid looks in every open one. argument is the one a refusal names
    internal static GameObject ObjectIn( Scene scene, string argument, Guid guid ) =>
        scene.Directory.FindByGuid( guid ) is { } go and not Scene ? go
            : throw new Exception( $"{argument}: no game object {guid} in '{scene.Name}' - find_game_objects shows the ids there" );

    // Resolved before any object or undo step exists, so a refused parent leaves nothing behind. New objects go
    // in the active scene, as the first-party create tools do, so a parent elsewhere is refused like theirs.
    internal static (SceneEditorSession Session, GameObject Parent) CreationTarget( string parent )
    {
        var session = ActiveSession();

        if ( string.IsNullOrWhiteSpace( parent ) )
            return (session, null);

        GameObject go;
        try
        {
            go = FindByGuid( parent );
        }
        catch ( Exception e )
        {
            // The lookup's message doesn't say which argument it was about; its own hint is replaced
            throw new Exception( $"parent: {e.Message.Split( " - " )[0]} - give a game object id from scene_tree or find_game_objects, or leave parent empty for the scene root", e );
        }

        if ( go.Scene != session.Scene )
            throw new Exception( $"Parent '{go.Name}' is in another open scene - switch_scene to it first" );

        return (session, go);
    }

    // new GameObject joins the pushed scene, so callers push the session's scene first. Parented before the
    // position and rotation are set, so both stay in world space with or without a parent.
    internal static GameObject CreateObject( string name, Vector3 position, GameObject parent, Rotation? rotation = null )
    {
        var go = new GameObject( true, name );
        if ( parent is not null ) go.SetParent( parent, true );
        go.WorldPosition = position;
        if ( rotation is { } r ) go.WorldRotation = r;
        return go;
    }

    // Shaped as the first-party tools' Parent. A root object's parent is the scene itself
    internal static object ParentOf( GameObject go )
    {
        return go.Parent is null or Scene ? null : new { go.Parent.Id, go.Parent.Name };
    }

    /// <summary>
    /// A vector given as text. Vector arguments are text because the engine's JSON reads blank or malformed text as zero,
    /// which would act on the world origin. Every form the type's JSON reads still works: 'x,y,z', 'x y z', '[x,y,z]' and arrays.
    /// </summary>
    internal static T Vector<T>( string name, string text, string orElse = "" ) where T : struct, IParsable<T>
    {
        var given = text;

        // Vector2's JSON, unlike the others', also reads {"x":1,"y":2}; a missing part leaves one number, which is refused
        if ( typeof( T ) == typeof( Vector2 ) && text?.TrimStart().StartsWith( '{' ) == true && Json.TryDeserialize<JsonObject>( text, out var o ) )
            text = $"{o["x"]},{o["y"]}";

        if ( T.TryParse( text, CultureInfo.InvariantCulture, out var v ) )
            return v;

        var (what, form) = v switch
        {
            Vector2 => ("a pair of numbers", "x,y"),
            Vector4 => ("four numbers", "r,g,b,a"),
            Angles => ("an angle", "pitch,yaw,roll"),
            _ => ("a position or vector", "x,y,z")
        };
        throw new Exception( $"{name} '{given}' isn't {what} - give it as '{form}'{orElse}" );
    }

    /// <summary>An optional vector given as text; blank means none, which the caller's argument reads as emptyMeans.</summary>
    internal static T? OptionalVector<T>( string name, string text, string emptyMeans ) where T : struct, IParsable<T>
        => string.IsNullOrWhiteSpace( text ) ? null : Vector<T>( name, text, $", or leave it empty for {emptyMeans}" );

    internal static Vector3 Point( string name, string text ) => Vector<Vector3>( name, text );

    internal static Vector3? OptionalPoint( string name, string text, string emptyMeans ) => OptionalVector<Vector3>( name, text, emptyMeans );

    // Engine JSON accepts NaN and infinity, and every comparison with NaN is false, so no range check stops them
    internal static void RequireFinite( string name, params float[] values )
    {
        if ( !values.All( float.IsFinite ) )
            throw new Exception( $"{name} must be finite - NaN and infinity aren't allowed" );
    }

    internal const int MaxGridPoints = 1024;

    // The sample grids' points, edge to edge across size at center.z: row-major, rows along y, columns along x
    internal static Vector3[] GridPoints( Vector3 center, Vector2 size, int columns, int rows, float height )
    {
        RequireFinite( "center", center.x, center.y, center.z );
        RequireFinite( "size", size.x, size.y );
        RequireFinite( "height", height );
        if ( size.x <= 0 || size.y <= 0 ) throw new Exception( "Both size components must be above 0" );
        if ( height <= 0 ) throw new Exception( "height must be above 0" );
        if ( columns < 2 || columns > 64 || rows < 2 || rows > 64 )
            throw new Exception( "columns and rows must each be 2 to 64" );
        if ( columns * rows > MaxGridPoints )
            throw new Exception( $"columns times rows is {columns * rows}, over the {MaxGridPoints} limit - lower one, or sample in tiles" );

        var points = new Vector3[columns * rows];
        for ( var row = 0; row < rows; row++ )
            for ( var col = 0; col < columns; col++ )
                points[row * columns + col] = new Vector3( center.x - size.x / 2 + size.x * col / (columns - 1), center.y - size.y / 2 + size.y * row / (rows - 1), center.z );

        return points;
    }

    internal static void RequirePositive( string name, Vector3 v )
    {
        RequireFinite( name, v.x, v.y, v.z );

        if ( v.x <= 0 || v.y <= 0 || v.z <= 0 )
            throw new Exception( $"{name} {v} needs every component above zero" );
    }

    // Tool-supplied paths may only reach files inside the open project
    internal static string ProjectPath( string path )
    {
        var root = Project.Current?.RootDirectory?.FullName ?? throw new Exception( "No project is currently open" );
        return ResolveInside( root, path, "the project folder", "heightmaps/island.png" );
    }

    // Prefab paths are relative to Assets, where the asset system registers them
    internal static string AssetsPath( string path ) => AssetsFile( "", path, "prefabs/crate.prefab", ".prefab" );

    // name is the argument a refusal names; empty leaves it out
    internal static string AssetsFile( string name, string path, string example, params string[] types )
    {
        var root = Project.Current?.GetAssetsPath() ?? throw new Exception( "No project is currently open" );
        var at = name == "" ? "" : $"{name}: ";
        string full;
        try
        {
            full = ResolveInside( root, path, "the Assets folder", example );
        }
        catch ( Exception e ) when ( name != "" )
        {
            throw new Exception( $"{at}{e.Message}", e );
        }

        if ( !types.Contains( Path.GetExtension( full ), StringComparer.OrdinalIgnoreCase ) )
            throw new Exception( $"{at}'{path}' isn't a {string.Join( " or ", types )} file - give a path like '{example}'" );

        return full;
    }

    internal static string AssetsRelative( string full )
        => Path.GetRelativePath( Project.Current.GetAssetsPath(), full ).Replace( '\\', '/' );

    internal static string ResolveInside( string root, string path, string rootName, string example )
    {
        if ( string.IsNullOrWhiteSpace( path ) )
            throw new Exception( $"Give a path relative to {rootName}, e.g. '{example}'" );

        root = Path.TrimEndingDirectorySeparator( Path.GetFullPath( root ) ) + Path.DirectorySeparatorChar;

        var full = Path.GetFullPath( Path.Combine( root, path.Replace( '\\', '/' ).TrimStart( '/' ) ) );

        if ( !full.StartsWith( root, StringComparison.OrdinalIgnoreCase ) )
            throw new Exception( $"'{path}' resolves outside {rootName} - give a path relative to it, e.g. '{example}'" );

        return full;
    }
}
