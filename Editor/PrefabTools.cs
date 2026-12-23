using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Editor;
using Editor.Mcp;
using Sandbox;
using static LevelTools.McpHelpers;

namespace LevelTools;

[McpToolset( "prefab", "Prefab files and their instances - make a prefab from an object, find instances, see per-property overrides, and apply, revert or unlink an instance" )]
public static class PrefabTools
{
    /// <summary>
    /// Save a game object and its children as a new prefab file, and turn the object into an instance
    /// of it. When the object is already part of a prefab instance, the engine replaces it with a
    /// linked clone, so the returned Id differs from the one given. The file and its .meta are written immediately;
    /// the user can undo the change to the scene, but not the files. Returns once the engine has loaded the new
    /// prefab, so it can be placed at once (usually under a second, up to 10 s). AssetId is the guid written to the
    /// .meta, null when the engine had no asset to write it for; an overwrite keeps it. Loading true means it was
    /// still loading at 10 s: wait, as the Warning says. overwrite replaces an existing prefab. From the outermost
    /// root of an instance of that prefab it is written back as prefab_apply does: the Id stays, and the other
    /// instances keep their objects and overrides. From anything else it is refused while an open scene holds an
    /// instance of it, or a prefab tab has it open, since a rewritten file gives their objects new ids.
    /// </summary>
    /// <param name="id">Game object id, from scene_tree or find_game_objects.</param>
    /// <param name="path">New prefab path relative to Assets, e.g. 'prefabs/crate.prefab'. Missing folders are created.</param>
    /// <param name="overwrite">Replace the prefab if it exists.</param>
    [McpTool( "prefab_create" )]
    public static async Task<object> Create( string id, string path, bool overwrite = false )
    {
        var go = FindByGuid( id );
        var full = AssetsPath( path );
        var rel = AssetsRelative( full );
        var exists = File.Exists( full );

        if ( exists && !overwrite )
            throw new Exception( $"'{path}' already exists - set overwrite to replace it, use prefab_apply to update it from an instance, or pick a new path" );

        var session = SessionOf( go );
        var before = new { Id = go.Id, WasInstanceOf = go.IsPrefabInstance ? OutermostRoot( go ).PrefabInstanceSource : null };
        var writeBack = exists && EditorUtility.Prefabs.IsOuterMostPrefabRoot( go ) && SamePrefab( go.PrefabInstanceSource, rel );

        if ( writeBack )
            RefuseSelfContaining( go, go );
        else if ( exists )
            RefuseHeld( path, rel );

        Directory.CreateDirectory( Path.GetDirectoryName( full ) );
        GameObject result;

        // Both scopes end before the wait below, which spans frames
        using ( session.Scene.Push() )
        {
            if ( writeBack )
            {
                // As prefab_apply on an instance root: ids are kept, so other instances keep their objects and overrides
                result = go;
                EditorUtility.Prefabs.WriteInstanceToPrefab( go );
                session.HasUnsavedChanges = true;
            }
            else
            {
                var undo = session.UndoScope( "Convert to Prefab" ).WithGameObjectChanges( go, GameObjectUndoFlags.All ).WithGameObjectCreations();

                // An instance is replaced by a clone and destroyed; without recording that, undo removes the clone and loses the object
                if ( go.IsPrefabInstance )
                    undo = undo.WithGameObjectDestructions( go );

                using ( undo.Push() )
                    result = EditorUtility.Prefabs.ConvertGameObjectToPrefab( go, full );
            }
        }

        if ( result is null )
            throw new Exception( $"The engine couldn't write '{path}' - a prefab can't contain an instance of itself; read_console has the reason" );

        // The engine keeps the guid in memory only; on disk, the scene's placements keep the same guid after a restart
        Guid? assetId = null;
        if ( ResourceLibrary.Get<PrefabFile>( result.PrefabInstanceSource ) is { } file && ResourceId.Get( file ).Guid is { } guid
            && AssetSystem.FindByPath( rel ) is { } asset )
        {
            asset.MetaData.Set( "guid", guid );
            assetId = guid;
        }

        var loading = !await Loaded( rel, full );

        var response = new Dictionary<string, object>
        {
            ["Id"] = result.Id,
            ["Path"] = result.PrefabInstanceSource,
            ["AssetId"] = assetId,
            ["Before"] = before,
            ["After"] = new { IsInstance = result.IsPrefabInstance },
            ["Loading"] = loading,
        };

        if ( loading )
            response["Warning"] = $"The engine was still loading '{path}' after {LoadWaitSeconds} s - wait before using it, then place it and check the instance's children; until then an instance can come out empty and prefab_apply on it can fail";

        return response;
    }

