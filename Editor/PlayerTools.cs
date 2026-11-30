using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Editor.Mcp;
using Sandbox;
using Sandbox.Movement;
using static LevelTools.McpHelpers;

namespace LevelTools;

[McpToolset( "player", "The scene's player - its size and speeds, whether its body fits a spot or a line, and driving the real controller along a route in play" )]
public static class PlayerTools
{
    const float MaxTimeout = 60f;
    const int MaxPath = 64;
    const string Replaced = "a game that moves its player another way isn't covered";

    // PlayerController's own: the gap its feet keep from the floor, and how far its move tests draw the box in (which
    // also keeps tidy positions off a terrain's triangle edges, where a straight-down box cast misreports StartedSolid)
    const float FeetLift = 1f;
    const float Skin = 0.05f;
    const float StepTolerance = 0.095f;
    const float StepClearance = 0.5f;

    /// <summary>
    /// Whether the player's body fits at a spot, or all along a straight line, by the project's collision rules for
    /// the player's tags. Works in the editor without play mode. The body is a box Width across. Flat ground only: a
    /// slope or a flight of stairs reads as blocked - player_drive uses the engine's own movement. Blocked by a step
    /// no taller than StepHeight, it goes on at the height of its top; StepUp is that height (0 for none), and only one
    /// is taken. StoppedAt is where the feet stopped and By what stopped them. Body has the player's numbers: Width is
    /// BodyRadius, not twice it, and GroundAngle the steepest walkable slope in degrees. Without from only Body is returned.
    /// </summary>
    /// <param name="from">Where the feet start as 'x,y,z', on the ground. Empty returns only Body.</param>
    /// <param name="to">Where the feet end as 'x,y,z'. Empty checks standing at from.</param>
    /// <param name="ducked">Check the ducked body instead of the standing one.</param>
    /// <param name="id">Game object id of the PlayerController. Empty takes the scene's only active one.</param>
    /// <param name="prefab">Player prefab path, e.g. 'prefabs/player.prefab', for a game that spawns its player. Give instead of id.</param>
    [McpTool.ReadOnly( "player_fits" )]
    public static object Fits( string from = "", string to = "", bool ducked = false, string id = "", string prefab = "" )
    {
        var a = OptionalPoint( "from", from, "only the player's numbers" );
        var b = OptionalPoint( "to", to, "standing at from" ) ?? a;
        if ( a is null && b is not null ) throw new Exception( "to needs from - give both, or neither for only the player's numbers" );
        if ( a is { } p ) RequireFinite( "from", p.x, p.y, p.z );
        if ( b is { } q ) RequireFinite( "to", q.x, q.y, q.z );

        var scene = ReadScene();
        Require3D( scene );
        var player = string.IsNullOrWhiteSpace( prefab ) ? Controller( scene, id ) : PrefabController( prefab, id );

        var body = Body( player );
        if ( a is not { } start || b is not { } end ) return new { Body = body };

        var hit = Sweep( scene, player, start, end, ducked );
        var rise = 0f;
        if ( hit.Hit && !hit.StartedSolid && StepUp( scene, player, hit.EndPosition, end, ducked ) is { } step )
        {
            rise = step;
            hit = Sweep( scene, player, hit.EndPosition + Vector3.Up * rise, end + Vector3.Up * rise, ducked );
        }

        return new
        {
            Fits = !hit.Hit && !hit.StartedSolid,
            hit.StartedSolid,
            StoppedAt = hit.EndPosition,
            Distance = start.Distance( hit.EndPosition - Vector3.Up * rise ),
            By = hit.GameObject is { } by ? new { by.Id, by.Name, Tags = by.Tags.TryGetAll( true ).ToArray() } : null,
            StepUp = rise,
            Body = body,
        };
    }

