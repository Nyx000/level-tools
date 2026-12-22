using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Editor.Mcp;
using Sandbox;
using static LevelTools.McpHelpers;

namespace LevelTools;

/// <summary>Whether a trace hits trigger colliders.</summary>
public enum TriggerMode
{
    /// <summary>Pass through triggers - the default.</summary>
    Ignore,
    /// <summary>Hit triggers as well as solids.</summary>
    Include,
    /// <summary>Hit triggers and nothing else.</summary>
    Only,
}

/// <summary>One ray for trace_multi_ray.</summary>
public class RaySpec
{
    /// <summary>Ray start as 'x,y,z'.</summary>
    [JsonConverter( typeof( AnyAsText ) )]
    public string From { get; set; }

    /// <summary>Ray end as 'x,y,z'.</summary>
    [JsonConverter( typeof( AnyAsText ) )]
    public string To { get; set; }

    // As the binder gives a text argument: a string as it is, anything else as its JSON
    class AnyAsText : JsonConverter<string>
    {
        public override string Read( ref Utf8JsonReader reader, Type type, JsonSerializerOptions options )
        {
            if ( reader.TokenType == JsonTokenType.String ) return reader.GetString();
            using var json = JsonDocument.ParseValue( ref reader );
            return json.RootElement.GetRawText();
        }

        public override void Write( Utf8JsonWriter writer, string value, JsonSerializerOptions options ) => writer.WriteStringValue( value );
    }
}

[McpToolset( "trace", "Physics traces with filters - rays, sphere and box casts, ray batches and height grids for placement" )]
public static class TraceTools
{
    const int MaxRays = 256;
    const float BoxSkin = 0.05f;

    /// <summary>
    /// Trace a ray through the open scene's physics and report the first thing it hits, with tag,
    /// object and trigger filters. Works in the editor without play mode. On a miss only Hit and
    /// Position (the ray's end) are returned. Traces see colliders only, as every trace tool here: a model with no
    /// collision is passed through (run_csharp Model.Trace reaches its triangles).
    /// </summary>
    /// <param name="from">Ray start as 'x,y,z'.</param>
    /// <param name="to">Ray end as 'x,y,z'.</param>
    /// <param name="withAnyTags">Only hit objects carrying at least one of these tags.</param>
    /// <param name="withoutTags">Never hit objects carrying any of these tags.</param>
    /// <param name="ignoreId">Game object id whose whole hierarchy the trace passes through, e.g. the object being placed.</param>
    /// <param name="triggers">Ignore (default), Include or Only trigger colliders.</param>
    [McpTool.ReadOnly( "trace_ray" )]
    public static object Ray( string from, string to, string[] withAnyTags = null, string[] withoutTags = null,
        string ignoreId = "", TriggerMode triggers = TriggerMode.Ignore )
    {
        var (a, b) = (RequireVector( "from", from ), RequireVector( "to", to ));
        var scene = ReadScene();

        var t = Filtered( scene.Trace.Ray( a, b ), withAnyTags, withoutTags, Ignored( scene, ignoreId ), triggers );
        return Result( t.Run(), a );
    }

    /// <summary>
    /// Sweep a sphere from one point to another and report the first thing it touches - checks whether
    /// something of that size fits along a path. Position is the sphere's centre where it stopped and Contact
    /// the point it touched, left out when it StartedSolid. Filters as trace_ray.
    /// </summary>
    /// <param name="from">Sweep start (sphere centre) as 'x,y,z'.</param>
    /// <param name="to">Sweep end as 'x,y,z'.</param>
    /// <param name="radius">Sphere radius in units, above 0.</param>
    /// <param name="withAnyTags">Only hit objects carrying at least one of these tags.</param>
    /// <param name="withoutTags">Never hit objects carrying any of these tags.</param>
    /// <param name="ignoreId">Game object id whose whole hierarchy the trace passes through.</param>
    /// <param name="triggers">Ignore (default), Include or Only trigger colliders.</param>
    [McpTool.ReadOnly( "trace_sphere_cast" )]
    public static object SphereCast( string from, string to, float radius, string[] withAnyTags = null, string[] withoutTags = null,
        string ignoreId = "", TriggerMode triggers = TriggerMode.Ignore )
    {
        var (a, b) = (RequireVector( "from", from ), RequireVector( "to", to ));
        RequireFinite( "radius", radius );
        if ( radius <= 0 ) throw new Exception( "radius must be above 0 - use trace_ray for a zero-width trace" );
        var scene = ReadScene();

        var t = Filtered( scene.Trace.Sphere( radius, a, b ), withAnyTags, withoutTags, Ignored( scene, ignoreId ), triggers );
        return Result( t.UseHitPosition().Run(), a, true );
    }