    // Every instance root counts, nested ones too: each would be left pointing at objects the new file no longer has
    static void RefuseHeld( string path, string rel )
    {
        var held = SceneEditorSession.All.Where( s => s.Scene is not null )
            .Select( s => (s.Scene.Name, Count: s.Scene.GetAllObjects( false ).Count( x => x.IsPrefabInstanceRoot && SamePrefab( x.PrefabInstanceSource, rel ) ),
                Editing: s.Scene.Source is PrefabFile pf && SamePrefab( pf.ResourcePath, rel )) )
            .Where( x => x.Count > 0 || x.Editing ).ToList();

        if ( held.Count == 0 ) return;

        var where = string.Join( ", ", held.Select( x => x.Editing ? $"'{x.Name}' is a tab editing it" : $"'{x.Name}' holds {x.Count}" ) );
        throw new Exception( $"'{path}' is in use in open scenes, nested instances counted ({where}); a rewritten prefab would leave them unlinked - delete or prefab_break the instances and close the prefab's tab first, or give the id of an instance's outermost root to write it back" );
    }

    // Asked before anything is written. For a whole instance the engine refuses this itself, with only a console warning;
    // its code for an object inside one has no such check
    static void RefuseSelfContaining( GameObject go, GameObject root )
    {
        var inner = go.GetAllObjects( false ).FirstOrDefault( x => x != root && x.IsPrefabInstanceRoot && SamePrefab( x.PrefabInstanceSource, root.PrefabInstanceSource ) );
        if ( inner is null ) return;

        throw new Exception( $"'{inner.Name}' {inner.Id} is another instance of '{root.PrefabInstanceSource}' inside what would be written, and a prefab can't contain itself - move or delete it, or unlink it with prefab_break, first" );
    }

    const int LoadWaitSeconds = 10;

    // The engine can leave a new prefab a load promise whose late load, from the compiled placeholder, empties it until
    // the full compile lands (Facepunch/sbox-public#12447). Loaded means none of that is pending: no promise, the root
    // in memory is the one on disk, and the compiled file is current
    static async Task<bool> Loaded( string rel, string full )
    {
        // A root the engine built in code reads back quoted
        static string Guid( System.Text.Json.Nodes.JsonNode root ) => root?["__guid"]?.ToString().Trim( '"' );
        var onDisk = Guid( System.Text.Json.Nodes.JsonNode.Parse( File.ReadAllText( full ) )?["RootObject"] );

        for ( RealTimeSince waited = 0; waited < LoadWaitSeconds; )
        {
            var file = ResourceLibrary.Get<PrefabFile>( rel );
            if ( file is not null && IsPromiseProperty?.GetValue( file ) is not true
                && string.Equals( Guid( file.RootObject ), onDisk, StringComparison.OrdinalIgnoreCase )
                && AssetSystem.FindByPath( rel ) is { IsCompiledAndUpToDate: true } )
                return true;

            await Task.Delay( 20 );
        }

        return false;
    }

    // Internal on GameResource; null if the engine renames it, and then the other signs decide
    static readonly System.Reflection.PropertyInfo IsPromiseProperty =
        typeof( GameResource ).GetProperty( "IsPromise", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic );

    static bool SamePrefab( string a, string b ) => string.Equals( NormalizePrefabPath( a ), NormalizePrefabPath( b ), StringComparison.OrdinalIgnoreCase );

