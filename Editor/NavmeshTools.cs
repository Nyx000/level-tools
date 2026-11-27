using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Editor;
using Editor.Mcp;
using Sandbox;
using Sandbox.Engine.Resources;
using Sandbox.Navigation;
using static LevelTools.McpHelpers;

namespace LevelTools;

[McpToolset( "navmesh", "AI navigation - build the scene's navmesh, place NavMeshAgent, NavMeshArea and NavMeshLink components, generate or unload tiles, and test paths" )]
public static class NavmeshTools
{
    /// <summary>
    /// Add a NavMeshAgent - to an existing game object when id is given, otherwise to a new one. Unset
    /// properties keep the component defaults. The user can undo this. Returns the game object and
    /// component ids.
    /// </summary>
    /// <param name="id">Game object id to add the agent to, from scene_tree or find_game_objects. Empty creates a new object.</param>
    /// <param name="name">Name for the new object. Ignored when id is given.</param>
    /// <param name="position">World position for the new object as 'x,y,z'. Ignored when id is given.</param>
    /// <param name="height">Agent height in units.</param>
    /// <param name="radius">Agent radius in units.</param>
    /// <param name="speed">Maximum speed in units per second.</param>
    /// <param name="acceleration">Maximum acceleration. Match or exceed speed for snappy movement.</param>
    /// <param name="updatePosition">Whether the agent writes its simulated position back to the game object every frame.</param>
    /// <param name="updateRotation">Whether the agent turns the game object to face its movement.</param>
    /// <param name="parent">Parent game object id in the active scene, from scene_tree or find_game_objects. Empty puts the new object at the scene root. Position stays a world position: the object keeps its world transform under the parent. Only for a new object, not with id.</param>
    [McpTool( "navmesh_create_agent" )]
    public static object CreateAgent( string id = "", string name = "NavMesh Agent", Vector3? position = null,
        float? height = null, float? radius = null, float? speed = null, float? acceleration = null,
        bool? updatePosition = null, bool? updateRotation = null, string parent = "" )
    {
        var at = position ?? Vector3.Zero;
        RequireFinite( "position, height, radius, speed and acceleration", at.x, at.y, at.z, height ?? 0, radius ?? 0, speed ?? 0, acceleration ?? 0 );

        if ( !string.IsNullOrWhiteSpace( id ) && !string.IsNullOrWhiteSpace( parent ) )
            throw new Exception( "parent only applies to a new agent object - use set_game_object to reparent" );

        var go = string.IsNullOrWhiteSpace( id ) ? null : FindByGuid( id );
        var (session, parentGo) = go is null ? CreationTarget( parent ) : (SessionOf( go ), null);

        var undo = go is null
            ? session.UndoScope( "Create NavMesh Agent" ).WithGameObjectCreations()
            : session.UndoScope( "Add NavMeshAgent" ).WithComponentCreations();

        using var sceneScope = session.Scene.Push();
        using var undoScope = undo.Push();

        go ??= CreateObject( name, at, parentGo );

        var agent = go.Components.Create<NavMeshAgent>();

        if ( height is { } h ) agent.Height = h;
        if ( radius is { } r ) agent.Radius = r;
        if ( speed is { } s ) agent.MaxSpeed = s;
        if ( acceleration is { } a ) agent.Acceleration = a;
        if ( updatePosition is { } up ) agent.UpdatePosition = up;
        if ( updateRotation is { } ur ) agent.UpdateRotation = ur;

        return new { Id = go.Id, ComponentId = agent.Id, Name = go.Name, Parent = ParentId( go ), Speed = agent.MaxSpeed, Radius = agent.Radius };
    }