    /// <summary>
    /// Sweep a box from one point to another and report the first thing it touches - checks whether a
    /// footprint fits before placing something. Position is the box's centre where it stopped and Contact a
    /// point it touched (any one of them where faces or edges meet flat), left out when it
    /// StartedSolid. The box is drawn in by 0.05 a side, so one resting on a floor or against a wall starts clear.
    /// Filters as trace_ray.
    /// </summary>
    /// <param name="from">Sweep start (box centre) as 'x,y,z'.</param>
    /// <param name="to">Sweep end as 'x,y,z'.</param>
    /// <param name="size">Full box size, corner to corner, as 'x,y,z'; each above 0.</param>
    /// <param name="rotation">Box rotation as 'pitch,yaw,roll'. Default axis-aligned.</param>
    /// <param name="withAnyTags">Only hit objects carrying at least one of these tags.</param>
    /// <param name="withoutTags">Never hit objects carrying any of these tags.</param>
    /// <param name="ignoreId">Game object id whose whole hierarchy the trace passes through.</param>
    /// <param name="triggers">Ignore (default), Include or Only trigger colliders.</param>
    [McpTool.ReadOnly( "trace_box_cast" )]
    public static object BoxCast( string from, string to, string size, string rotation = "", string[] withAnyTags = null,
        string[] withoutTags = null, string ignoreId = "", TriggerMode triggers = TriggerMode.Ignore )
    {
        var (a, b) = (RequireVector( "from", from ), RequireVector( "to", to ));
        var box = Point( "size", size );
        RequirePositive( "size", box );
        var angles = OptionalVector<Angles>( "rotation", rotation, "an axis-aligned box" );

        var scene = ReadScene();
        // As PlayerController's move tests. It also keeps a box at a tidy position off a terrain's triangle edges, where
        // the engine misreports StartedSolid from any height
        var t = scene.Trace.Ray( a, b ).Size( box - Vector3.Min( box / 2, 2 * BoxSkin ) );
        if ( angles is { } r )
        {
            RequireFinite( "rotation", r.pitch, r.yaw, r.roll );
            t = t.Rotated( r.ToRotation() );
        }

        return Result( Filtered( t, withAnyTags, withoutTags, Ignored( scene, ignoreId ), triggers ).UseHitPosition().Run(), a, true );
    }

    /// <summary>
    /// Trace up to 256 rays with the same filters in one call; Results keep the input order. Each result
    /// is shaped as trace_ray's.
    /// </summary>
    /// <param name="rays">The rays, each an object with From and To as 'x,y,z'.</param>
    /// <param name="withAnyTags">Only hit objects carrying at least one of these tags.</param>
    /// <param name="withoutTags">Never hit objects carrying any of these tags.</param>
    /// <param name="ignoreId">Game object id whose whole hierarchy every ray passes through.</param>
    /// <param name="triggers">Ignore (default), Include or Only trigger colliders.</param>
    [McpTool.ReadOnly( "trace_multi_ray" )]
    public static object MultiRay( RaySpec[] rays, string[] withAnyTags = null, string[] withoutTags = null,
        string ignoreId = "", TriggerMode triggers = TriggerMode.Ignore )
    {
        if ( rays is null || rays.Length == 0 || rays.Length > MaxRays )
            throw new Exception( $"Give between 1 and {MaxRays} rays - split a larger batch into several calls" );

        var scene = ReadScene();
        var ignored = Ignored( scene, ignoreId );
        var results = new List<object>( rays.Length );

        for ( var i = 0; i < rays.Length; i++ )
        {
            if ( rays[i] is null ) throw new Exception( $"Ray {i} is empty - each ray needs From and To" );
            var a = RequireVector( $"rays[{i}].From", rays[i].From );
            var b = RequireVector( $"rays[{i}].To", rays[i].To );

            var t = Filtered( scene.Trace.Ray( a, b ), withAnyTags, withoutTags, ignored, triggers );
            results.Add( Result( t.Run(), a ) );
        }

        return new { Count = results.Count, Results = results };
    }