    /// <summary>
    /// List the prefab instances in the open scene. An instance that is part of another's prefab isn't counted; one
    /// added inside an instance in this scene is. Returns each instance's id, prefab and whether it has overrides.
    /// </summary>
    /// <param name="path">Only instances of this prefab, relative to Assets, e.g. 'prefabs/crate.prefab'. Empty lists every instance.</param>
    /// <param name="limit">How many instances to return. Default 50, max 1000. Total is always the full count.</param>
    /// <param name="offset">How many instances to skip, for paging.</param>
    [McpTool.ReadOnly( "prefab_get_instances" )]
    public static object GetInstances( string path = "", [Sandbox.Range( 0, 1000 )] int limit = 50, [Sandbox.Range( 0, int.MaxValue )] int offset = 0 )
    {
        var want = NormalizePrefabPath( path );

        var all = ReadScene().GetAllObjects( false )
            .Where( x => EditorUtility.Prefabs.IsOuterMostPrefabRoot( x ) )
            .Where( x => want.Length == 0 || string.Equals( NormalizePrefabPath( x.PrefabInstanceSource ), want, StringComparison.OrdinalIgnoreCase ) )
            .ToList();

        var page = all.Skip( offset ).Take( limit ).Select( x => new
        {
            x.Id,
            x.Name,
            Prefab = x.PrefabInstanceSource,
            Position = x.WorldPosition,
            IsModified = EditorUtility.Prefabs.IsInstanceModified( x ),
        } ).ToList();

        return new { Total = all.Count, Showing = page.Count, Instances = page };
    }

    /// <summary>
    /// Show how a prefab instance differs from its prefab: the properties overridden on each object and
    /// component, and the objects and components added to the instance or removed from it. Give any object in the instance;
    /// the report covers the whole outermost instance. Each entry gives its object's Name and Path, the names
    /// from the instance root down, e.g. 'Present/Bow' ('' for the root). A transform override is named
    /// Position, Rotation or Scale, the parent-relative value the prefab file stores. Position, rotation,
    /// scale, name, enabled state and flags on the instance root are not counted, as in the inspector. What was removed is no longer in the
    /// scene, so it is given as the prefab has it: PrefabId is its id in the prefab file, and an object removed with all
    /// under it is one entry. IsModified with every list empty means children were moved or reordered.
    /// </summary>
    /// <param name="id">Id of any game object in the instance, from scene_tree or prefab_get_instances.</param>
    [McpTool.ReadOnly( "prefab_get_overrides" )]
    public static object GetOverrides( string id )
    {
        return Overrides( FindByGuid( id ) );
    }

    /// <summary>
    /// Write an instance's overrides back into its prefab file, so every instance picks them up. On the
    /// outermost root the whole instance is written; on an object inside it, only that part (a nested
    /// prefab's changes go into the outer prefab too, not its own file); on an object
    /// added to the instance (prefab_get_overrides lists them), it is added to the prefab with its children. An added
    /// instance of another prefab is too, with its overrides, and its own file stays as it is: prefab_create with that
    /// path and overwrite writes that one. Every
    /// override there is written, not a chosen one, and what was removed from the instance is removed from the prefab. A
    /// whole instance also writes its root's rotation, scale, name, enabled state and flags, which prefab_get_overrides
    /// leaves out; its position stays out. Refused when what would be written holds another instance of the same prefab. The file
    /// is written immediately and the user cannot undo it; the scene is flagged unsaved, as the editor's own
    /// Apply does. Returns the overrides before and after.
    /// </summary>
    /// <param name="id">Id of the instance root, or of a nested prefab instance inside it.</param>
    [McpTool( "prefab_apply" )]
    public static object Apply( string id )
    {
        var go = FindByGuid( id );
        var root = OutermostRoot( go );
        // An instance added inside another is an outermost root too, and written as one it would replace its own prefab's
        // file; as in the editor's menu it goes into the instance it was added to
        if ( go == root && EditorUtility.Prefabs.IsGameObjectAddedToInstance( go ) )
            root = OutermostRoot( go.Parent );
        var session = SessionOf( go );
        var before = Overrides( root );

        // An added object has no counterpart in the prefab for ApplyGameObjectInstanceChangesToPrefab to
        // update (it throws on null), so it is added instead, as the editor's menu does
        GameObject added = null;
        for ( var x = go; x != root; x = x.Parent )
        {
            if ( EditorUtility.Prefabs.IsGameObjectAddedToInstance( x ) ) added = x;
        }