    /// <summary>
    /// Create a game object with a NavMeshArea - a box volume that blocks the navmesh (the default) or
    /// marks it with an area definition, such as a higher cost to cross. A navmesh that is already built
    /// takes the area in by itself over the next frames, without navmesh_generate: it compares its areas
    /// every update and rebuilds the tiles under a changed one. The user can undo this. Returns the new
    /// object's id.
    /// </summary>
    /// <param name="position">World position of the box centre as 'x,y,z'. Default origin.</param>
    /// <param name="scale">World scale of the object as 'x,y,z'. The area's box is 100 units a side, so '2,2,1' covers 200x200x100.</param>
    /// <param name="isBlocker">True stops navmesh generation inside the box entirely. Unset means true without an area and false with one; false needs an area.</param>
    /// <param name="area">Area definition (.navarea) path to mark the box with, from asset_search type:navarea, e.g. 'navigation/thin_ice.navarea'. Empty leaves none.</param>
    /// <param name="name">Name for the new object.</param>
    /// <param name="parent">Parent game object id in the active scene, from scene_tree or find_game_objects. Empty puts the new object at the scene root. Position stays a world position: the object keeps its world transform under the parent.</param>
    [McpTool( "navmesh_create_area" )]
    public static object CreateArea( Vector3? position = null, Vector3? scale = null, bool? isBlocker = null, string name = "NavMesh Area", string parent = "", string area = "" )
    {
        Vector3 at = position ?? Vector3.Zero, size = scale ?? Vector3.One;
        RequireFinite( "position and scale", at.x, at.y, at.z, size.x, size.y, size.z );
        // Resolved before anything is created, so a refused area leaves no object or undo step behind
        var definition = string.IsNullOrWhiteSpace( area ) ? null : AreaDefinitionAt( area );
        if ( definition is not null && isBlocker == true )
            throw new Exception( "A blocker removes the navmesh inside it, so an area definition would do nothing - leave isBlocker unset or false to mark the area with it" );
        if ( definition is null && isBlocker == false )
            throw new Exception( "A non-blocking area without an area definition does nothing - give area a .navarea path, or leave isBlocker unset for a blocker" );
        var (session, parentGo) = CreationTarget( parent );

        using var sceneScope = session.Scene.Push();
        using var undoScope = session.UndoScope( "Create NavMesh Area" ).WithGameObjectCreations().Push();

        var go = CreateObject( name, at, parentGo );
        if ( scale is { } sc ) go.WorldScale = sc;

        var component = go.Components.Create<NavMeshArea>();
        component.IsBlocker = isBlocker ?? definition is null;
        component.Area = definition;

        return new { Id = go.Id, Name = go.Name, Parent = ParentId( go ), Position = go.WorldPosition, IsBlocker = component.IsBlocker, Area = definition?.ResourcePath };
    }

    private static NavMeshAreaDefinition AreaDefinitionAt( string path )
    {
        if ( ResourceLibrary.Get<NavMeshAreaDefinition>( path ) is { } definition )
            return definition;

        // Materials and other non-game resources needn't be loaded, so a mounted file counts as well
        var other = ResourceLibrary.Get<Resource>( path )?.GetType().Name
            ?? (Sandbox.FileSystem.Mounted.FileExists( path ) || Sandbox.FileSystem.Mounted.FileExists( path + "_c" ) ? $"{System.IO.Path.GetExtension( path )} file" : null);

        if ( other is not null )
            throw new Exception( $"'{path}' is a {other}, not a navmesh area definition - give a .navarea path from asset_search type:navarea" );

        throw new Exception( $"No navmesh area definition at '{path}' - asset_search type:navarea lists them, or make one with create_asset type:navarea" );
    }

