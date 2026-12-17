using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Editor.Mcp;
using Sandbox;
using Sandbox.Movement;
using static LevelTools.McpHelpers;
// Level Tools compiles inside a game's editor assembly, whose template has `global using Editor;`: Editor.Input would clash.
using Input = Sandbox.Input;

namespace LevelTools;

[McpToolset( "player", "The scene's player - its size and speeds, whether its body fits a spot or a line, and in play driving the real controller along a route and pressing input actions" )]
public static class PlayerTools
{
    const float MaxTimeout = 60f;
    const float MaxPress = 10f;
    const int MaxPath = 64;
    const float SpawnWait = 2f;
    const string Replaced = "a game that moves its player another way isn't covered";

    enum DriveOutcome { Arrived, Stuck, Timeout }

    // PlayerController's own: the gap its feet keep from the floor, and how far its move tests draw the box in (which
    // also keeps tidy positions off a terrain's triangle edges, where a straight-down box cast misreports StartedSolid)
    const float FeetLift = 1f;
    const float Skin = 0.05f;
    const float StepTolerance = 0.095f;
    const float StepClearance = 0.5f;

    /// <summary>
    /// Whether the player's body fits at a spot, or all along a straight line, by the project's collision rules for
    /// the player's tags. Works in the editor without play mode. The body is a box Width across. Flat ground only: a
    /// slope or a flight of stairs rising more than StepHeight reads as blocked - player_drive uses the engine's own
    /// movement. Blocked by a step, it climbs, over a rounded edge or low steps too, until it is StepHeight above from;
    /// StepUp is how far it climbed (0 for not at all), and it doesn't come down again. StoppedAt is where the feet stopped and By what
    /// stopped them. Without from only Body is returned, the player's numbers: Width is BodyRadius, not twice it, and
    /// GroundAngle the steepest walkable slope in degrees.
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

        if ( a is not { } start || b is not { } end ) return new { Body = Body( player ) };

        var hit = Sweep( scene, player, start, end, ducked );
        var rise = 0f;
        while ( hit.Hit && !hit.StartedSolid && StepUp( scene, player, hit.EndPosition, end, ducked, rise ) is { } step )
        {
            rise += step;
            hit = Sweep( scene, player, hit.EndPosition + Vector3.Up * step, end + Vector3.Up * rise, ducked );
        }