        if ( added is not null && added != go )
            throw new Exception( $"{go.Id} is inside {added.Id}, which was added to the instance - apply {added.Id} to add it to the prefab with its children" );

        RefuseSelfContaining( go, root );

        using var sceneScope = session.Scene.Push();

        if ( go == root )
            EditorUtility.Prefabs.WriteInstanceToPrefab( go );
        else if ( added == go )
            EditorUtility.Prefabs.AddInstanceAddedGameObjectToPrefab( go );
        else
            EditorUtility.Prefabs.ApplyGameObjectInstanceChangesToPrefab( go );

        session.HasUnsavedChanges = true;

        return new { Before = before, After = Overrides( FindByGuid( id ) ) };
    }

    /// <summary>
    /// Throw away an instance's overrides on this object and everything under it, so it matches its prefab
    /// again. The user can undo this. Returns the overrides before and after.
    /// </summary>
    /// <param name="id">Id of any game object in the instance; the revert covers it and its children.</param>
    [McpTool( "prefab_revert" )]
    public static object Revert( string id )
    {
        var go = FindByGuid( id );
        var session = SessionOf( go );
        var before = Overrides( go );

        using var sceneScope = session.Scene.Push();
        // A Properties scope's undo step restores nothing for component or child overrides, so capture components and
        // children too. The editor's own Revert Changes used one until Facepunch/sbox-public#12429 was fixed.
        using ( session.UndoScope( "Revert Changes" ).WithGameObjectChanges( go, GameObjectUndoFlags.All ).Push() )
        {
            EditorUtility.Prefabs.RevertGameObjectInstanceChanges( go );
        }

        return new { Before = before, After = Overrides( FindByGuid( id ) ) };
    }

    /// <summary>
    /// Unlink a prefab instance so it becomes ordinary game objects; prefabs nested inside it stay linked.
    /// Only the outermost instance root can be unlinked. The user can undo this.
    /// </summary>
    /// <param name="id">Id of the outermost instance root, from prefab_get_instances.</param>
    [McpTool( "prefab_break" )]
    public static object Break( string id )
    {
        var go = FindByGuid( id );
        var root = OutermostRoot( go );

        // BreakFromPrefab does nothing, silently, on anything but the outermost root
        if ( root != go )
            throw new Exception( $"{go.Id} is inside the instance rooted at {root.Id} - unlink the outermost instance {root.Id}" );

        var session = SessionOf( go );
        var before = new { Prefab = go.PrefabInstanceSource };

        using var sceneScope = session.Scene.Push();
        using ( session.UndoScope( "Unlink From Prefab" ).WithGameObjectChanges( go, GameObjectUndoFlags.All ).Push() )
        {
            go.BreakFromPrefab();
        }

        return new { Id = go.Id, Before = before, After = new { IsInstance = go.IsPrefabInstance } };
    }

    static object Overrides( GameObject go )
    {
        var root = OutermostRoot( go );
        var overrides = new List<object>();
        var addedObjects = new List<object>();
        var addedComponents = new List<object>();
        // First: serializing the instance also refreshes the engine's record of its changes, which the rest reads
        var (removedObjects, removedComponents) = Removed( root );

