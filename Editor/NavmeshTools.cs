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

[McpToolset( "navmesh", "AI navigation - build the scene's navmesh and set the agent it is built for, place NavMeshAgent, NavMeshArea and NavMeshLink components, generate or unload tiles, and test paths. To add an agent, use add_component with type NavMeshAgent on an existing object, or create_game_object with components NavMeshAgent for a new one; MaxSpeed is its speed" )]
public static class NavmeshTools
{
    // Each search runs on the editor thread, and height alone would set how many there are
    const int MaxGridSearches = 65536;

    /// <summary>
    /// Deprecated, removed in a later release: use add_component with type NavMeshAgent on an existing object, or
    /// create_game_object with components NavMeshAgent for a new one, then set_component (MaxSpeed is its speed).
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
    [Obsolete( "Use add_component or create_game_object with NavMeshAgent; navmesh_create_agent is removed in a later release" )]
    [McpTool( "navmesh_create_agent" )]
    public static object CreateAgent( string id = "", string name = "NavMesh Agent", string position = "",
        float? height = null, float? radius = null, float? speed = null, float? acceleration = null,
        bool? updatePosition = null, bool? updateRotation = null, string parent = "" )
    {
        var at = OptionalPoint( "position", position, "the origin" ) ?? Vector3.Zero;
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

        return new { Id = go.Id, ComponentId = agent.Id, Name = go.Name, Parent = ParentOf( go ), Speed = agent.MaxSpeed, Radius = agent.Radius };
    }

    /// <summary>
    /// Create a game object with a NavMeshArea - a box volume that blocks the navmesh (the default) or
    /// marks it with an area definition, such as a higher cost to cross. A blocker removes exactly its box, so agents
    /// walk right up to it unless margin is given. A navmesh that is already built
    /// takes the area in by itself over the next frames, without navmesh_generate: it compares its areas
    /// every update and rebuilds the tiles under a changed one. The user can undo this. Returns the new
    /// object's id.
    /// </summary>
    /// <param name="position">World position of the box centre as 'x,y,z'. Default origin.</param>
    /// <param name="scale">World scale of the object as 'x,y,z'. The area's box is 100 units a side, so '2,2,1' covers 200x200x100; each above 0.</param>
    /// <param name="isBlocker">True stops navmesh generation inside the box entirely. Unset means true without an area and false with one; false needs an area.</param>
    /// <param name="area">Area definition (.navarea) path to mark the box with, from asset_search with type 'navarea', e.g. 'navigation/thin_ice.navarea'. Empty leaves none.</param>
    /// <param name="margin">How far beyond the box the area reaches sideways, in world units, 0 to 64. Default 0, exactly the box. Give a blocker the agent radius to keep agents a wall's distance from it.</param>
    /// <param name="name">Name for the new object.</param>
    /// <param name="parent">Parent game object id in the active scene, from scene_tree or find_game_objects. Empty puts the new object at the scene root. Position stays a world position: the object keeps its world transform under the parent.</param>
    [McpTool( "navmesh_create_area" )]
    public static object CreateArea( string position = "", string scale = "", bool? isBlocker = null, string name = "NavMesh Area", string parent = "", string area = "", float? margin = null )
    {
        var at = OptionalPoint( "position", position, "the origin" ) ?? Vector3.Zero;
        var size = OptionalPoint( "scale", scale, "1,1,1" );
        RequireFinite( "position", at.x, at.y, at.z );
        RequirePositive( "scale", size ?? Vector3.One );
        if ( margin is { } m && !(m >= 0 && m <= 64) )
            throw new Exception( $"margin {m} is outside 0 to 64 world units - the agent radius keeps agents a wall's distance from a blocker" );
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
        if ( size is { } sc ) go.WorldScale = sc;

        var component = go.Components.Create<NavMeshArea>();
        component.IsBlocker = isBlocker ?? definition is null;
        component.Area = definition;
        component.Margin = margin ?? 0;

        return new { Id = go.Id, Name = go.Name, Parent = ParentOf( go ), Position = go.WorldPosition, IsBlocker = component.IsBlocker, Area = definition?.ResourcePath, component.Margin };
    }

