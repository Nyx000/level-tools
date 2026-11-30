using System;
using System.Linq;
using Editor;
using Sandbox;
using static LevelTools.McpHelpers;

namespace LevelTools;

/// <summary>
/// The texels a brush covers: a circle, or a stroke from Centre to End. Region is the clamped bounding rectangle, the unit of undo.
/// From and To are how far along the stroke as given Centre and End lie, 0 and 1 unless an end was trimmed off the terrain.
/// </summary>
internal readonly record struct TerrainBrush( Vector2Int Centre, Vector2Int End, int Radius, RectInt Region, int Resolution, float From = 0f, float To = 1f )
{
    /// <summary>Visit each texel within the radius of the stroke with its index, offset from the centre and distance (0 on the stroke, 1 rim).</summary>
    public void ForEach( Action<int, int, int, float> visit )
    {
        for ( var y = Region.Top; y < Region.Top + Region.Height; y++ )
        {
            for ( var x = Region.Left; x < Region.Left + Region.Width; x++ )
            {
                int dx = x - Centre.x, dy = y - Centre.y;
                var distance = Distance( dx, dy );
                if ( distance > Radius ) continue;

                visit( y * Resolution + x, dx, dy, distance / Radius );
            }
        }
    }

    /// <summary>Whether any texel of Region is under the brush: a stroke's bounding rectangle can overlap the terrain while the stroke misses it.</summary>
    public bool Any()
    {
        for ( var y = Region.Top; y < Region.Top + Region.Height; y++ )
            for ( var x = Region.Left; x < Region.Left + Region.Width; x++ )
                if ( Distance( x - Centre.x, y - Centre.y ) <= Radius ) return true;

        return false;
    }

    /// <summary>How far along the stroke as given the nearest point to a texel lies, trimmed ends included.</summary>
    public float Share( int dx, int dy ) => From + (To - From) * Along( dx, dy );

    // 0 at Centre to 1 at End; 0 for a circle
    float Along( int dx, int dy )
    {
        float sx = End.x - Centre.x, sy = End.y - Centre.y;
        var length2 = sx * sx + sy * sy;
        return length2 > 0 ? Math.Clamp( (dx * sx + dy * sy) / length2, 0f, 1f ) : 0f;
    }

    // Distance to the nearest point of the segment, so a stroke is one capsule with no gaps or overlaps at any radius;
    // a circle keeps the integer form, so existing brushes cover exactly the texels they did
    float Distance( int dx, int dy )
    {
        var along = Along( dx, dy );
        if ( along == 0 ) return MathF.Sqrt( dx * dx + dy * dy );

        float ox = dx - along * (End.x - Centre.x), oy = dy - along * (End.y - Centre.y);
        return MathF.Sqrt( ox * ox + oy * oy );
    }
}

internal static class TerrainEdit
{
    internal static RectInt Whole( Terrain terrain ) => new( 0, 0, terrain.Storage.Resolution, terrain.Storage.Resolution );

    internal static Terrain ForRead( string id ) => Find( id, ReadScene() );

    internal static (Terrain Terrain, SceneEditorSession Session) ForEdit( string id )
    {
        var terrain = Find( id, ActiveSession().Scene );

        // A disabled terrain has no GPU textures, so its edits could not be shown or collided with
        if ( !terrain.Active )
            throw new Exception( $"'{terrain.GameObject.Name}' is disabled - enable it with set_game_object before editing it" );

        return (terrain, SessionOf( terrain.GameObject ));
    }

    // An empty id means the scene's only terrain, the usual case
    static Terrain Find( string id, Scene scene )
    {
        Terrain terrain;

        if ( !string.IsNullOrWhiteSpace( id ) )
        {
            var go = FindByGuid( id );
            terrain = go.Components.Get<Terrain>( FindMode.EverythingInSelf )
                ?? throw new Exception( $"'{go.Name}' has no Terrain component - call terrain_get_info without an id to find the scene's terrain" );
        }
        else
        {
            // GetAllComponents skips disabled terrains, which would send the caller off to create a duplicate
            var all = scene.Components.GetAll<Terrain>( FindMode.EverythingInDescendants ).ToArray();
            terrain = all.Length switch
            {
                0 => throw new Exception( "The scene has no terrain - make one with terrain_create" ),
                1 => all[0],
                _ => throw new Exception( $"The scene has {all.Length} terrains - pass the id of one: {string.Join( ", ", all.Select( x => $"'{x.GameObject.Name}' {x.GameObject.Id}{(x.Active ? "" : " (disabled)")}" ) )}" )
            };
        }

        if ( terrain.Storage is null )
            throw new Exception( $"'{terrain.GameObject.Name}' has no terrain data - select it in the editor to give it some, or use terrain_create" );

        return terrain;
    }

    internal static float HeightOf( Terrain terrain, ushort raw ) => raw / (float)ushort.MaxValue * terrain.Storage.TerrainHeight;

    // Rounded, not truncated: float error puts some HeightOf round trips just under the raw value, and truncation would lower them a step
    internal static ushort RawOf( Terrain terrain, float height ) => (ushort)MathF.Round( Math.Clamp( height / terrain.Storage.TerrainHeight, 0f, 1f ) * ushort.MaxValue );