    /// <summary>
    /// Create a game object with a NavMeshLink - an off-mesh connection such as a jump, drop or ladder
    /// between two points near the navmesh. The object sits at the midpoint. The user can undo this.
    /// Returns the new object's id and its link type.
    /// </summary>
    /// <param name="start">Link start in world space as 'x,y,z'.</param>
    /// <param name="end">Link end in world space as 'x,y,z'.</param>
    /// <param name="bidirectional">Whether agents can traverse end to start too. Unset keeps the component default.</param>
    /// <param name="name">Name for the new object.</param>
    /// <param name="type">The engine link type agents and animation pick the crossing by: jump, drop, ladder, climb, crawl, interact or teleport. Empty leaves a plain link that every agent takes. Stock NPCs only cross jump, drop, ladder and climb links, so crawl, interact and teleport need an agent set up to allow them.</param>
    /// <param name="parent">Parent game object id in the active scene, from scene_tree or find_game_objects. Empty puts the new object at the scene root. Start and end stay world positions: the object keeps its world transform under the parent.</param>
    [McpTool( "navmesh_create_link" )]
    public static object CreateLink( Vector3 start, Vector3 end, bool? bidirectional = null, string name = "NavMesh Link", string type = "", string parent = "" )
    {
        RequireFinite( "start and end", start.x, start.y, start.z, end.x, end.y, end.z );
        // Resolved before anything is created, so a refused type leaves no object or undo step behind
        var linkType = string.IsNullOrWhiteSpace( type ) ? null : LinkTypeNamed( type );
        var (session, parentGo) = CreationTarget( parent );
        var midpoint = (start + end) / 2f;

        using var sceneScope = session.Scene.Push();
        using var undoScope = session.UndoScope( "Create NavMesh Link" ).WithGameObjectCreations().Push();

        var go = CreateObject( name, midpoint, parentGo );

        var link = go.Components.Create<NavMeshLink>();
        link.LocalStartPosition = start - midpoint;
        link.LocalEndPosition = end - midpoint;
        if ( bidirectional is { } bd ) link.IsBiDirectional = bd;
        if ( linkType is not null ) link.Type = linkType;

        return new { Id = go.Id, Name = go.Name, Parent = ParentId( go ), Position = go.WorldPosition, Start = start, End = end, Bidirectional = link.IsBiDirectional,
            Type = link.Type?.ResourceName };
    }

    // The types the engine ships; a game's own .navlink types aren't offered. Read at call time because each
    // static is a ResourceLibrary lookup that can come back null.
    private static readonly (string Name, Func<NavMeshLinkType> Get)[] LinkTypes =
    [
        ("Jump", () => NavMeshLinkType.Jump), ("Drop", () => NavMeshLinkType.Drop), ("Ladder", () => NavMeshLinkType.Ladder),
        ("Climb", () => NavMeshLinkType.Climb), ("Crawl", () => NavMeshLinkType.Crawl), ("Interact", () => NavMeshLinkType.Interact),
        ("Teleport", () => NavMeshLinkType.Teleport)
    ];

    private static NavMeshLinkType LinkTypeNamed( string type )
    {
        var match = LinkTypes.FirstOrDefault( t => t.Name.Equals( type.Trim(), StringComparison.OrdinalIgnoreCase ) );

        if ( match.Name is null )
            throw new Exception( $"'{type}' isn't a link type - use jump, drop, ladder, climb, crawl, interact or teleport" );

        return match.Get() ?? throw new Exception( $"The engine's {match.Name} link type isn't loaded - core/navigation/{match.Name.ToLowerInvariant()}.navlink is missing from the s&box install; verify its files in Steam, or leave type empty for a plain link" );
    }

    /// <summary>
    /// Where the active scene's navmesh is, sampled on an evenly spaced grid laid out as trace_sample_grid's:
    /// points run edge to edge across size, and Heights is row-major (rows along y, columns along x). Each
    /// height is the navmesh's directly under or over the point (within 1 unit sideways) and within height
    /// of center.z, or null where there is none; where navmesh layers overlap, the layer nearest center.z.
    /// Small enough to keep as a record of the coverage. Refused while the navmesh is generating or waiting
    /// for a full rebuild. Tiles rebuilt by navmesh_generate_tile or an area change show no state the tool
    /// can read, so sample those a few frames later.
    /// </summary>
    /// <param name="center">Grid centre as 'x,y,z'; the navmesh is looked for from z - height to z + height.</param>
    /// <param name="size">Grid extent as 'x,y' in units; each above 0.</param>
    /// <param name="columns">Points along x, 2 to 64.</param>
    /// <param name="rows">Points along y, 2 to 64. columns times rows is at most 1024.</param>
    /// <param name="height">How far above and below center.z to look for the navmesh, above 0.</param>
    [McpTool.ReadOnly( "navmesh_sample_grid" )]
    public static object SampleGrid( Vector3 center, Vector2 size, int columns = 16, int rows = 16, float height = 100f )
    {
        var points = GridPoints( center, size, columns, rows, height );
        var navMesh = ReadScene().NavMesh;

