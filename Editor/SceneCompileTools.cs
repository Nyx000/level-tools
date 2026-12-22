using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Editor;
using Editor.Mcp;
using Sandbox;
using static LevelTools.McpHelpers;

namespace LevelTools;

[McpToolset( "scenecompile", "Static flags and the scene compiler - mark what never moves as static, see what Compile Scene would weld or skip, and run it" )]
public static class SceneCompileTools
{
    const int MaxListed = 100;

    /// <summary>
    /// Mark objects and everything under them as static (never moves), or clear it. Static geometry is what scenecompile_run
    /// welds. An object's static flag makes everything under it static too, so whatever has to move is refused with
    /// everything under it: a Rigidbody, a non-static Prop, ModelPhysics, a SkinnedModelRenderer, particles, a
    /// CharacterController, a PlayerController, a NavMeshAgent or a component from code outside the engine, on it or
    /// above it. An object with one of those below it isn't flagged either and comes back in Left; the rest are set.
    /// Clearing refuses nothing. IsStatic in the lists is what the engine reads after the call, and Through names the
    /// object holding the flag that makes it so. Changed and Already are counts; lists hold the first 100, with the
    /// full count beside them. One undo step: the user can undo this. Moving parts with no component of their own
    /// (an ActionGraph, a parent's script elsewhere) can't be seen: name them in except. Only directional lights and
    /// lights on static objects bake into a lightmap, so mark the lamps too.
    /// </summary>
    /// <param name="ids">Game object ids, from scene_tree or find_game_objects, all in one open scene.</param>
    /// <param name="isStatic">True marks them static, false clears it.</param>
    /// <param name="children">Also everything under them. False writes only the objects named, but a flag still makes everything under them static.</param>
    /// <param name="except">Ids to leave as they are, with everything under them. An object above one of them isn't changed when that would change it.</param>
    /// <param name="dryRun">True changes nothing and returns what would happen.</param>
    [McpTool( "scenecompile_set_static" )]
    public static object SetStatic( string[] ids, bool isStatic = true, bool children = true, string[] except = null, bool dryRun = false )
    {
        if ( ids is not { Length: > 0 } )
            throw new Exception( "ids is empty - give game object ids from scene_tree or find_game_objects" );

        var roots = ids.Select( FindByGuid ).Distinct().ToList();
        var kept = (except ?? []).Select( FindByGuid ).ToHashSet();
        var scene = roots[0].Scene;

        if ( roots.Concat( kept ).FirstOrDefault( x => x.Scene != scene ) is { } stray )
            throw new Exception( $"'{stray.Name}' {stray.Id} is in another open scene than '{roots[0].Name}' - make one call per scene" );

        var under = roots.SelectMany( x => x.GetAllObjects( false ) ).Distinct().ToList();
        var targets = (children ? under : roots).Where( x => !Lineage( x ).Any( kept.Contains ) ).ToList();

        if ( targets.Count == 0 )
            throw new Exception( "except covers every object in ids - leave out of except what should change" );

        var blocks = new Dictionary<GameObject, string>();
        void Block( GameObject go, string why )
        {
            foreach ( var above in Lineage( go ).Skip( 1 ) )
                blocks.TryAdd( above, why );
        }

        // Clearing above an excepted object changes it only when its flag comes from above
        foreach ( var go in kept.Where( x => isStatic || (x.IsStatic && !Flagged( x )) ) )
            Block( go, $"'{go.Name}' under it is in except" );

        var movers = new Dictionary<GameObject, string>();
        if ( isStatic )
        {
            foreach ( var go in under.Concat( roots.SelectMany( Lineage ) ).Distinct() )
                if ( Moves( go ) is { } why )
                    movers[go] = why;

            foreach ( var go in under.Where( movers.ContainsKey ) )
                Block( go, $"'{go.Name}' under it {movers[go]}" );
        }

        var write = new HashSet<GameObject>();
        var refused = new List<(GameObject Go, string Why)>();
        var left = new List<(GameObject Go, string Why)>();
        var changed = new List<GameObject>();
        var already = 0;

        foreach ( var go in targets )
        {
            if ( Lineage( go ).FirstOrDefault( movers.ContainsKey ) is { } mover )
                refused.Add( (go, mover == go ? movers[go] : $"under '{mover.Name}', which {movers[mover]}") );
            else if ( go.IsStatic == isStatic )
                already++;
            else if ( blocks.TryGetValue( go, out var why ) && (isStatic || Flagged( go )) )
                left.Add( (go, why) );
            else
            {
                changed.Add( go );
                if ( isStatic || Flagged( go ) ) write.Add( go );
            }
        }