    /// <summary>The texel under a world position, through the terrain's transform. Null when it is off the terrain.</summary>
    internal static Vector2Int? TexelAt( Terrain terrain, Vector3 world )
    {
        var texel = UnclampedTexel( terrain, world );
        var res = terrain.Storage.Resolution;
        return texel.x < 0 || texel.y < 0 || texel.x >= res || texel.y >= res ? null : texel;
    }

    /// <summary>
    /// TexelAt with both edges included, for sampling edge to edge: a point on the far edge, or within 0.01 texel outside any
    /// edge by float error, reads the border texel.
    /// </summary>
    internal static Vector2Int? TexelAtOrEdge( Terrain terrain, Vector3 world )
    {
        const double slack = 0.01;
        var (x, y) = TexelPoint( terrain, world );
        var last = terrain.Storage.Resolution - 1;
        if ( Math.Min( x, y ) < -slack || Math.Max( x, y ) > last + 1 + slack ) return null;

        var texel = Floor( (x, y) );
        return new( Math.Clamp( texel.x, 0, last ), Math.Clamp( texel.y, 0, last ) );
    }

    internal static Vector2Int RequireTexel( Terrain terrain, Vector3 world )
    {
        return TexelAt( terrain, world )
            ?? throw new Exception( $"{world} is off the terrain '{terrain.GameObject.Name}' - terrain_get_info shows its position and size" );
    }

    /// <summary>A circle at world, or with to a stroke from world to to. Off-terrain parts are clipped; refused only when none of it is on the terrain.</summary>
    internal static TerrainBrush BrushAt( Terrain terrain, Vector3 world, float radius, Vector3? to = null, string what = "brush" )
    {
        var end = to ?? world;
        RequireFinite( to is null ? "position and radius" : "position, to and radius", world.x, world.y, world.z, end.x, end.y, end.z, radius );
        if ( radius <= 0 )
            throw new Exception( $"Radius must be above zero, got {radius}" );

        var storage = terrain.Storage;
        var res = storage.Resolution;
        var texels = Math.Max( 1, (int)(radius / terrain.WorldScale.x / storage.TerrainSize * res) );
        Exception Missed() => new( to is null
            ? $"A radius {radius} {what} at {world} doesn't reach the terrain '{terrain.GameObject.Name}' - terrain_get_info shows its position and size"
            : $"A radius {radius} stroke from {world} to {end} doesn't reach the terrain '{terrain.GameObject.Name}' - terrain_get_info shows its position and size" );

        // Trimmed to the texels the brush could reach, so a far end can't overflow the integer texel maths
        var (a, b) = (TexelPoint( terrain, world ), TexelPoint( terrain, end ));
        if ( !Clip( ref a, ref b, -texels - 1, res + texels + 1, out var from, out var until ) )
            throw Missed();

        Vector2Int centre = Floor( a ), last = Floor( b );

        int left = Math.Max( 0, Math.Min( centre.x, last.x ) - texels ), top = Math.Max( 0, Math.Min( centre.y, last.y ) - texels );
        int right = Math.Min( res, Math.Max( centre.x, last.x ) + texels + 1 ), bottom = Math.Min( res, Math.Max( centre.y, last.y ) + texels + 1 );

        if ( right <= left || bottom <= top )
            throw Missed();

        var brush = new TerrainBrush( centre, last, texels, new RectInt( left, top, right - left, bottom - top ), res, from, until );
        return brush.Any() ? brush : throw Missed();
    }

    /// <summary>A stroke end given as text: blank means none, so the brush is one circle.</summary>
    internal static Vector3? StrokeEnd( string to ) => OptionalPoint( "to", to, "one circle" );

    /// <summary>A stroke's length across the terrain's plane, any part off the terrain included; 0 for a circle.</summary>
    internal static float StrokeLength( Vector3 from, Vector3? to ) => to is { } end ? MathF.Round( new Vector2( end.x - from.x, end.y - from.y ).Length, 2 ) : 0f;

    /// <summary>The circle a whole-heightmap tool is limited to, or null for the whole heightmap when there is no position.</summary>
    internal static TerrainBrush? RegionAt( Terrain terrain, Vector3? position, float? radius )
    {
        // A radius alone would quietly run over the whole terrain, the very thing a region is for avoiding
        if ( position is not { } at )
            return radius is null ? null
                : throw new Exception( "radius only applies with a position - give position as 'x,y,z', or leave radius out for the whole terrain" );

        return BrushAt( terrain, at, radius
            ?? throw new Exception( $"A region at {at} needs a radius - give radius in units, or leave position empty for the whole terrain" ), what: "region" );
    }