        if ( !navMesh.IsEnabled )
            throw new Exception( "The scene's navmesh is off - turn it on with navmesh_generate or in the scene's NavMesh settings" );
        if ( navMesh.IsGenerating || navMesh.IsDirty )
            throw new Exception( "The navmesh is generating or waiting for a full rebuild - wait a moment and check navmesh_get_status" );

        // The nearest-polygon query takes the polygons whose bounds touch the box, then returns the nearest point on
        // the best one at any distance, so a hit only counts inside the box, as the engine bounds its own ladder
        // search. Slabs no taller than a step keep a ledge's edge from beating the floor under the point.
        var slabs = (int)MathF.Ceiling( height / MathF.Max( navMesh.AgentStepSize, 1f ) );
        var half = height / slabs;
        var heights = points.Select( p =>
        {
            float? best = null;
            for ( var k = 0; k < slabs; k++ )
            {
                var at = p.WithZ( p.z - height + half * (2 * k + 1) );
                var reach = new Vector3( 1, 1, half );
                if ( navMesh.GetClosestPoint( new BBox( at - reach, at + reach ) ) is not { } hit ) continue;
                if ( MathF.Abs( hit.x - p.x ) > 1 || MathF.Abs( hit.y - p.y ) > 1 || MathF.Abs( hit.z - at.z ) > half ) continue;
                if ( best is null || MathF.Abs( hit.z - p.z ) < MathF.Abs( best.Value - p.z ) ) best = hit.z;
            }
            return best;
        } ).ToArray();
        var found = heights.Where( h => h.HasValue ).Select( h => h.Value ).ToList();

        return new
        {
            Columns = columns,
            Rows = rows,
            Covered = found.Count,
            MinZ = found.Count > 0 ? found.Min() : (float?)null,
            MaxZ = found.Count > 0 ? found.Max() : (float?)null,
            Heights = heights,
        };
    }

    /// <summary>
    /// Build the active scene's whole navmesh from its static and keyframed colliders and wait for it to
    /// finish. Turns the scene's navmesh on if it was off and marks the scene unsaved, since that setting saves with it. Not
    /// undoable; a rebuild replaces the previous mesh. Saving the scene in the editor bakes it to
    /// navmesh/baked.navdata in the scene's folder, so it loads without rebuilding. Check the outcome
    /// with navmesh_get_status or navmesh_query_path.
    /// </summary>
    [McpTool( "navmesh_generate" )]
    public static async Task<object> Generate()
    {
        var session = ActiveSession();
        var scene = session.Scene;
        var navMesh = scene.NavMesh;

        if ( navMesh.IsGenerating )
            throw new Exception( "The navmesh is already generating - wait a moment and check navmesh_get_status" );

        var timer = Stopwatch.StartNew();
        var wasEnabled = navMesh.IsEnabled;

        // Generate computes Bounds synchronously before its first await, so they are read here on the main thread
        var generating = navMesh.Generate( scene.PhysicsWorld );
        var bounds = navMesh.Bounds;

        // IsEnabled saves with the scene, and only baking would otherwise mark it changed
        if ( !wasEnabled && navMesh.IsEnabled )
            session.HasUnsavedChanges = true;

        // IsGenerating was refused above, so false here means a tile failed to build
        if ( !await generating )
            throw new Exception( "Some navmesh tiles failed to build - the rest were built; test the areas that matter with navmesh_query_path" );

        return new
        {
            Generated = true,
            GenerationTimeMs = timer.ElapsedMilliseconds,
            Bounds = new { Mins = bounds.Mins, Maxs = bounds.Maxs }
        };
    }