        // The flag that will still hold an object static once the cleared ones are gone
        GameObject Holder( GameObject go ) => Lineage( go ).FirstOrDefault( x => Flagged( x ) && (isStatic || !write.Contains( x )) );

        var still = isStatic ? [] : changed.Where( x => Holder( x ) is not null ).ToList();

        // Decided before writing: Holder reads the flags as they are now
        object Row( GameObject go, string why )
        {
            var holder = Holder( go );
            return new { go.Id, go.Name, Why = why, IsStatic = holder is not null, Through = holder is null ? null : new { holder.Id, holder.Name } };
        }

        var result = new
        {
            DryRun = dryRun,
            Changed = changed.Except( still.Where( x => !write.Contains( x ) ) ).Count(),
            Already = already,
            RefusedCount = refused.Count,
            Refused = refused.Take( MaxListed ).Select( x => Row( x.Go, x.Why ) ).ToList(),
            LeftCount = left.Count,
            Left = left.Take( MaxListed ).Select( x => Row( x.Go, x.Why ) ).ToList(),
            StillStaticCount = still.Count,
            StillStatic = still.Take( MaxListed ).Select( x => Row( x, $"'{Holder( x ).Name}' above it is static" ) ).ToList(),
        };

        if ( !dryRun && write.Count > 0 )
        {
            var session = SessionOf( roots[0] );

            using var sceneScope = session.Scene.Push();
            using ( session.UndoScope( isStatic ? "Set Static" : "Clear Static" ).WithGameObjectChanges( write, GameObjectUndoFlags.Properties ).Push() )
            {
                foreach ( var go in write ) go.IsStatic = isStatic;
            }
        }

        return result;
    }

    // The flag as the object itself carries it; IsStatic also reads its ancestors'
    static bool Flagged( GameObject go ) => go.Flags.HasFlag( GameObjectFlags.Static );

    static IEnumerable<GameObject> Lineage( GameObject go )
    {
        for ( var x = go; x is not null and not Scene; x = x.Parent )
            yield return x;
    }

    // Disabled components count: the game may enable them
    static string Moves( GameObject go )
    {
        foreach ( var c in go.Components.GetAll( FindMode.EverythingInSelf ) )
        {
            switch ( c )
            {
                case Prop prop:
                    if ( prop.IsStatic ) continue;
                    return "has a Prop whose own IsStatic is off";
#pragma warning disable CS0612 // old scenes still carry the obsolete particle system, and it moves
                case Rigidbody or ModelPhysics or SkinnedModelRenderer or CharacterController or PlayerController or NavMeshAgent
                    or ParticleEffect or ParticleEmitter or ParticleController or ParticleRenderer or LegacyParticleSystem:
#pragma warning restore CS0612
                    return $"has a {c.GetType().Name}";
                case MissingComponent:
                    return "has a component whose code is missing";
            }

            // Code of the project or a library can move what it's on; only the engine's own components are known here
            if ( c.GetType().Assembly != typeof( Component ).Assembly )
                return $"has {c.GetType().Name}, a component from code outside the engine";
        }

        return null;
    }