        return new
        {
            Fits = !hit.Hit && !hit.StartedSolid,
            hit.StartedSolid,
            StoppedAt = hit.EndPosition,
            Distance = start.Distance( hit.EndPosition - Vector3.Up * rise ),
            By = hit.GameObject is { } by ? new { by.Id, by.Name, Tags = by.Tags.TryGetAll( true ).ToArray() } : null,
            StepUp = rise,
        };
    }

    /// <summary>
    /// Drive the running game's own PlayerController along a route and report whether it arrives. Needs play mode;
    /// right after play_start it gives the player up to 2 s to appear.
    /// Places it at from, lets it settle, then walks or runs it straight at each point of to in turn with the engine's
    /// own movement; it doesn't jump, duck or climb ladders. Takes real time. Ends when it arrives (within 8 units
    /// sideways and a step up or down), moves under 2 units in half a second, or runs out of timeout; Outcome says
    /// which: Arrived, Stuck or Timeout. With the controls off the engine also stops mouse look and lets go of any press,
    /// hover and tooltip, so a press in progress ends when the drive starts. The controls, position, angles and velocity are put back afterwards; what it
    /// set off on the way (triggers, pickups, damage) is not. StoppedBy is what is ahead of it when it didn't arrive,
    /// null when nothing is. With path, Path has its position every 0.25 s, spaced wider on a long drive to stay within
    /// 64; without, it is null.
    /// </summary>
    /// <param name="from">Where the feet start as 'x,y,z', on or just above the ground.</param>
    /// <param name="to">Points to reach in order, each 'x,y,z' at foot height.</param>
    /// <param name="run">Move at RunSpeed instead of WalkSpeed.</param>
    /// <param name="timeout">Real seconds to give it, above 0 and at most 60.</param>
    /// <param name="id">Game object id of the PlayerController. Empty takes the running scene's only active one.</param>
    /// <param name="path">Also return the positions it passed through.</param>
    [McpTool( "player_drive" )]
    public static async Task<object> Drive( string from, string[] to, bool run = false, float timeout = 10f, string id = "", bool path = false )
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

        var (scene, player) = await Playing( id, ", or use player_fits, which works in the editor" );
        RequireFree( player );

        var (position, rotation, eyes) = (player.WorldPosition, player.WorldRotation, player.EyeAngles);
        var (velocity, wish) = (player.Body.Velocity, player.WishVelocity);

        try
        {
            player.UseInputControls = false;
            Place( player, start, Vector3.Zero, Vector3.Zero );

            return await Follow( scene, player, route, run ? player.RunSpeed : player.WalkSpeed, timeout, path );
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

    /// <summary>
    /// In play, hold an input action down for a moment, looking at something first if asked, and let it go again, as a
    /// key press would. Needs play mode (right after play_start it gives the player up to 2 s to appear); takes real time. For the player's use button (UseButton, 'use' by default)
    /// TookIt is the component the PlayerController pressed, Tooltip what it shows, and Refused says why nothing took
    /// it: nothing in reach (ReachLength from the eyes, scaled with the player, and not past a solid), or a component whose CanPress is false. What Press returns
    /// doesn't count; the engine ignores it. For any other action all three are null. The action is let go and, with lookAt,
    /// the eyes put back afterwards; what the press did is not.
    /// </summary>
    /// <param name="action">Input action name from the project's input settings, e.g. use, jump or attack1.</param>
    /// <param name="seconds">Real seconds to hold it, above 0 and at most 10. At least one frame.</param>
    /// <param name="lookAt">What to look at while pressing: 'x,y,z', or a game object id in the running scene for the centre of its bounds. Empty presses where the player looks.</param>
    /// <param name="id">Game object id of the PlayerController. Empty takes the running scene's only active one.</param>
    [McpTool( "player_press" )]
    public static async Task<object> Press( string action = "use", float seconds = 0.1f, string lookAt = "", string id = "" )
    {
        RequireFinite( "seconds", seconds );
        if ( seconds <= 0 || seconds > MaxPress ) throw new Exception( $"seconds {seconds} must be above 0 and at most {MaxPress}" );

        var (scene, player) = await Playing( id );
        var name = Input.ActionNames.FirstOrDefault( x => string.Equals( x, action, StringComparison.OrdinalIgnoreCase ) )
            ?? throw new Exception( $"No input action '{action}' - the project has {string.Join( ", ", Input.ActionNames )}" );
        RequireFree( player );
        if ( player.Pressed.IsValid() ) throw new Exception( $"'{player.GameObject.Name}' is already pressing '{player.Pressed.GameObject.Name}' - let that end first" );
        if ( Input.Suppressed ) throw new Exception( "The game has Input.Suppressed on, so no action reaches it - a menu or cutscene holds it; let it go first" );
        var target = LookTarget( scene, lookAt );

        var use = string.Equals( name, player.UseButton, StringComparison.OrdinalIgnoreCase );
        var (eyes, stale) = (player.EyeAngles, player.Pressed);
        var (aimed, held, heldFixed, done) = (0, 0, 0, false);
        var (clock, pressed) = (Stopwatch.StartNew(), new Stopwatch());
        object seen = null, result = new { TookIt = (object)null, Refused = (string)null, Tooltip = (object)null };

        // Every frame and every fixed step has its own sample of the actions, taken anew before its hook
        void Hold( ref int count, bool down )
        {
            if ( down || count > 0 )
            {
                Input.SetAction( name, down );
                Input.SetLastAction( name, count > 0 );
            }
            count = down ? count + 1 : 0;
        }

        void Update()
        {
            if ( !player.IsValid() ) return;
            if ( target is { } at && !(at - player.EyePosition).IsNearZeroLength ) player.EyeAngles = Rotation.LookAt( at - player.EyePosition ).Angles();

            // What it hovers is found during the frame, and may be gone by the end of the one that presses it
            if ( ++aimed <= 2 ) return;
            if ( !pressed.IsRunning )
            {
                seen = Describe( player.Hovered );
                pressed.Start();
            }
            Hold( ref held, pressed.Elapsed.TotalSeconds < seconds || aimed == 3 );
        }

        void Finish()
        {
            if ( use && held == 1 && player.IsValid() ) result = Outcome( scene, player, stale, seen );
            done = pressed.IsRunning && held == 0 && heldFixed == 0;
        }

        IDisposable[] hooks =
        [
            scene.AddHook( GameObjectSystem.Stage.StartUpdate, -10000, Update, nameof( PlayerTools ), "player_press" ),
            scene.AddHook( GameObjectSystem.Stage.StartFixedUpdate, -10000, () => Hold( ref heldFixed, held > 0 ), nameof( PlayerTools ), "player_press" ),
            scene.AddHook( GameObjectSystem.Stage.FinishUpdate, 10000, Finish, nameof( PlayerTools ), "player_press" ),
        ];

        try
        {
            while ( !done )
            {
                if ( clock.Elapsed.TotalSeconds > seconds + 5 ) throw new Exception( "The game ran too few frames to finish the press - check editor_status, then press again" );
                await NextFrame( scene, player, "press" );
            }

            return result;
        }
        finally
        {
            foreach ( var hook in hooks ) hook.Dispose();
            // Also drops the press kept for the next network send, which outlives play
            Input.Clear( name );
            if ( target is not null && player.IsValid() ) player.EyeAngles = eyes;
        }
    }

    static object Outcome( Scene scene, PlayerController player, Component stale, object seen )
    {
        var took = ReferenceEquals( player.Pressed, stale ) ? null : player.Pressed;
        var (refuses, at) = took is null ? Looked( scene, player ) : default;
        var tooltips = player.Tooltips.Where( t => ReferenceEquals( t.Pressable, took ?? (object)refuses ) );

        return new
        {
            TookIt = took is null ? null : Describe( took ) ?? seen,
            Refused = took is not null ? null
                : !player.EnablePressing || !player.UseLookControls ? "The player's pressing is off (EnablePressing or UseLookControls) - the action was still pressed, for the game's own code to take"
                : refuses is Component c ? $"'{c.GameObject.Name}' ({c.GetType().Name}) refused the press"
                : $"Nothing to press within {Reach( player ):0.#} units of the eyes - they look at {(at is null ? "nothing" : $"'{at.Name}'")} there",
            Tooltip = (object)tooltips.Select( t => new { t.Title, t.Description, t.Icon, t.Enabled } ).FirstOrDefault(),
        };
    }

    // The engine scales ReachLength with the player but keeps that private
    static float Reach( PlayerController player ) => player.ReachLength * MathF.Abs( player.WorldTransform.UniformScale );

    // As PlayerController.TryGetLookedAt, which keeps nothing of what refused
    static (Component.IPressable Refuses, GameObject At) Looked( Scene scene, PlayerController player )
    {
        GameObject first = null;
        var forward = player.Mode is null ? player.EyeAngles.Forward : player.EyeTransform.Forward;
        var reach = Reach( player );
        for ( var radius = 0f; radius <= 4f; radius += 2f )
        {
            // The sphere passes stop short of the solid the ray hit, so nothing behind a wall counts
            var length = reach - radius;
            if ( length <= 0f ) break;

            var hits = scene.Trace.Ray( player.EyePosition, player.EyePosition + forward * length )
                .IgnoreGameObjectHierarchy( player.GameObject ).Radius( radius ).HitTriggers().RunAll();

            foreach ( var hit in hits )
            {
                var go = hit.Collider?.GameObject ?? hit.GameObject;
                if ( !go.IsValid() ) continue;

                first ??= go;
                if ( go.Components.GetAll<Component.IPressable>( FindMode.InSelf | FindMode.InAncestors | FindMode.Enabled ).FirstOrDefault() is { } pressable )
                    return (pressable, first);
                if ( hit.Collider is null || !hit.Collider.IsTrigger )
                {
                    if ( radius == 0f ) reach = hit.Distance;
                    break;
                }
            }
        }

        return (null, first);
    }

    static object Describe( Component c ) => c.IsValid() ? new { c.GameObject.Id, c.GameObject.Name, Component = c.GetType().Name } : null;

    static Vector3? LookTarget( Scene scene, string lookAt )
    {
        if ( string.IsNullOrWhiteSpace( lookAt ) ) return null;
        if ( Guid.TryParse( lookAt, out var guid ) ) return ObjectIn( scene, "lookAt", guid ).GetBounds().Center;

        var at = Vector<Vector3>( "lookAt", lookAt, ", a game object id, or leave it empty to press where the player looks" );
        RequireFinite( "lookAt", at.x, at.y, at.z );
        return at;
    }

    // For about a second after play_start the running scene has no active player, even one placed in it. Read anew each
    // time round, as play can stop or change scene meanwhile
    static async Task<(Scene Scene, PlayerController Player)> Playing( string id, string orElse = "" )
    {
        var waited = Stopwatch.StartNew();
        while ( !PlayScene( orElse ).GetAllComponents<PlayerController>().Any( c => c.Active ) && waited.Elapsed.TotalSeconds < SpawnWait )
            await GameTask.DelayRealtime( 20 );

        var scene = PlayScene( orElse );
        return (scene, Controller( scene, id ));
    }

    static Scene PlayScene( string orElse = "" )
    {
        if ( !Game.IsPlaying || Game.ActiveScene is not { } scene ) throw new Exception( $"Not playing - play_start first{orElse}" );
        if ( Game.IsPaused || scene.TimeScale <= 0 ) throw new Exception( "The game is paused - play_pause with paused false first" );
        Require3D( scene );
        return scene;
    }

    static async Task<object> Follow( Scene scene, PlayerController player, Vector3[] route, float speed, float timeout, bool withPath )
    {
        var clock = Stopwatch.StartNew();
        var step = Walk( player ).StepUpHeight * Scale( player );

        // It still counts as on its old ground until the next physics step
        var settled = Now( scene ) + 0.1f;
        while ( clock.Elapsed.TotalSeconds < timeout && (Now( scene ) < settled || (!player.IsOnGround && Now( scene ) < settled + 1f)) )
            await DriveFrame( scene, player );

        var began = Now( scene );
        var path = new List<Vector3> { player.WorldPosition };
        var (highest, spacing, sampled) = (player.WorldPosition.z, 0.25f, began);
        var (mark, marked, moved) = (player.WorldPosition, began, 0f);
        var next = 0;
        var stuck = false;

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

            // The furthest it got, not where it ended up: turning back at a point, it can be where it was half a second ago
            moved = MathF.Max( moved, at.Distance( mark ) );
            if ( now - marked >= 0.5f )
            {
                stuck = moved < 2f;
                if ( stuck ) break;
                (mark, marked, moved) = (at, now, 0f);
            }

            player.WishVelocity = Ahead().Normal * speed;
            await DriveFrame( scene, player );
        }

        var arrived = next == route.Length;
        var stopped = arrived ? null : InTheWay( scene, player, Ahead().Normal, step );
        // Anything else left the loop by running out of time, the settle included
        var outcome = arrived ? DriveOutcome.Arrived : stuck ? DriveOutcome.Stuck : DriveOutcome.Timeout;

        return new
        {
            Arrived = arrived,
            Outcome = outcome.ToString(),
            End = player.WorldPosition,
            Seconds = Now( scene ) - began,
            HighestZ = highest,
            Path = withPath ? path : null,
            StoppedBy = stopped is null ? null : new { stopped.Id, stopped.Name },
        };
    }

    static async Task DriveFrame( Scene scene, PlayerController player )
    {
        await NextFrame( scene, player, "drive" );
        if ( player.UseInputControls ) throw new Exception( "The game took the player's controls back during the drive - its own code sets UseInputControls" );
    }

    // Real time, so a game paused midway is noticed instead of waited for
    static async Task NextFrame( Scene scene, PlayerController player, string what )
    {
        await GameTask.DelayRealtime( 5 );

        if ( !scene.IsValid() || !Game.IsPlaying ) throw new Exception( $"Play stopped during the {what} - play_start, then {what} again" );
        if ( !player.IsValid() ) throw new Exception( $"The player was destroyed during the {what} - look for something that kills or respawns it" );
        if ( Game.IsPaused || scene.TimeScale <= 0 ) throw new Exception( $"The game was paused during the {what} - play_pause with paused false, then {what} again" );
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

    // As PlayerController.TryStep: lift, just past the riser, set down. The rise, or null when there is no step to take.
    // The controller may step again from each height it reaches; here all of climbed counts towards one StepHeight
    static float? StepUp( Scene scene, PlayerController player, Vector3 at, Vector3 to, bool ducked, float climbed )
    {
        var ahead = (to - at).WithZ( 0 );
        var walk = Walk( player );
        var step = walk.StepUpHeight * Scale( player ) - climbed;
        if ( step <= 0 || ahead.IsNearZeroLength ) return null;

        var up = Sweep( scene, player, at, at + Vector3.Up * (step + StepClearance), ducked );
        if ( up.StartedSolid ) return null;

        // Its reach is a tick's walk on, past the steep part of a rounded edge; the short one is for a tread narrower than that
        foreach ( var reach in new[] { StepClearance + player.WalkSpeed / ProjectSettings.Physics.FixedUpdateFrequency, StepClearance } )
        {
            var over = Sweep( scene, player, up.EndPosition, up.EndPosition + ahead.Normal * reach, ducked );
            if ( over.Hit ) continue;

            var down = Sweep( scene, player, over.EndPosition, over.EndPosition.WithZ( at.z - FeetLift ), ducked );
            if ( !down.Hit || down.StartedSolid || Vector3.GetAngle( down.Normal, Vector3.Up ) > walk.GroundAngle ) continue;

            var rise = down.HitPosition.z - at.z;
            if ( rise > StepTolerance && rise <= step + StepTolerance ) return rise;
        }

        return null;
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
            var go = ObjectIn( scene, "id", guid );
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