    /// <summary>
    /// Queue navmesh tiles for rebuilding over the next frames - the tile at a position, or every tile
    /// overlapping a box. For open worlds with deferred generation (navmesh_set_defer_generation). Returns
    /// at once; not undoable. Needs the scene's navmesh on - navmesh_get_status shows IsEnabled. The rebuild
    /// sets no flag navmesh_get_status or navmesh_sample_grid can read, so check it a few frames later.
    /// </summary>
    /// <param name="position">A world position inside the tile as 'x,y,z'. Used when the bounds are empty.</param>
    /// <param name="boundsMin">Box minimum corner as 'x,y,z'. Give with boundsMax instead of position.</param>
    /// <param name="boundsMax">Box maximum corner as 'x,y,z'. Give with boundsMin instead of position.</param>
    [McpTool( "navmesh_generate_tile" )]
    public static string GenerateTile( Vector3? position = null, Vector3? boundsMin = null, Vector3? boundsMax = null )
    {
        var navMesh = EnabledNavMesh();

        if ( TileBounds( position, boundsMin, boundsMax ) is { } box )
        {
            navMesh.RequestTilesGeneration( box );
            return $"Queued navmesh tiles overlapping {box.Mins} to {box.Maxs} for generation";
        }

        navMesh.RequestTileGeneration( position.Value );
        return $"Queued the navmesh tile at {position.Value} for generation";
    }

    /// <summary>
    /// Remove navmesh tiles - the tile at a position, or every tile overlapping a box - to free memory in
    /// open worlds. Agents can no longer path there until navmesh_generate_tile rebuilds them. Not
    /// undoable. Needs the scene's navmesh on.
    /// </summary>
    /// <param name="position">A world position inside the tile as 'x,y,z'. Used when the bounds are empty.</param>
    /// <param name="boundsMin">Box minimum corner as 'x,y,z'. Give with boundsMax instead of position.</param>
    /// <param name="boundsMax">Box maximum corner as 'x,y,z'. Give with boundsMin instead of position.</param>
    [McpTool( "navmesh_unload_tile" )]
    public static string UnloadTile( Vector3? position = null, Vector3? boundsMin = null, Vector3? boundsMax = null )
    {
        var navMesh = EnabledNavMesh();

        if ( TileBounds( position, boundsMin, boundsMax ) is { } box )
        {
            navMesh.UnloadTiles( box );
            return $"Unloaded navmesh tiles overlapping {box.Mins} to {box.Maxs}";
        }

        navMesh.UnloadTile( position.Value );
        return $"Unloaded the navmesh tile at {position.Value}";
    }

    /// <summary>
    /// Turn deferred navmesh generation on or off for the active scene. When on, loading the scene builds
    /// no tiles and baked data is ignored - generate them on demand with navmesh_generate_tile. Saves with
    /// the scene. The user can undo this.
    /// </summary>
    /// <param name="enabled">True to defer tile generation, false to build every tile on load.</param>
    [McpTool( "navmesh_set_defer_generation" )]
    public static string SetDeferGeneration( bool enabled = true )
    {
        var session = ActiveSession();
        var navMesh = session.Scene.NavMesh;
        var previous = navMesh.DeferGeneration;

        navMesh.DeferGeneration = enabled;
        session.AddUndo( "NavMesh Defer Generation", () => navMesh.DeferGeneration = previous, () => navMesh.DeferGeneration = enabled );
        session.HasUnsavedChanges = true;

        return enabled
            ? "Deferred generation on - tiles won't build on load; use navmesh_generate_tile"
            : "Deferred generation off - every tile builds on load";
    }

    /// <summary>
    /// The navigation state of the active scene - whether the navmesh is on, generating or dirty, deferred
    /// generation, its agent settings and bounds, and the NavMeshAgent, NavMeshArea and NavMeshLink
    /// counts, disabled components included. Lists the agents with their game object ids and whether each
    /// is enabled.
    /// </summary>
    /// <param name="limit">How many agents to list. Default 100, max 1000. AgentCount is always the full count.</param>
    [McpTool.ReadOnly( "navmesh_get_status" )]
    public static object GetStatus( [Sandbox.Range( 0, 1000 )] int limit = 100 )
    {
        var scene = ReadScene();
        var navMesh = scene.NavMesh;
        var agents = scene.Components.GetAll<NavMeshAgent>( FindMode.EverythingInDescendants ).ToList();