    /// <summary>
    /// Drive the running game's own PlayerController along a route and report whether it arrives. Needs play mode.
    /// Places it at from, lets it settle, then walks or runs it straight at each point of to in turn with the engine's
    /// own movement; it doesn't jump, duck or climb ladders. Takes real time. Ends when it arrives (within 8 units
    /// sideways and a step up or down), moves under 2 units in half a second, or runs out of timeout. The controls,
    /// position, angles and velocity are put back afterwards; what it set off on the way (triggers, pickups, damage) is
    /// not. StoppedBy is what is ahead of it when it didn't arrive, null when nothing is. Path has its position every
    /// 0.25 s, spaced wider on a long drive to stay within 64.
    /// </summary>
    /// <param name="from">Where the feet start as 'x,y,z', on or just above the ground.</param>
    /// <param name="to">Points to reach in order, each 'x,y,z' at foot height.</param>
    /// <param name="run">Move at RunSpeed instead of WalkSpeed.</param>
    /// <param name="timeout">Real seconds to give it, above 0 and at most 60.</param>
    /// <param name="id">Game object id of the PlayerController. Empty takes the running scene's only active one.</param>
    [McpTool( "player_drive" )]
    public static async Task<object> Drive( string from, string[] to, bool run = false, float timeout = 10f, string id = "" )
    {
        var start = Point( "from", from );
        RequireFinite( "from", start.x, start.y, start.z );
        if ( to is null || to.Length == 0 ) throw new Exception( "to is empty - give at least one point to reach" );
        var route = to.Select( ( text, i ) =>
        {
            var point = Point( $"to[{i}]", text );
            RequireFinite( $"to[{i}]", point.x, point.y, point.z );
            return point;
        } ).ToArray();
        RequireFinite( "timeout", timeout );
        if ( timeout <= 0 || timeout > MaxTimeout ) throw new Exception( $"timeout {timeout} must be above 0 and at most {MaxTimeout} - split a longer route into several drives" );

        if ( !Game.IsPlaying || Game.ActiveScene is not { } scene )
            throw new Exception( "Not playing - play_start first, or use player_fits, which works in the editor" );
        if ( Game.IsPaused || scene.TimeScale <= 0 ) throw new Exception( "The game is paused - play_pause with paused false first" );
        Require3D( scene );

        var player = Controller( scene, id );
        RequireFree( player );

        var (position, rotation, eyes) = (player.WorldPosition, player.WorldRotation, player.EyeAngles);
        var (velocity, wish) = (player.Body.Velocity, player.WishVelocity);

        try
        {
            player.UseInputControls = false;
            Place( player, start, Vector3.Zero, Vector3.Zero );

            return await Follow( scene, player, route, run ? player.RunSpeed : player.WalkSpeed, timeout );
        }
        finally
        {
            // Stopping play destroys it, and then there is nothing to put back
            if ( player.IsValid() )
            {
                Place( player, position, velocity, wish );
                player.WorldRotation = rotation;
                player.EyeAngles = eyes;
                player.UseInputControls = true;
            }
        }
    }

    static async Task<object> Follow( Scene scene, PlayerController player, Vector3[] route, float speed, float timeout )
    {
        var clock = Stopwatch.StartNew();
        var step = Walk( player ).StepUpHeight * Scale( player );

        // It still counts as on its old ground until the next physics step
        var settled = Now( scene ) + 0.1f;
        while ( clock.Elapsed.TotalSeconds < timeout && (Now( scene ) < settled || (!player.IsOnGround && Now( scene ) < settled + 1f)) )
            await NextFrame( scene, player );

        var began = Now( scene );
        var path = new List<Vector3> { player.WorldPosition };
        var (highest, spacing, sampled) = (player.WorldPosition.z, 0.25f, began);
        var (mark, marked) = (player.WorldPosition, began);
        var next = 0;

        Vector3 Ahead() => (route[next] - player.WorldPosition).WithZ( 0 );

        while ( clock.Elapsed.TotalSeconds < timeout )
        {
            var (at, now) = (player.WorldPosition, Now( scene ));
            highest = MathF.Max( highest, at.z );

            while ( next < route.Length && Ahead().Length <= 8f && MathF.Abs( route[next].z - at.z ) <= MathF.Max( step, 1f ) ) next++;
            if ( next == route.Length ) break;

            if ( now - sampled >= spacing )
            {
                path.Add( at );
                sampled = now;
                if ( path.Count == MaxPath )
                {
                    path = path.Where( ( _, i ) => i % 2 == 0 ).ToList();
                    spacing *= 2;
                }
            }

            if ( now - marked >= 0.5f )
            {
                if ( at.Distance( mark ) < 2f ) break;
                (mark, marked) = (at, now);
            }

            player.WishVelocity = Ahead().Normal * speed;
            await NextFrame( scene, player );
        }

        var arrived = next == route.Length;
        var stopped = arrived ? null : InTheWay( scene, player, Ahead().Normal, step );

        return new
        {
            Arrived = arrived,
            End = player.WorldPosition,
            Seconds = Now( scene ) - began,
            HighestZ = highest,
            Path = path,
            StoppedBy = stopped is null ? null : new { stopped.Id, stopped.Name },
        };
    }

