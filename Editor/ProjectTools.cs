using System;
using System.Collections.Generic;
using System.Linq;
using Editor;
using Editor.Mcp;
using Sandbox;
using Sandbox.Physics;

namespace LevelTools;

[McpToolset( "project", "Project settings an agent cannot reach cleanly elsewhere - the physics collision rule matrix, and the game object tags its rules act on" )]
public static class ProjectTools
{
    /// <summary>
    /// Read the project's collision rules: each tag's default result and every tag pair's explicit result.
    /// A pair's rule wins over the defaults; with no pair, the less colliding of the two defaults applies,
    /// and Unset means Collide. Give two tags to also get the Effective result between them, as a trace reads it,
    /// and Bodies, between two physics bodies with those tags. Bodies also carry a hidden 'solid' tag: the least
    /// colliding of the pairs that apply wins, and defaults only count when none does, so a solid, solid pair (a new
    /// project has one) beats tag defaults.
    /// </summary>
    /// <param name="tagA">First tag, for the Effective result. Optional.</param>
    /// <param name="tagB">Second tag, for the Effective result. Optional.</param>
    [McpTool.ReadOnly( "project_get_collision" )]
    public static object GetCollision( string tagA = "", string tagB = "" )
    {
        var rules = ProjectSettings.Collision;

        var defaults = rules.Defaults.OrderBy( x => x.Key, StringComparer.OrdinalIgnoreCase )
            .Select( x => new { Tag = x.Key, Result = x.Value.ToString() } ).ToList();
        var pairs = rules.Pairs.Where( x => x.Value != CollisionRules.Result.Unset )
            .OrderBy( x => x.Key.Left, StringComparer.OrdinalIgnoreCase ).ThenBy( x => x.Key.Right, StringComparer.OrdinalIgnoreCase )
            .Select( x => new { A = x.Key.Left, B = x.Key.Right, Result = x.Value.ToString() } ).ToList();
        var tags = rules.Tags.OrderBy( x => x, StringComparer.OrdinalIgnoreCase ).ToList();

        if ( string.IsNullOrWhiteSpace( tagA ) || string.IsNullOrWhiteSpace( tagB ) )
            return new { Defaults = defaults, Pairs = pairs, Tags = tags };

        var effective = Rule( rules, Tag( tagA ), Tag( tagB ) ).ToString();
        return new { Defaults = defaults, Pairs = pairs, Tags = tags, Effective = effective, Bodies = BodyRule( rules, Tag( tagA ), Tag( tagB ) ).ToString() };
    }

    static CollisionRules.Result Rule( CollisionRules rules, string tagA, string tagB ) =>
        rules.GetCollisionRule( StoredDefault( rules, tagA ), StoredDefault( rules, tagB ) );

    // Physics reads the defaults without regard to case, the last of two spellings winning; the dictionary compares
    // as written, so a hand-edited 'Player' needs its own spelling. Pairs compare without case already
    static string StoredDefault( CollisionRules rules, string tag ) =>
        rules.Defaults.Keys.LastOrDefault( k => string.Equals( k, tag, StringComparison.OrdinalIgnoreCase ) ) ?? tag;

    // As the engine's CollisionRules.GetCollisionRule between two tag sets, which is internal: the native filter adds
    // 'solid' to every body's tags. Result is ordered least to most ignored, so Max is the least colliding.
    static CollisionRules.Result BodyRule( CollisionRules rules, string tagA, string tagB )
    {
        string[] a = [tagA, "solid"], b = [tagB, "solid"];
        var rule = a.SelectMany( x => b, ( x, y ) => rules.Pairs.GetValueOrDefault( (x, y) ) ).Max();

        if ( rule == CollisionRules.Result.Unset )
            rule = a.Concat( b ).Select( x => rules.Defaults.GetValueOrDefault( StoredDefault( rules, x ) ) ).Max();

        return rule == CollisionRules.Result.Unset ? CollisionRules.Result.Collide : rule;
    }

    /// <summary>
    /// Set a collision rule and save it to ProjectSettings/Collision.config immediately. With tagB, sets the
    /// rule for that pair of tags (order doesn't matter); without it, sets tagA's default. Colliders also carry a
    /// hidden 'solid' tag, so while a solid, solid pair exists (a new project has one) a default doesn't change what
    /// bodies do - set a pair. Unset removes the entry. Tags are lowercased and trimmed. The user cannot undo this - to undo it, set the returned
    /// Before value back.
    /// </summary>
    /// <param name="tagA">A tag, e.g. 'player'.</param>
    /// <param name="result">Collide, Trigger (no collision, but touch callbacks), Ignore, or Unset to remove the entry.</param>
    /// <param name="tagB">Second tag for a pair rule. Empty sets tagA's default.</param>
    [McpTool( "project_set_collision_rule" )]
    public static object SetCollisionRule( string tagA, CollisionRules.Result result, string tagB = "" )
    {
        var rules = ProjectSettings.Collision;
        var a = Tag( tagA );
        var isPair = !string.IsNullOrWhiteSpace( tagB );
        var b = isPair ? Tag( tagB ) : null;