        return new
        {
            Scene = scene.Name,
            IsEnabled = navMesh.IsEnabled,
            IsGenerating = navMesh.IsGenerating,
            IsDirty = navMesh.IsDirty,
            DeferGeneration = navMesh.DeferGeneration,
            AgentHeight = navMesh.AgentHeight,
            AgentRadius = navMesh.AgentRadius,
            AgentStepSize = navMesh.AgentStepSize,
            AgentMaxSlope = navMesh.AgentMaxSlope,
            Bounds = new { Mins = navMesh.Bounds.Mins, Maxs = navMesh.Bounds.Maxs },
            AgentCount = agents.Count,
            AreaCount = scene.Components.GetAll<NavMeshArea>( FindMode.EverythingInDescendants ).Count(),
            LinkCount = scene.Components.GetAll<NavMeshLink>( FindMode.EverythingInDescendants ).Count(),
            Agents = agents.Take( limit ).Select( a => new { Id = a.GameObject.Id, Name = a.GameObject.Name, Enabled = a.Active, Speed = a.MaxSpeed, Position = a.GameObject.WorldPosition } ).ToArray()
        };
    }

    /// <summary>
    /// Find a path across the active scene's navmesh between two points, as an agent would walk it. Both
    /// points should be on or near walkable ground. Returns the waypoints, total distance and whether the
    /// path is Complete or only Partial (ends at the closest reachable spot). Run navmesh_generate first.
    /// </summary>
    /// <param name="from">Path start as 'x,y,z'.</param>
    /// <param name="to">Path end as 'x,y,z'.</param>
    [McpTool.ReadOnly( "navmesh_query_path" )]
    public static object QueryPath( Vector3 from, Vector3 to )
    {
        var navMesh = ReadScene().NavMesh;

        if ( !navMesh.IsEnabled )
            throw new Exception( "The scene's navmesh is off - turn it on with navmesh_generate or in the scene's NavMesh settings" );

        var path = navMesh.CalculatePath( new CalculatePathRequest { Start = from, Target = to } );

        if ( !path.IsValid )
        {
            throw new Exception( path.Status switch
            {
                NavMeshPathStatus.StartNotFound => $"No navmesh near the start {from} - pick a point on walkable ground, or rebuild with navmesh_generate",
                NavMeshPathStatus.TargetNotFound => $"No navmesh near the target {to} - pick a point on walkable ground, or rebuild with navmesh_generate",
                _ => $"No path between {from} and {to} ({path.Status}) - they may be on disconnected parts of the navmesh"
            } );
        }

        var points = path.Points.Select( p => p.Position ).ToArray();
        var distance = 0f;
        for ( int i = 1; i < points.Length; i++ )
            distance += points[i - 1].Distance( points[i] );

        return new { Status = path.Status.ToString(), WaypointCount = points.Length, Distance = MathF.Round( distance, 1 ), Waypoints = points };
    }

    private static NavMesh EnabledNavMesh()
    {
        var navMesh = ActiveSession().Scene.NavMesh;

        if ( !navMesh.IsEnabled )
            throw new Exception( "The scene's navmesh is off - turn it on with navmesh_generate or in the scene's NavMesh settings" );

        return navMesh;
    }

    // Null means "use position"; throws when neither a full box nor a position was given
    private static BBox? TileBounds( Vector3? position, Vector3? boundsMin, Vector3? boundsMax )
    {
        foreach ( var v in new[] { position, boundsMin, boundsMax } )
            if ( v is { } given ) RequireFinite( "position and bounds", given.x, given.y, given.z );

        if ( boundsMin is { } min && boundsMax is { } max )
            return new BBox( min, max );

        if ( boundsMin is not null || boundsMax is not null )
            throw new Exception( "Give both boundsMin and boundsMax, or just position" );

        if ( position is null )
            throw new Exception( "Give position ('x,y,z'), or boundsMin and boundsMax, for the tiles" );

        return null;
    }
}