    /// <summary>
    /// Move each texel of a brush from its height toward processed( index, height ) by falloff: full weight takes the
    /// processed height outright, the rim keeps the old one, and nothing outside the brush is written. Returns how many texels changed.
    /// </summary>
    internal static int BlendHeights( Terrain terrain, TerrainBrush brush, TerrainTools.Falloff falloff, Func<int, float, float> processed )
    {
        var map = terrain.Storage.HeightMap;
        var changed = 0;

        brush.ForEach( ( i, _, _, t ) =>
        {
            var weight = FalloffWeight( falloff, t );
            if ( weight <= 0f ) return;

            // Clamped first: a lerp toward a height past the terrain's range would clip near the centre into a plateau with a hard rim
            var current = HeightOf( terrain, map[i] );
            var full = Math.Clamp( processed( i, current ), 0f, terrain.Storage.TerrainHeight );
            var raw = RawOf( terrain, weight >= 1f ? full : current + (full - current) * weight );
            if ( raw == map[i] ) return;

            map[i] = raw;
            changed++;
        } );

        return changed;
    }

    // Liang-Barsky: trims segment a-b to the square lo..hi, in doubles so a far end keeps the line's direction; false when it
    // misses. from and to are how far along the untrimmed segment the new ends lie.
    static bool Clip( ref (double X, double Y) a, ref (double X, double Y) b, double lo, double hi, out float from, out float to )
    {
        (from, to) = (0f, 1f);
        double ax = a.X, ay = a.Y, dx = b.X - ax, dy = b.Y - ay, t0 = 0, t1 = 1;
        foreach ( var (p, q) in new[] { (-dx, ax - lo), (dx, hi - ax), (-dy, ay - lo), (dy, hi - ay) } )
        {
            if ( p == 0 )
            {
                if ( q < 0 ) return false;
                continue;
            }

            var r = q / p;
            if ( p < 0 ) t0 = Math.Max( t0, r );
            else t1 = Math.Min( t1, r );
            if ( t0 > t1 ) return false;
        }

        a = (ax + dx * t0, ay + dy * t0);
        b = (ax + dx * t1, ay + dy * t1);
        (from, to) = ((float)t0, (float)t1);
        return true;
    }

    /// <summary>How much of a brush's effect a texel gets at distance t, 0 on the stroke to 1 at the rim.</summary>
    internal static float FalloffWeight( TerrainTools.Falloff falloff, float t ) => falloff switch
    {
        TerrainTools.Falloff.Smooth => 1f - t * t * (3f - 2f * t),
        TerrainTools.Falloff.None => 1f,
        _ => 1f - t
    };

    static Vector2Int UnclampedTexel( Terrain terrain, Vector3 world ) => Floor( TexelPoint( terrain, world ) );

    // Multiplied in float as before, so a texel boundary falls where it always has; doubles carry it on from there
    static (double X, double Y) TexelPoint( Terrain terrain, Vector3 world )
    {
        var local = terrain.WorldTransform.PointToLocal( world );
        var scale = terrain.Storage.Resolution / terrain.Storage.TerrainSize;
        return (local.x * scale, local.y * scale);
    }

    static Vector2Int Floor( (double X, double Y) p ) => new( (int)Math.Floor( p.X ), (int)Math.Floor( p.Y ) );

    /// <summary>
    /// Run an edit of one map and push it to rendering and collision, with undo. Mirrors the engine's
    /// own brush tools: the region is copied before and after, and undo or redo copies it back.
    /// </summary>
    internal static void Commit<T>( SceneEditorSession session, Terrain terrain, string undoName, Func<TerrainStorage, T[]> mapOf,
        Terrain.SyncFlags flags, RectInt region, Action edit ) where T : unmanaged
    {
        var before = Copy( mapOf( terrain.Storage ), terrain.Storage.Resolution, region );
        edit();
        var after = Copy( mapOf( terrain.Storage ), terrain.Storage.Resolution, region );

        terrain.ApplyStorageChanges( flags, region );

        // Resolved by id at undo time: undoing and redoing the terrain's creation replaces the component instance
        var scene = session.Scene;
        var componentId = terrain.Id;

        Action Restore( T[] data ) => () =>
        {
            if ( scene.Directory.FindComponentByGuid( componentId ) is not Terrain target || target.Storage is null )
                return;

            var map = mapOf( target.Storage );
            for ( var y = 0; y < region.Height; y++ )
                Array.Copy( data, y * region.Width, map, (region.Top + y) * target.Storage.Resolution + region.Left, region.Width );

            target.ApplyStorageChanges( flags, region );
        };

        session.AddUndo( undoName, Restore( before ), Restore( after ) );
        session.HasUnsavedChanges = true;
    }

    internal static void CommitHeights( SceneEditorSession session, Terrain terrain, string undoName, RectInt region, Action edit )
        => Commit( session, terrain, undoName, s => s.HeightMap, Terrain.SyncFlags.Height, region, edit );

    internal static void CommitControl( SceneEditorSession session, Terrain terrain, string undoName, RectInt region, Action edit )
        => Commit( session, terrain, undoName, s => s.ControlMap, Terrain.SyncFlags.Control, region, edit );

    static T[] Copy<T>( T[] map, int resolution, RectInt region ) where T : unmanaged
    {
        var copy = new T[region.Width * region.Height];
        for ( var y = 0; y < region.Height; y++ )
            Array.Copy( map, (region.Top + y) * resolution + region.Left, copy, y * region.Width, region.Width );
        return copy;
    }
}