    // Real time, so a game paused midway is noticed instead of waited for
    static async Task NextFrame( Scene scene, PlayerController player )
    {
        await GameTask.DelayRealtime( 5 );

        if ( !scene.IsValid() || !Game.IsPlaying ) throw new Exception( "Play stopped during the drive - play_start, then drive again" );
        if ( !player.IsValid() ) throw new Exception( "The player was destroyed during the drive - look for something on the route that kills or respawns it" );
        if ( Game.IsPaused || scene.TimeScale <= 0 ) throw new Exception( "The game was paused during the drive - play_pause with paused false, then drive again" );
        if ( player.UseInputControls ) throw new Exception( "The game took the player's controls back during the drive - its own code sets UseInputControls" );
    }

    // Scene.TimeNow is internal
    static float Now( Scene scene )
    {
        using var scope = scene.Push();
        return Time.Now;
    }

    static void Place( PlayerController player, Vector3 position, Vector3 velocity, Vector3 wish )
    {
        player.WorldPosition = position;
        player.Transform.ClearInterpolation();
        if ( player.Body.IsValid() ) player.Body.Velocity = velocity;
        player.WishVelocity = wish;
    }

    static void RequireFree( PlayerController player )
    {
        var name = player.GameObject.Name;
        if ( player.IsProxy ) throw new Exception( $"'{name}' belongs to another client - give the id of this client's own player" );
        if ( !player.UseInputControls ) throw new Exception( $"'{name}' has UseInputControls off - a menu, a cutscene or another drive holds it; let it go first" );
        if ( player.Mode is not MoveModeWalk || !player.Body.IsValid() || !player.Body.Enabled || !player.Body.MotionEnabled )
            throw new Exception( $"'{name}' can't walk now (its mode is {player.Mode?.GetType().Name ?? "none"}) - a seat, ladder, water or a frozen body holds it; let it go first" );
        if ( player.IsDucking ) throw new Exception( $"'{name}' is ducked - stand it up first" );
    }

    // From step height up, so the slope under its feet isn't taken for what is ahead of it
    static GameObject InTheWay( Scene scene, PlayerController player, Vector3 direction, float step )
    {
        if ( direction.IsNearZeroLength ) return null;

        var at = player.WorldPosition;
        return Sweep( scene, player, at, at + direction * player.BodyRadius * Scale( player ), false, MathF.Max( step, FeetLift ) ).GameObject;
    }

    // As PlayerController.TraceBody, in the edit scene too and for either posture
    static SceneTraceResult Sweep( Scene scene, PlayerController player, Vector3 from, Vector3 to, bool ducked, float bottom = FeetLift )
    {
        var box = player.BodyBox( Scale( player ), Height( player, ducked ) / player.CurrentHeight );
        var maxs = box.Maxs - Skin;
        var mins = (box.Mins + Skin).WithZ( MathF.Min( bottom, maxs.z / 2 ) );

        return scene.Trace.Box( new BBox( mins, maxs ), from, to )
            .IgnoreGameObjectHierarchy( player.GameObject )
            .WithCollisionRules( player.Tags )
            .UseHitPosition()
            .Run();
    }