        foreach ( var obj in root.GetAllObjects( false ) )
        {
            var path = PathFrom( root, obj );

            // An instance placed inside another instance counts as added to that one, not to itself
            if ( obj != root && EditorUtility.Prefabs.IsGameObjectAddedToInstance( obj ) )
            {
                addedObjects.Add( new { obj.Id, obj.Name, Path = path } );
                continue;
            }

            if ( !EditorUtility.Prefabs.IsGameObjectInstanceModified( obj ) ) continue;

            // Position, rotation and scale are serialized on the transform, the rest on the object
            var transform = OverriddenProperties( obj.Transform.GetSerialized() ).Select( StoredTransformKey );
            var own = OverriddenProperties( obj.GetSerialized() ).Concat( transform ).Distinct().ToList();
            if ( own.Count > 0 )
                overrides.Add( new { GameObjectId = obj.Id, obj.Name, Path = path, Target = "GameObject", ComponentId = (Guid?)null, Properties = own } );

            foreach ( var comp in obj.Components.GetAll() )
            {
                if ( EditorUtility.Prefabs.IsComponentAddedToInstance( comp ) )
                {
                    addedComponents.Add( new { GameObjectId = obj.Id, obj.Name, Path = path, ComponentId = comp.Id, Type = comp.GetType().Name } );
                    continue;
                }

                if ( !EditorUtility.Prefabs.IsComponentInstanceModified( comp ) ) continue;

                var props = OverriddenProperties( comp.GetSerialized() ).ToList();
                if ( props.Count > 0 )
                    overrides.Add( new { GameObjectId = obj.Id, obj.Name, Path = path, Target = comp.GetType().Name, ComponentId = (Guid?)comp.Id, Properties = props } );
            }
        }

        return new
        {
            Id = root.Id,
            Prefab = root.PrefabInstanceSource,
            IsModified = EditorUtility.Prefabs.IsInstanceModified( root ),
            Overrides = overrides,
            AddedObjects = addedObjects,
            AddedComponents = addedComponents,
            RemovedObjects = removedObjects,
            RemovedComponents = removedComponents,
        };
    }

    // The engine keeps the removals internal, but an instance saves them, as ids in the prefab; only the prefab still has the names
    static (List<object> Objects, List<object> Components) Removed( GameObject root )
    {
        var (objects, components) = (new List<object>(), new List<object>());
        var ids = (root.Serialize()?["__PrefabInstancePatch"]?["RemovedObjects"] as System.Text.Json.Nodes.JsonArray ?? [])
            .Select( x => Guid.Parse( x["Id"]["IdValue"].ToString() ) ).ToHashSet();
        if ( ids.Count == 0 || GameObject.GetPrefab( root.PrefabInstanceSource ) is not { } prefab ) return (objects, components);

        foreach ( var id in ids )
        {
            // Everything under a removed object is listed too; the topmost says it all
            if ( prefab.Scene.Directory.FindByGuid( id ) is { } go )
            {
                if ( !ids.Contains( go.Parent.Id ) ) objects.Add( new { PrefabId = id, go.Name, Path = PathFrom( prefab, go ) } );
            }
            else if ( prefab.Scene.Directory.FindComponentByGuid( id ) is { } comp && !ids.Contains( comp.GameObject.Id ) )
                components.Add( new { PrefabId = id, comp.GameObject.Name, Path = PathFrom( prefab, comp.GameObject ), Type = comp.GetType().Name } );
        }

        return (objects, components);
    }

    static IEnumerable<string> OverriddenProperties( SerializedObject so )
    {
        return so.Where( EditorUtility.Prefabs.IsPropertyOverridden ).Select( p => p.Name );
    }

    // The file stores one key per transform part. The transform shows it twice, as the obsolete world accessor of the
    // same name and as its Local* property, which the engine matches onto that key (RemapTransformPropertyName)
    static string StoredTransformKey( string name ) => name switch
    {
        "LocalPosition" => "Position",
        "LocalRotation" => "Rotation",
        "LocalScale" => "Scale",
        _ => name,
    };

    static string PathFrom( GameObject root, GameObject go )
    {
        var names = new List<string>();
        for ( var x = go; x != root; x = x.Parent ) names.Add( x.Name );
        names.Reverse();
        return string.Join( "/", names );
    }

    // OutermostPrefabInstanceRoot is internal, so walk up to the root the public check recognises
    static GameObject OutermostRoot( GameObject go )
    {
        for ( var x = go; x is not null; x = x.Parent )
        {
            if ( EditorUtility.Prefabs.IsOuterMostPrefabRoot( x ) ) return x;
        }

        throw new Exception( $"{go.Id} isn't part of a prefab instance - prefab_get_instances lists the instances in the scene" );
    }

    static string NormalizePrefabPath( string path )
    {
        return (path ?? "").Replace( '\\', '/' ).TrimStart( '/' );
    }
}