        CollisionRules.Result before;

        if ( isPair )
        {
            CollisionRules.Pair key = (a, b);
            before = rules.Pairs.GetValueOrDefault( key );

            if ( result == CollisionRules.Result.Unset ) rules.Pairs.Remove( key );
            else rules.Pairs[key] = result;
        }
        else
        {
            // Defaults is case-sensitive: fold any differently-cased entry into the lowercase one. The last is the one physics uses
            var existing = rules.Defaults.Keys.Where( k => string.Equals( k, a, StringComparison.OrdinalIgnoreCase ) ).ToList();
            before = existing.Count > 0 ? rules.Defaults[existing[^1]] : CollisionRules.Result.Unset;

            foreach ( var k in existing ) rules.Defaults.Remove( k );
            if ( result != CollisionRules.Result.Unset ) rules.Defaults[a] = result;
        }

        EditorUtility.SaveProjectSettings( rules, "Collision.config" );

        if ( !isPair )
            return new { Key = a, Before = before.ToString(), After = result.ToString() };

        return new { Key = $"{a}, {b}", Before = before.ToString(), After = result.ToString(), Effective = Rule( rules, a, b ).ToString() };
    }

    /// <summary>
    /// Add and remove a game object's own tags. Tags are what collision rules (project_set_collision_rule)
    /// and trace filters (withAnyTags, withoutTags) act on, and an object also carries every tag of its
    /// parents. Tags are lowercased and trimmed; a tag is 1 to 32 letters, digits, '.', '_' or '-'. Adding a
    /// tag a parent already carries does nothing, and an inherited tag can only be removed from the parent
    /// that has it. On a prefab instance the change is an override, which prefab_apply writes to the prefab.
    /// The user can undo this; a call that changes nothing records no undo step. Returns the object's own tags Before and After, and the Inherited ones.
    /// </summary>
    /// <param name="id">Game object id, from scene_tree or find_game_objects.</param>
    /// <param name="add">Tags to add, e.g. ['player'].</param>
    /// <param name="remove">Tags to remove from the object's own tags.</param>
    [McpTool( "project_set_tags" )]
    public static object SetTags( string id, string[] add = null, string[] remove = null )
    {
        var go = McpHelpers.FindByGuid( id );
        var toAdd = (add ?? []).Select( GameObjectTag ).ToList();
        var toRemove = (remove ?? []).Select( GameObjectTag ).ToList();

        if ( toAdd.Count + toRemove.Count == 0 )
            throw new Exception( "Give tags to add or remove" );
        if ( toAdd.Intersect( toRemove ).FirstOrDefault() is { } both )
            throw new Exception( $"'{both}' is in both add and remove - give it in one" );

        var before = OwnTags( go );

        // An undo scope records a step and marks the scene unsaved even when nothing in it changes
        if ( toRemove.Any( t => go.Tags.Has( t, false ) ) || toAdd.Any( t => !go.Tags.Has( t ) ) )
        {
            var session = McpHelpers.SessionOf( go );

            using var sceneScope = session.Scene.Push();
            // The scope's end refreshes the instance's prefab patch, which diffs the serialized Tags into an override
            using ( session.UndoScope( "Set Tags" ).WithGameObjectChanges( go, GameObjectUndoFlags.Properties ).Push() )
            {
                foreach ( var t in toRemove ) go.Tags.Remove( t );
                go.Tags.Add( toAdd.ToArray() );
            }
        }

        // A root's parent is the scene, whose tags objects don't inherit
        var inherited = go.Parent is null or Scene ? [] : go.Parent.Tags.TryGetAll().Order().ToList();
        return new { Id = go.Id, Before = before, After = OwnTags( go ), Inherited = inherited };
    }

    static List<string> OwnTags( GameObject go ) => go.Tags.TryGetAll( false ).Order().ToList();

    // The engine drops an invalid tag with only a console warning, so refuse it here
    internal static string GameObjectTag( string tag )
    {
        var t = Tag( tag );

        if ( !t.IsValidTag() )
            throw new Exception( $"'{tag}' isn't a valid tag - use 1 to 32 letters, digits, '.', '_' or '-'" );

        return t;
    }

    // Tags are lowercase in the engine, but the rule dictionaries compare as given
    static string Tag( string tag )
    {
        var t = (tag ?? "").Trim().ToLowerInvariant();

        if ( t.Length == 0 )
            throw new Exception( "Give a tag, e.g. 'player'" );
        if ( t.Any( char.IsWhiteSpace ) )
            throw new Exception( $"'{tag}' has whitespace inside it - a tag is one word, e.g. 'player_clip'" );

        return t;
    }
}