    /// <summary>
    /// Run the editor's Compile Scene on the active scene and wait for it, or with dryRun report what it would do. It
    /// welds static meshes and props into a compiled copy that the game loads in place of the scene, and bakes what
    /// the scene has to bake; the editable scene keeps its objects. Every later save makes the welded geometry stale,
    /// so run it last. The scene must be saved and not playing; nothing is saved for you, except that a bake that
    /// writes references (a probe's texture) saves them into the scene. Not undoable: it writes files beside the scene.
    /// A run returns Done, Status, Stages with their seconds, Warnings, Skipped with the engine's reason,
    /// Statistics, and Error when it failed; "Nothing to compile" is a Status, not Done. It can take minutes, and while
    /// it bakes the editor may not answer other calls; playing or switching scene cancels it, and an edit fails it. Skipped lists active meshes and props only, the first 100 with the count beside.
    /// </summary>
    /// <param name="stages">Stages to run; empty runs all. The engine's are "Indirect Lighting", "Envmaps", "Lightmap" (only while the scene's Lighting mode is Lightmap), "Navigation mesh", "Geometry and collision" and "Terrain collision" (run it again after editing a terrain); dryRun lists the ones this scene has, with their jobs. One with 0 jobs has nothing to run.</param>
    /// <param name="clean">Delete everything the scene's earlier compiles and bakes wrote and rebuild all of it. Takes no stages.</param>
    /// <param name="dryRun">True changes nothing and returns Compiled (the welded geometry is current), CanCompile, Why not, Stages with their jobs, the meshes and props that would be welded, and Skipped.</param>
    [McpTool( "scenecompile_run" )]
    public static async Task<object> Run( string[] stages = null, bool clean = false, bool dryRun = false )
    {
        var all = stages is not { Length: > 0 };

        if ( clean && !all )
            throw new Exception( "clean rebuilds every stage, so it takes no stages - leave stages empty, or clean out" );

        var session = SceneCompileSession.Current;
        session.Refresh();
        var why = WhyNot( session );

        if ( why is not null && !dryRun )
            throw new Exception( why );

        if ( why is null && !all && stages.FirstOrDefault( x => !session.WorkGroups.ContainsKey( x ?? "" ) ) is { } unknown )
            throw new Exception( $"No stage '{unknown}' in this scene - it has {string.Join( ", ", session.WorkGroups.Keys.Select( x => $"'{x}'" ) )}" );

        if ( dryRun )
        {
            var report = ScannedReport( session );
            return new
            {
                Scene = session.Name,
                Compiled = session.IsCompiled,
                CanCompile = why is null,
                Why = why,
                Stages = session.WorkGroups.Select( x => new { Name = x.Key, Jobs = x.Value } ).ToList(),
                Meshes = report?.MeshCount ?? 0,
                Props = report?.PropCount ?? 0,
                SkippedCount = report?.Skipped.Count ?? 0,
                Skipped = Skipped( report ),
            };
        }

        var scene = session.Scene;

        // All three of these return without throwing when they refuse or fail; the session holds the outcome
        await (clean ? session.CleanCompileAsync() : all ? session.StartAsync() : session.StartAsync( stages.ToHashSet() ));

        if ( session.Scene != scene )
            throw new Exception( "The compile was cancelled because another scene became active - switch_scene back and run it again" );

        var statistics = session.Statistics;
        return new
        {
            Done = session.Status == "Done",
            session.Status,
            Stages = session.Stages.Select( x => new { x.Name, Seconds = Math.Round( x.Duration.TotalSeconds, 2 ) } ).ToList(),
            Warnings = session.Warnings.Select( x => new { Id = x.Component.IsValid() ? x.Component.GameObject.Id : (Guid?)null, x.Message } ).ToList(),
            Meshes = session.Report?.MeshCount ?? 0,
            Props = session.Report?.PropCount ?? 0,
            SkippedCount = session.Report?.Skipped.Count ?? 0,
            Skipped = Skipped( session.Report ),
            Statistics = statistics is null ? null : new { statistics.VertexCount, statistics.TriangleCount, statistics.FragmentCount, Seconds = Math.Round( statistics.Duration.TotalSeconds, 2 ) },
            Summary = session.Summary ?? [],
            session.Error,
        };
    }

    // Error can hold an earlier run's failure, which doesn't stop a new one, so CanCompile decides and the words follow
    static string WhyNot( SceneCompileSession session )
    {
        if ( session.CanCompile )
            return null;
        if ( session.Running )
            return $"A compile is already running ({session.Status}) - wait for it to finish";
        if ( !Game.IsPlaying && SceneEditorSession.Active is { IsPrefabSession: false, HasUnsavedChanges: true } )
            return "Save the scene before running Scene Compiler.";

        return session.Error ?? "Save the scene before compiling.";
    }

    // After a run, Report keeps that run's numbers until the scene is reopened; the fresh scan is only in this field
    static readonly FieldInfo SourcesField = typeof( SceneCompileSession ).GetField( "_sources", BindingFlags.Instance | BindingFlags.NonPublic );
    static readonly PropertyInfo SourcesReport = SourcesField?.FieldType.GetProperty( "Report" );

    static SceneCompileReport ScannedReport( SceneCompileSession session )
    {
        if ( SourcesReport is null )
            throw new Exception( "This s&box version has no SceneCompileSession._sources.Report, which the dry run counts meshes from - run without dryRun, or update Level Tools" );

        return SourcesField.GetValue( session ) is { } sources ? (SceneCompileReport)SourcesReport.GetValue( sources ) : null;
    }

    static object Skipped( SceneCompileReport report )
    {
        var reasons = EditorTypeLibrary.GetEnumDescription( typeof( SceneCompileSkipReason ) );
        return (report?.Skipped ?? []).Where( x => x.Component.IsValid() ).Take( MaxListed )
            .Select( x => new { x.Component.GameObject.Id, x.Component.GameObject.Name, Reason = reasons.GetEntry( x.Reason ).Title } ).ToList();
    }
}