    private static NavMeshAreaDefinition AreaDefinitionAt( string path )
    {
        if ( ResourceLibrary.Get<NavMeshAreaDefinition>( path ) is { } definition )
            return definition;

        // Materials and other non-game resources needn't be loaded, so a mounted file counts as well
        var other = ResourceLibrary.Get<Resource>( path )?.GetType().Name
            ?? (Sandbox.FileSystem.Mounted.FileExists( path ) || Sandbox.FileSystem.Mounted.FileExists( path + "_c" ) ? $"{System.IO.Path.GetExtension( path )} file" : null);

        if ( other is not null )
            throw new Exception( $"'{path}' is a {other}, not a navmesh area definition - give a .navarea path from asset_search with type 'navarea'" );

        throw new Exception( $"No navmesh area definition at '{path}' - asset_search with type 'navarea' lists them, or make one with create_asset and type 'navarea'" );
    }

    /// <summary>
    /// Create a game object with a NavMeshLink - an off-mesh connection such as a jump, drop or ladder
    /// between two points near the navmesh. The object sits at the midpoint. The user can undo this.
    /// Returns the new object's id and its link type. Warnings has a line for each end too far from the navmesh to
    /// connect to it, against the navmesh as built now, and for a drop one when an agent of the navmesh's size can't
    /// leave its start (on a slope, inside something), has nowhere to land or may stop short of its end (against a sill);
    /// a two-way drop is checked from its higher end. It is null, not checked, when no navmesh is built or one is building.
    /// </summary>
    /// <param name="start">Link start in world space as 'x,y,z'.</param>
    /// <param name="end">Link end in world space as 'x,y,z'.</param>
    /// <param name="bidirectional">Whether agents can traverse end to start too. Unset keeps the component default.</param>
    /// <param name="name">Name for the new object.</param>
    /// <param name="type">The engine link type agents and animation pick the crossing by: jump, drop, ladder, climb, crawl, interact or teleport. Empty leaves a plain link that every agent takes. Stock NPCs only cross jump, drop, ladder and climb links, so crawl, interact and teleport need an agent set up to allow them.</param>
    /// <param name="parent">Parent game object id in the active scene, from scene_tree or find_game_objects. Empty puts the new object at the scene root. Start and end stay world positions: the object keeps its world transform under the parent.</param>
    [McpTool( "navmesh_create_link" )]
    public static object CreateLink( string start, string end, bool? bidirectional = null, string name = "NavMesh Link", string type = "", string parent = "" )
    {
        var (a, b) = (Point( "start", start ), Point( "end", end ));
        RequireFinite( "start and end", a.x, a.y, a.z, b.x, b.y, b.z );
        // Resolved before anything is created, so a refused type leaves no object or undo step behind
        var linkType = string.IsNullOrWhiteSpace( type ) ? null : LinkTypeNamed( type );
        var (session, parentGo) = CreationTarget( parent );
        var midpoint = (a + b) / 2f;

        using var sceneScope = session.Scene.Push();
        using var undoScope = session.UndoScope( "Create NavMesh Link" ).WithGameObjectCreations().Push();

        var go = CreateObject( name, midpoint, parentGo );

        var link = go.Components.Create<NavMeshLink>();
        link.LocalStartPosition = a - midpoint;
        link.LocalEndPosition = b - midpoint;
        if ( bidirectional is { } bd ) link.IsBiDirectional = bd;
        if ( linkType is not null ) link.Type = linkType;

        return new { Id = go.Id, Name = go.Name, Parent = ParentOf( go ), Position = go.WorldPosition, Start = a, End = b, Bidirectional = link.IsBiDirectional,
            Type = link.Type?.ResourceName, Warnings = LinkWarnings( session.Scene, link, a, b ) };
    }

    private static string[] LinkWarnings( Scene scene, NavMeshLink link, Vector3 start, Vector3 end )
    {
        var navMesh = scene.NavMesh;
        // Wider than any world, so null means no navmesh at all
        const float anywhere = 1_000_000f;
        if ( !navMesh.IsEnabled || navMesh.IsGenerating || navMesh.IsDirty || navMesh.GetClosestPoint( start, anywhere ) is null )
            return null;

        // The engine's own test for an end: a box a step tall or more, then the radius sideways only. Its answer,
        // WorldStartPositionOnNavmesh, comes with the next navigation update
        var radius = link.ConnectionRadius;
        var reach = new Vector3( radius, radius, MathF.Max( radius, navMesh.AgentStepSize ) );
        Vector3? Connected( Vector3 p ) => navMesh.GetClosestPoint( new BBox( p - reach, p + reach ) ) is { } hit && (hit - p).WithZ( 0 ).Length <= radius ? hit : null;

        if ( link.Type is not null && link.Type == NavMeshLinkType.Drop && Connected( start ) is { } from && Connected( end ) is { } to )
        {
            // Upward an NPC takes it as a jump, so a two-way link given low end first is a drop the other way
            var up = from.z < to.z;
            if ( from.z == to.z || up && !link.IsBiDirectional || (up ? DropFault( scene, to, from ) : DropFault( scene, from, to )) is not { } fault )
                return [];
            return [up ? $"Going down, from end to start (so the two are swapped here): {fault}" : fault];
        }

        return new[] { ("start", start), ("end", end) }.Where( e => Connected( e.Item2 ) is null )
            .Select( e => $"The {e.Item1} {e.Item2} has no navmesh within the link's ConnectionRadius of {radius}, so agents can't use it there; the closest is at {navMesh.GetClosestPoint( e.Item2, anywhere )} - move the end onto it (navmesh_sample_grid shows where it is), or run navmesh_generate if the ground there is new" )
            .ToArray();
    }