    /// <summary>
    /// Sample ground height on an evenly spaced grid by tracing straight down - for finding flat spots
    /// to place things or reading the shape of the ground. Grid points run edge to edge across size.
    /// Heights and Slopes are row-major (rows along y, columns along x); null marks a miss. Slope is the
    /// angle in degrees between the surface normal and straight up. With ids, Ids gives the game object hit at each
    /// point: where one object meets another, or a gap. It is null on a miss, and also on a hit with no game object,
    /// which Heights tells apart. Filters as trace_ray.
    /// </summary>
    /// <param name="center">Grid centre as 'x,y,z'; rays run from z + height down to z - height.</param>
    /// <param name="size">Grid extent as 'x,y' in units; each above 0.</param>
    /// <param name="columns">Points along x, 2 to 64.</param>
    /// <param name="rows">Points along y, 2 to 64. columns times rows is at most 1024.</param>
    /// <param name="height">How far above and below center.z each ray reaches, above 0.</param>
    /// <param name="withAnyTags">Only hit objects carrying at least one of these tags.</param>
    /// <param name="withoutTags">Never hit objects carrying any of these tags.</param>
    /// <param name="ignoreId">Game object id whose whole hierarchy the rays pass through.</param>
    /// <param name="triggers">Ignore (default), Include or Only trigger colliders.</param>
    /// <param name="ids">Also return Ids, the game object hit at each point.</param>
    [McpTool.ReadOnly( "trace_sample_grid" )]
    public static object SampleGrid( string center, string size, int columns = 16, int rows = 16, float height = 10000f,
        string[] withAnyTags = null, string[] withoutTags = null, string ignoreId = "", TriggerMode triggers = TriggerMode.Ignore, bool ids = false )
    {
        var points = GridPoints( Point( "center", center ), Vector<Vector2>( "size", size ), columns, rows, height );

        var scene = ReadScene();
        var ignored = Ignored( scene, ignoreId );
        var heights = new float?[points.Length];
        var slopes = new float?[points.Length];
        var hitIds = new Guid?[points.Length];

        for ( var i = 0; i < points.Length; i++ )
        {
            var r = Filtered( scene.Trace.Ray( points[i] + Vector3.Up * height, points[i] - Vector3.Up * height ), withAnyTags, withoutTags, ignored, triggers ).Run();
            if ( !r.Hit ) continue;

            heights[i] = r.EndPosition.z;
            slopes[i] = Vector3.GetAngle( r.Normal, Vector3.Up );
            hitIds[i] = r.GameObject?.Id;
        }

        var hits = heights.Where( h => h.HasValue ).Select( h => h.Value ).ToList();

        var result = new Dictionary<string, object>
        {
            ["Columns"] = columns,
            ["Rows"] = rows,
            ["Misses"] = heights.Length - hits.Count,
            ["MinZ"] = hits.Count > 0 ? hits.Min() : null,
            ["MaxZ"] = hits.Count > 0 ? hits.Max() : null,
            ["Heights"] = heights,
            ["Slopes"] = slopes,
        };
        if ( ids ) result["Ids"] = hitIds;

        return result;
    }

    // In the traced scene only: an object of another open scene would be accepted and nothing ignored
    static GameObject Ignored( Scene scene, string ignoreId )
    {
        if ( string.IsNullOrWhiteSpace( ignoreId ) ) return null;
        if ( !Guid.TryParse( ignoreId, out var guid ) ) throw new Exception( $"ignoreId '{ignoreId}' isn't a guid - scene_tree and find_game_objects show object ids" );
        return ObjectIn( scene, "ignoreId", guid );
    }

    static SceneTrace Filtered( SceneTrace t, string[] withAnyTags, string[] withoutTags, GameObject ignored, TriggerMode triggers )
    {
        if ( withAnyTags is { Length: > 0 } ) t = t.WithAnyTags( withAnyTags );
        if ( withoutTags is { Length: > 0 } ) t = t.WithoutTags( withoutTags );
        if ( ignored is not null ) t = t.IgnoreGameObjectHierarchy( ignored );

        return triggers switch
        {
            TriggerMode.Include => t.HitTriggers(),
            TriggerMode.Only => t.HitTriggersOnly(),
            _ => t,
        };
    }

    static object Result( SceneTraceResult r, Vector3 from, bool cast = false )
    {
        if ( !r.Hit ) return new { Hit = false, Position = r.EndPosition };

        return new HitResult
        {
            Position = r.EndPosition,
            // Inside something the engine's hit position isn't on a surface
            Contact = cast && !r.StartedSolid ? r.HitPosition : null,
            Normal = r.Normal,
            Distance = from.Distance( r.EndPosition ),
            GameObjectId = r.GameObject?.Id,
            Name = r.GameObject?.Name,
            Tags = r.GameObject?.Tags.TryGetAll( true ).ToArray(),
            Surface = r.Surface?.ResourceName,
            StartedSolid = r.StartedSolid,
        };
    }

    class HitResult
    {
        public bool Hit => true;
        public Vector3 Position { get; init; }

        // A ray's is its Position, so only casts carry it
        [JsonIgnore( Condition = JsonIgnoreCondition.WhenWritingNull )]
        public Vector3? Contact { get; init; }

        public Vector3 Normal { get; init; }
        public float Distance { get; init; }
        public Guid? GameObjectId { get; init; }
        public string Name { get; init; }
        public string[] Tags { get; init; }
        public string Surface { get; init; }
        public bool StartedSolid { get; init; }
    }

    static Vector3 RequireVector( string name, string text )
    {
        var v = Point( name, text );
        RequireFinite( name, v.x, v.y, v.z );
        return v;
    }
}