    // As PlayerController.TryStep: lift, just past the riser, set down. The rise, or null when there is no step to take
    static float? StepUp( Scene scene, PlayerController player, Vector3 at, Vector3 to, bool ducked )
    {
        var ahead = (to - at).WithZ( 0 );
        var walk = Walk( player );
        var step = walk.StepUpHeight * Scale( player );
        if ( step <= 0 || ahead.IsNearZeroLength ) return null;

        var up = Sweep( scene, player, at, at + Vector3.Up * (step + StepClearance), ducked );
        if ( up.StartedSolid ) return null;

        var over = Sweep( scene, player, up.EndPosition, up.EndPosition + ahead.Normal * StepClearance, ducked );
        if ( over.Hit ) return null;

        var down = Sweep( scene, player, over.EndPosition, over.EndPosition.WithZ( at.z - FeetLift ), ducked );
        if ( !down.Hit || down.StartedSolid || Vector3.GetAngle( down.Normal, Vector3.Up ) > walk.GroundAngle ) return null;

        var rise = down.HitPosition.z - at.z;
        return rise > StepTolerance && rise <= step + StepTolerance ? rise : null;
    }

    static object Body( PlayerController player )
    {
        var walk = Walk( player );

        return new
        {
            Width = player.BodyRadius * Scale( player ),
            Height = Height( player, false ),
            DuckedHeight = Height( player, true ),
            StepHeight = walk.StepUpHeight * Scale( player ),
            walk.GroundAngle,
            player.WalkSpeed,
            player.RunSpeed,
            Tags = player.Tags.TryGetAll().ToArray(),
        };
    }

    static float Scale( PlayerController player ) => MathF.Abs( player.WorldTransform.UniformScale );

    static float Height( PlayerController player, bool ducked ) => (ducked ? player.DuckedHeight : player.BodyHeight) * Scale( player );

    // The controller adds its walk mode when it wakes, so a prefab may have none yet and will get the defaults
    static MoveModeWalk Walk( PlayerController player ) => player.GetComponent<MoveModeWalk>( true ) ?? new MoveModeWalk();

    static PlayerController Controller( Scene scene, string id )
    {
        if ( !string.IsNullOrWhiteSpace( id ) )
        {
            if ( !Guid.TryParse( id, out var guid ) )
                throw new Exception( $"id '{id}' isn't a guid - leave it empty for the scene's only player, or give one find_game_objects shows" );
            if ( scene.Directory.FindByGuid( guid ) is not { } go || go is Scene )
                throw new Exception( $"id: no game object {guid} in '{scene.Name}' - find_game_objects shows the ids there" );

            return go.GetComponent<PlayerController>() ?? throw new Exception( $"'{go.Name}' has no enabled PlayerController (it has {Components( go )}) - {Replaced}" );
        }

        var all = scene.GetAllComponents<PlayerController>().Where( c => c.Active ).ToArray();
        return all.Length switch
        {
            1 => all[0],
            0 => throw new Exception( $"'{scene.Name}' has no active PlayerController - for a game that spawns its player, give player_fits its prefab, or play first; {Replaced}" ),
            _ => throw new Exception( $"'{scene.Name}' has {all.Length} players - give the id of one: {string.Join( ", ", all.Select( c => $"{c.GameObject.Name} {c.GameObject.Id}" ) )}" ),
        };
    }

    static PlayerController PrefabController( string prefab, string id )
    {
        if ( !string.IsNullOrWhiteSpace( id ) ) throw new Exception( "Give id or prefab, not both" );

        var root = GameObject.GetPrefab( prefab.Replace( '\\', '/' ).TrimStart( '/' ) )
            ?? throw new Exception( $"No prefab at '{prefab}' - asset_search with type 'prefab' lists them" );

        return root.GetComponentInChildren<PlayerController>( true )
            ?? throw new Exception( $"'{prefab}' has no PlayerController (its root has {Components( root )}) - {Replaced}" );
    }

    static string Components( GameObject go )
    {
        var names = go.Components.GetAll().Select( c => c.GetType().Name ).ToArray();
        return names.Length == 0 ? "no components" : string.Join( ", ", names );
    }

    static void Require3D( Scene scene )
    {
        if ( scene.PhysicsMode == ScenePhysicsMode.Physics2D ) throw new Exception( $"'{scene.Name}' is a 2D scene - the player tools only cover 3D" );
    }
}