    // What stops a stock NPC as big as the navmesh's agent on a drop between two points on the navmesh: the tests of
    // NavigationLayer.PrepareDrop, then the fall
    private static string DropFault( Scene scene, Vector3 start, Vector3 end )
    {
        var navMesh = scene.NavMesh;
        var (radius, step) = (navMesh.AgentRadius, navMesh.AgentStepSize);

        // What every NPC is tagged; the project's rules say what it passes through, such as a ladder
        string[] npc = ["npc"];

        // The skin keeps the box off a terrain's triangle edges, where the engine misreports StartedSolid
        const float skin = 0.05f;
        SceneTraceResult Body( Vector3 from, Vector3 to, float bottom = 1, float grow = -skin ) =>
            scene.Trace.Box( new BBox( new Vector3( -radius - grow, -radius - grow, bottom ), new Vector3( radius + grow, radius + grow, MathF.Max( navMesh.AgentHeight, 2 ) ) ), from, to )
                .WithCollisionRules( npc ).WithoutTags( "trigger" ).Run();
        static string Name( SceneTraceResult r ) => r.GameObject is { } go ? $"'{go.Name}'" : "something";

        // The navmesh floats up to a few units over the ground an NPC's body stands on
        var ground = scene.Trace.Ray( start + Vector3.Up, start + Vector3.Down * (step + 4) ).WithCollisionRules( npc ).WithoutTags( "trigger" ).Run();
        if ( ground.Hit ) start = ground.EndPosition + Vector3.Up * 0.2f;

        var stand = Body( start, start );
        if ( stand.StartedSolid )
        {
            return ground.Hit && Vector3.GetAngle( ground.Normal, Vector3.Up ) is > 2 and var slope
                ? $"The drop starts on a slope of {slope:0} degrees, where stock NPCs refuse to drop: their box starts inside it - start it on flat ground, or on a small level ledge at the edge"
                : $"The drop starts inside {Name( stand )}, so stock NPCs refuse it - move the start {radius:0.#} units clear of it";
        }

        var direction = (end - start).WithZ( 0 ).Normal;
        var outside = end.WithZ( start.z );
        var reach = radius * 2 + step + 2;
        var under = -MathF.Max( step, 4 ) - 2;
        var edge = Body( outside, start, under );
        if ( edge.StartedSolid ) edge = Body( outside + direction * reach, start, under );
        if ( edge.StartedSolid )
            return $"There is no clear space past the edge at the height of the ledge: {Name( edge )} is there, so stock NPCs refuse it - move the end further out, or clear {radius * 2:0.#} units beyond the edge";
        var departure = edge.Hit ? (edge.EndPosition + direction * 2).WithZ( start.z ) : start;
        var across = Body( start, departure );
        if ( across.Hit )
        {
            var lift = Vector3.Up * step;
            var up = Body( start, start + lift );
            across = up.Hit ? up : Body( start + lift, departure + lift );
        }
        if ( across.Hit )
            return $"{Name( across )} stands between the drop's start and the edge, so stock NPCs refuse it - move one of them";

        // An NPC that clears the ledge only past the link's end lands that much further out, if it can stand there
        var landing = end;
        if ( Vector3.Dot( departure - end, direction ) is > 0 and var beyond )
        {
            var wanted = end + direction * beyond;
            var extents = new Vector3( radius, radius, MathF.Max( step, 4 ) );
            if ( navMesh.GetClosestPoint( new BBox( wanted - extents, wanted + extents ) ) is not { } point || point.Distance( end ) > reach
                || Vector3.Dot( point - departure, direction ) < -0.1f || Body( point, point ).StartedSolid )
                return $"An NPC only clears the ledge {beyond:0.#} units past the link's end, and there is no navmesh it fits on there, so stock NPCs refuse it - move the end out to walkable ground clear of the ledge";
            landing = point;
        }

        var fall = Body( landing.WithZ( start.z ), landing, grow: skin );
        return fall.StartedSolid || (fall.Hit && fall.EndPosition.z > landing.z + step)
            ? $"The drop comes down against {Name( fall )}, where an NPC whose NavigationLayer moves it kinematically can stop and give up - move the end {radius:0.#} units clear of it"
            : null;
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
    /// <param name="height">How far above and below center.z to look for the navmesh, above 0. Searched in slabs as tall as the agent's step (18 by default); points times slabs is at most 65536, so 1024 points reach 1152.</param>
    [McpTool.ReadOnly( "navmesh_sample_grid" )]
    public static object SampleGrid( string center, string size, int columns = 16, int rows = 16, float height = 100f )
    {
        var points = GridPoints( Point( "center", center ), Vector<Vector2>( "size", size ), columns, rows, height );
        var navMesh = ReadScene().NavMesh;

        if ( !navMesh.IsEnabled )
            throw new Exception( "The scene's navmesh is off - turn it on with navmesh_generate or in the scene's NavMesh settings" );
        if ( navMesh.IsGenerating || navMesh.IsDirty )
            throw new Exception( "The navmesh is generating or waiting for a full rebuild - wait a moment and check navmesh_get_status" );

        // The nearest-polygon query takes the polygons whose bounds touch the box, then returns the nearest point on
        // the best one at any distance, so a hit only counts inside the box, as the engine bounds its own ladder
        // search. Slabs no taller than a step keep a ledge's edge from beating the floor under the point.
        var step = MathF.Max( navMesh.AgentStepSize, 1f );
        var most = MaxGridSearches / points.Length;
        var slabs = MathF.Ceiling( height / step );
        if ( height > most * step )
            throw new Exception( $"height {height} takes {slabs} searches at each of the {points.Length} points, over the {MaxGridSearches} limit in all - keep height to {most * step} for this grid, or use fewer columns and rows" );
        slabs = MathF.Min( slabs, most ); // the division can round up past it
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
    /// Build the active scene's whole navmesh from its static and keyframed colliders, leaving out bodies with a tag
    /// in the scene's ExcludedBodies ('nonav' by default; navmesh_get_status lists them), and wait for it to
    /// finish. Turns the scene's navmesh on if it was off and marks the scene unsaved, since that setting saves with it. Not
    /// undoable; a rebuild replaces the previous mesh. Saving the scene in the editor bakes it to
    /// navmesh/baked.navdata in the scene's folder, so it loads without rebuilding. A hollow closed block taller
    /// than the agent gets a floor inside, by the engine's design. Check the outcome with navmesh_get_status or
    /// navmesh_query_path.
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
    /// overlapping a box. For open worlds with deferred generation (navmesh_set_agent). Returns
    /// at once; not undoable. Needs the scene's navmesh on - navmesh_get_status shows IsEnabled. The rebuild
    /// sets no flag navmesh_get_status or navmesh_sample_grid can read, so check it a few frames later.
    /// </summary>
    /// <param name="position">A world position inside the tile as 'x,y,z'. Used when the bounds are empty.</param>
    /// <param name="boundsMin">Box minimum corner as 'x,y,z'. Give with boundsMax instead of position.</param>
    /// <param name="boundsMax">Box maximum corner as 'x,y,z'. Give with boundsMin instead of position.</param>
    [McpTool( "navmesh_generate_tile" )]
    public static string GenerateTile( string position = "", string boundsMin = "", string boundsMax = "" )
    {
        var navMesh = EnabledNavMesh();

        var (bounds, at) = TileTarget( position, boundsMin, boundsMax );

        if ( bounds is { } box )
        {
            navMesh.RequestTilesGeneration( box );
            return $"Queued navmesh tiles overlapping {box.Mins} to {box.Maxs} for generation";
        }

        navMesh.RequestTileGeneration( at );
        return $"Queued the navmesh tile at {at} for generation";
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
    public static string UnloadTile( string position = "", string boundsMin = "", string boundsMax = "" )
    {
        var navMesh = EnabledNavMesh();

        var (bounds, at) = TileTarget( position, boundsMin, boundsMax );

        if ( bounds is { } box )
        {
            navMesh.UnloadTiles( box );
            return $"Unloaded navmesh tiles overlapping {box.Mins} to {box.Maxs}";
        }

        navMesh.UnloadTile( at );
        return $"Unloaded the navmesh tile at {at}";
    }

    /// <summary>
    /// Deprecated, removed in a later release: use navmesh_set_agent with deferGeneration.
    /// Turn deferred navmesh generation on or off for the active scene. When on, loading the scene builds
    /// no tiles and baked data is ignored - generate them on demand with navmesh_generate_tile. Saves with
    /// the scene. The user can undo this.
    /// </summary>
    /// <param name="enabled">True to defer tile generation, false to build every tile on load.</param>
    [Obsolete( "Use navmesh_set_agent with deferGeneration; navmesh_set_defer_generation is removed in a later release" )]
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
    /// Set the size and abilities of the agent the active scene's navmesh is built for, and what it is built from: which
    /// bodies, within which bounds, and with drops, jumps and ladders generated or not; what isn't given stays.
    /// A navmesh that is on rebuilds itself for them over the next frames, the old one answering until then, and
    /// nothing shows when it is done: run navmesh_generate to wait for it. With the navmesh off or generation deferred
    /// nothing is rebuilt, and Next says what to run. The three Max
    /// settings for drops and jumps only act while generateLinks is on. Saves with the scene. The user can
    /// undo this, which rebuilds it the same way. Returns the settings before and after.
    /// </summary>
    /// <param name="height">Agent height in units, at least 4: how much headroom walkable ground needs.</param>
    /// <param name="radius">Agent radius in units, 0 to 508: the gap kept from walls and edges.</param>
    /// <param name="step">Tallest step it climbs, in units, up to height.</param>
    /// <param name="maxSlope">Steepest slope it walks, 0 to 90 degrees.</param>
    /// <param name="maxDrop">Highest ledge a generated link drops off, in units.</param>
    /// <param name="maxJumpDistance">Widest gap a generated link jumps, in units, up to 1020 minus 4 times radius.</param>
    /// <param name="maxJumpHeight">Highest a generated link jumps up, in units.</param>
    /// <param name="generateLinks">Whether the navmesh makes its own links: drops, jumps, and ladders from box triggers tagged 'ladder'. navmesh_get_status lists them once built; they aren't saved. Needs a radius of 166 or less.</param>
    /// <param name="excludeTags">Leave out bodies with any of these tags; replaces the list, which is 'nonav' by default. An empty list leaves none out.</param>
    /// <param name="includeTags">Build only from bodies with one of these tags; replaces the list. An empty list takes all.</param>
    /// <param name="bounds">Build only inside this world box, its corners as 'x,y,z;x,y,z', or 'auto' to fit the geometry again.</param>
    /// <param name="deferGeneration">True builds no tiles when the scene loads and ignores baked data: make them with navmesh_generate_tile.</param>
    [McpTool( "navmesh_set_agent" )]
    public static object SetAgent( float? height = null, float? radius = null, float? step = null, float? maxSlope = null,
        float? maxDrop = null, float? maxJumpDistance = null, float? maxJumpHeight = null, bool? generateLinks = null,
        string[] excludeTags = null, string[] includeTags = null, string bounds = "", bool? deferGeneration = null )
    {
        // The engine keeps any number, and quietly builds with the nearest of these (NavMesh.CreateSettings)
        const float most = 32767 * 4;
        (string Name, float? Value, float Min, float Max)[] given =
        [
            ("height", height, 4, most), ("radius", radius, 0, 508), ("step", step, 0, most), ("maxSlope", maxSlope, 0, 90),
            ("maxDrop", maxDrop, 0, most), ("maxJumpDistance", maxJumpDistance, 0, most), ("maxJumpHeight", maxJumpHeight, 0, most),
        ];
        if ( given.All( x => x.Value is null ) && generateLinks is null && excludeTags is null && includeTags is null && string.IsNullOrWhiteSpace( bounds ) && deferGeneration is null )
            throw new Exception( $"Give at least one of {string.Join( ", ", given.Select( x => x.Name ) )}, generateLinks, excludeTags, includeTags, bounds, deferGeneration - navmesh_get_status shows them as they are" );
        foreach ( var (name, value, min, max) in given )
        {
            if ( value is not { } v ) continue;
            RequireFinite( name, v );
            if ( v < min || v > max ) throw new Exception( $"{name} {v} must be {min} to {max}" );
        }

        var session = ActiveSession();
        var navMesh = session.Scene.NavMesh;
        var before = AgentSettings.Of( navMesh );
        var after = new AgentSettings( height ?? before.Height, radius ?? before.Radius, step ?? before.Step, maxSlope ?? before.MaxSlope,
            maxDrop ?? before.MaxDrop, maxJumpDistance ?? before.MaxJumpDistance, maxJumpHeight ?? before.MaxJumpHeight,
            generateLinks ?? before.GenerateLinks, excludeTags?.Select( ProjectTools.GameObjectTag ).ToArray() ?? before.ExcludeTags, includeTags?.Select( ProjectTools.GameObjectTag ).ToArray() ?? before.IncludeTags,
            string.IsNullOrWhiteSpace( bounds ) ? before.CustomBounds : BoundsGiven( bounds ), deferGeneration ?? before.DeferGeneration );

        // What they come to together, where the engine builds with a lower step, a shorter jump or no links without a word
        // (NavMesh.CreateSettings, CreateLinkSettings)
        if ( (height ?? step) is not null && after.Step > after.Height )
            throw new Exception( $"step {after.Step} is above height {after.Height}, the most the engine takes - lower step or raise height" );
        var links = after.GenerateLinks && (generateLinks is not null || (radius ?? maxJumpDistance) is not null);
        if ( links && after.Radius > 166 )
            throw new Exception( $"radius {after.Radius} is too large for generateLinks: the engine makes none above 166 - lower radius or turn generateLinks off" );
        var jump = MathF.Max( 1020 - 4 * after.Radius, 0 );
        if ( (links || maxJumpDistance is not null) && after.MaxJumpDistance > jump )
            throw new Exception( $"maxJumpDistance {after.MaxJumpDistance} is above {jump}, the most at radius {after.Radius} (1020 minus 4 times it) - lower one of them" );

        // A tile on its own is built for the agent and links of the navmesh it goes into; only the tags are read each time
        var tagsOnly = after == before with { ExcludeTags = after.ExcludeTags, IncludeTags = after.IncludeTags, DeferGeneration = after.DeferGeneration };

        after.Apply( navMesh );
        session.AddUndo( "NavMesh Agent", () => before.Apply( navMesh ), () => after.Apply( navMesh ) );
        session.HasUnsavedChanges = true;

        var next = !navMesh.IsEnabled ? "The navmesh is off - run navmesh_generate to build it with these settings"
            : navMesh.DeferGeneration ? tagsOnly ? "Generation is deferred, so the tiles as built keep the old tags - run navmesh_generate_tile where they matter, or navmesh_generate for all of them"
                : "Generation is deferred, so the navmesh keeps the old settings until all of it is rebuilt - run navmesh_generate"
            : "The navmesh rebuilds over the next frames, and the old one answers until then - run navmesh_generate to wait for the new one";

        return new { Before = before, After = after, navMesh.GenerateLinks, Next = next };
    }

    // Null is automatic: the engine fits the box to the geometry
    private static BBox? BoundsGiven( string bounds )
    {
        if ( bounds.Trim().Equals( "auto", StringComparison.OrdinalIgnoreCase ) ) return null;

        var corners = bounds.Split( ';' );
        if ( corners.Length != 2 ) throw new Exception( $"bounds '{bounds}' isn't a box - give two corners as 'x,y,z;x,y,z', or 'auto'" );
        var (a, b) = (Point( "bounds", corners[0] ), Point( "bounds", corners[1] ));
        RequireFinite( "bounds", a.x, a.y, a.z, b.x, b.y, b.z );
        var box = new BBox( Vector3.Min( a, b ), Vector3.Max( a, b ) );
        RequirePositive( "The size of bounds", box.Size );
        return box;
    }

    private readonly record struct AgentSettings( float Height, float Radius, float Step, float MaxSlope, float MaxDrop, float MaxJumpDistance, float MaxJumpHeight,
        bool GenerateLinks, string[] ExcludeTags, string[] IncludeTags, BBox? CustomBounds, bool DeferGeneration )
    {
        internal static AgentSettings Of( NavMesh m ) =>
            new( m.AgentHeight, m.AgentRadius, m.AgentStepSize, m.AgentMaxSlope, m.AgentMaxDrop, m.AgentMaxJumpDistance, m.AgentMaxJumpHeight,
                m.GenerateLinks, m.ExcludedBodies?.TryGetAll().ToArray() ?? [], m.IncludedBodies?.TryGetAll().ToArray() ?? [], m.CustomBounds ? m.Bounds : null, m.DeferGeneration );

        internal void Apply( NavMesh m )
        {
            (m.AgentHeight, m.AgentRadius, m.AgentStepSize, m.AgentMaxSlope) = (Height, Radius, Step, MaxSlope);
            (m.AgentMaxDrop, m.AgentMaxJumpDistance, m.AgentMaxJumpHeight) = (MaxDrop, MaxJumpDistance, MaxJumpHeight);
            (m.GenerateLinks, m.DeferGeneration, m.CustomBounds) = (GenerateLinks, DeferGeneration, CustomBounds is not null);
            (m.ExcludedBodies, m.IncludedBodies) = (new TagSet( ExcludeTags ), new TagSet( IncludeTags ));
            if ( CustomBounds is { } box ) m.Bounds = box;

            // As the editor's own navmesh settings do. Off, the flag would stay set; deferred, it would queue every tile of an open world
            if ( m.IsEnabled && !m.DeferGeneration ) m.SetDirty();
        }
    }

    /// <summary>
    /// The navigation state of the active scene - whether the navmesh is on, generating or dirty, deferred
    /// generation, its agent and generated-link settings and bounds, and the NavMeshAgent, NavMeshArea and NavMeshLink
    /// counts, disabled components included, and the body tags generation leaves out (ExcludedBodies) or keeps only (IncludedBodies, empty for all). Lists the agents with their game object ids and whether each
    /// is enabled, and the links with their game object ids, whether each is enabled, Type (null for a plain link) and world Start and End.
    /// IsGenerated marks a link the navmesh made (generateLinks of navmesh_set_agent): it isn't saved, and edits to it are
    /// ignored. StartOnNavmesh and EndOnNavmesh are where its ends meet the navmesh, null for an end agents can't use; a new or moved
    /// link has them a frame later.
    /// </summary>
    /// <param name="limit">How many agents, and how many links, to list. Default 100, max 1000. AgentCount and LinkCount are always the full counts.</param>
    [McpTool.ReadOnly( "navmesh_get_status" )]
    public static object GetStatus( [Sandbox.Range( 0, 1000 )] int limit = 100 )
    {
        var scene = ReadScene();
        var navMesh = scene.NavMesh;
        var agents = scene.Components.GetAll<NavMeshAgent>( FindMode.EverythingInDescendants ).ToList();
        var links = scene.Components.GetAll<NavMeshLink>( FindMode.EverythingInDescendants ).ToList();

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
            navMesh.GenerateLinks,
            navMesh.AgentMaxDrop,
            navMesh.AgentMaxJumpDistance,
            navMesh.AgentMaxJumpHeight,
            Bounds = new { Mins = navMesh.Bounds.Mins, Maxs = navMesh.Bounds.Maxs },
            navMesh.CustomBounds,
            ExcludedBodies = navMesh.ExcludedBodies?.TryGetAll().ToArray() ?? [],
            IncludedBodies = navMesh.IncludedBodies?.TryGetAll().ToArray() ?? [],
            AgentCount = agents.Count,
            AreaCount = scene.Components.GetAll<NavMeshArea>( FindMode.EverythingInDescendants ).Count(),
            LinkCount = links.Count,
            GeneratedLinkCount = links.Count( l => l.IsGenerated ),
            Agents = agents.Take( limit ).Select( a => new { Id = a.GameObject.Id, Name = a.GameObject.Name, Enabled = a.Active, Speed = a.MaxSpeed, Position = a.GameObject.WorldPosition } ).ToArray(),
            Links = links.Take( limit ).Select( l => new { Id = l.GameObject.Id, Enabled = l.Active, Type = l.Type?.ResourceName, Start = l.WorldStartPosition, End = l.WorldEndPosition,
                l.IsGenerated, StartOnNavmesh = l.WorldStartPositionOnNavmesh, EndOnNavmesh = l.WorldEndPositionOnNavmesh } ).ToArray()
        };
    }

    /// <summary>
    /// Find a path across the active scene's navmesh between two points, as an agent would walk it. Both
    /// points should be on or near walkable ground. Returns the waypoints, total distance and whether the
    /// path is Complete or only Partial (ends at the closest reachable spot). Each end is first moved to the nearest
    /// navmesh, up to 256 units away, so Complete alone doesn't mean it reaches the point given: StartOffset and EndOffset
    /// are how far sideways the path's ends are from from and to, and Warnings names an end moved further than standing at
    /// the edge of the ground explains, or to another level; null when there is none. Run navmesh_generate first.
    /// </summary>
    /// <param name="from">Path start as 'x,y,z'.</param>
    /// <param name="to">Path end as 'x,y,z'.</param>
    [McpTool.ReadOnly( "navmesh_query_path" )]
    public static object QueryPath( string from, string to )
    {
        var (start, target) = (Point( "from", from ), Point( "to", to ));
        var navMesh = ReadScene().NavMesh;

        if ( !navMesh.IsEnabled )
            throw new Exception( "The scene's navmesh is off - turn it on with navmesh_generate or in the scene's NavMesh settings" );

        var path = navMesh.CalculatePath( new CalculatePathRequest { Start = start, Target = target } );

        if ( !path.IsValid )
        {
            throw new Exception( path.Status switch
            {
                NavMeshPathStatus.StartNotFound => $"No navmesh near the start {start} - pick a point on walkable ground, or rebuild with navmesh_generate",
                NavMeshPathStatus.TargetNotFound => $"No navmesh near the target {target} - pick a point on walkable ground, or rebuild with navmesh_generate",
                _ => $"No path between {start} and {target} ({path.Status}) - they may be on disconnected parts of the navmesh"
            } );
        }

        var points = path.Points.Select( p => p.Position ).ToArray();
        var distance = 0f;
        for ( int i = 1; i < points.Length; i++ )
            distance += points[i - 1].Distance( points[i] );

        var warnings = new List<string>();
        if ( Moved( navMesh, start, points[0] ) ) warnings.Add( MovedWarning( "start", start, points[0] ) );
        // A partial path ends short of the target anyway, as its Status says
        if ( path.Status == NavMeshPathStatus.Complete && Moved( navMesh, target, points[^1] ) ) warnings.Add( MovedWarning( "end", target, points[^1] ) );

        return new
        {
            Status = path.Status.ToString(),
            WaypointCount = points.Length,
            Distance = MathF.Round( distance, 1 ),
            Waypoints = points,
            StartOffset = MathF.Round( Sideways( start, points[0] ), 1 ),
            EndOffset = MathF.Round( Sideways( target, points[^1] ), 1 ),
            Warnings = warnings.Count > 0 ? warnings : null,
        };
    }

    private static float Sideways( Vector3 a, Vector3 b ) => (a - b).WithZ( 0 ).Length;

    // The navmesh stops an agent radius and up to a 4 unit cell short of an edge or a wall, so a point right at one
    // moves that far, and one right at a corner that far both ways (measured at radius 16: 20 and 28.3). Up and down, a
    // point may be given at eye height
    private static bool Moved( NavMesh navMesh, Vector3 given, Vector3 at ) =>
        Sideways( given, at ) > (navMesh.AgentRadius + 4f) * 1.42f || MathF.Abs( given.z - at.z ) > navMesh.AgentHeight;

    private static string MovedWarning( string end, Vector3 given, Vector3 at ) =>
        $"The {end} {given} isn't on the navmesh: the path uses {at}, {Sideways( given, at ):0.#} units sideways and {MathF.Abs( given.z - at.z ):0.#} up or down from it, which may be across a wall or on another level - give a point on walkable ground (navmesh_sample_grid shows where it is), or run navmesh_generate if the ground there is new";

    private static NavMesh EnabledNavMesh()
    {
        var navMesh = ActiveSession().Scene.NavMesh;

        if ( !navMesh.IsEnabled )
            throw new Exception( "The scene's navmesh is off - turn it on with navmesh_generate or in the scene's NavMesh settings" );

        return navMesh;
    }

    // A null box means "use position"; throws when neither a full box nor a position was given
    private static (BBox? Box, Vector3 Position) TileTarget( string position, string boundsMin, string boundsMax )
    {
        var at = OptionalPoint( "position", position, "a box from boundsMin to boundsMax" );
        var lo = OptionalPoint( "boundsMin", boundsMin, "the tile at position" );
        var hi = OptionalPoint( "boundsMax", boundsMax, "the tile at position" );

        foreach ( var v in new[] { at, lo, hi } )
            if ( v is { } given ) RequireFinite( "position and bounds", given.x, given.y, given.z );

        if ( lo is { } min && hi is { } max )
            return (new BBox( min, max ), default);

        if ( lo is not null || hi is not null )
            throw new Exception( "Give both boundsMin and boundsMax, or just position" );

        return (null, at ?? throw new Exception( "Give position ('x,y,z'), or boundsMin and boundsMax, for the tiles" ));
    }
}
