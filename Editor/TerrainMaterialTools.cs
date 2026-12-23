using System;
using System.IO;
using System.Linq;
using Editor;
using Editor.Mcp;
using Sandbox;
using static LevelTools.McpHelpers;
using static LevelTools.TerrainEdit;

namespace LevelTools;

[McpToolset( "terrain" )]
public static class TerrainMaterialTools
{
    // The control map packs material indices into 5 bits
    const int MaxMaterials = 32;

    /// <summary>
    /// Add a terrain material (.tmat) to a terrain's material list. Its index is what terrain_paint_material
    /// and terrain_blend_materials paint with; a material already in the list keeps its index. The user
    /// can undo this. Find materials with asset_search with type 'tmat', or cloud ones with find_packages and
    /// type 'tmat', or make one with create_asset and type 'tmat' (AlbedoImage, RoughnessImage, NormalImage, HeightImage,
    /// AOImage, UVScale, HeightBlendStrength, NoTiling, Surface); one without textures is refused. Warning says when it has no height image: its edges then
    /// blend as soft round fades instead of breaking up along the texture. terrain_paint_material can also add
    /// a material itself.
    /// </summary>
    /// <param name="materialPath">Terrain material asset path, e.g. 'materials/sbox/terrain/grass/terrain_grass_a.tmat'.</param>
    /// <param name="id">Terrain game object id. Empty means the scene's only terrain.</param>
    [McpTool( "terrain_add_material" )]
    public static object AddMaterial( string materialPath, string id = "" )
    {
        var (terrain, session) = ForEdit( id );
        var materials = terrain.Storage.Materials;
        var material = Loadable( materialPath );

        var index = materials.IndexOf( material );
        if ( index < 0 )
        {
            RequireRoom( materials.Count );
            materials.Add( material );
            index = materials.Count - 1;
            MaterialsChanged( terrain );
            AddUndo( session, terrain, "Add Terrain Material", t => t.Storage.Materials.Remove( material ), t => t.Storage.Materials.Add( material ) );
        }

        return new { Id = terrain.GameObject.Id, Index = index, Name = material.ResourceName, MaterialCount = materials.Count,
            Warning = material.HasHeightTexture ? null
                : $"'{materialPath}' has no height image, so where it meets another material the edge is a soft round fade - pick one with a height image for edges that break up along the texture" };
    }

    static TerrainMaterial Loadable( string materialPath )
    {
        var material = ResourceLibrary.Get<TerrainMaterial>( materialPath )
            ?? throw new Exception( $"No terrain material at '{materialPath}' - asset_search with type 'tmat' lists them" );

        // Since 26.12.08 a stub's texture is the engine's error texture, not null
        return material.BCRTexture is { IsError: false } ? material
            : throw new Exception( $"'{materialPath}' has no textures (a compiled stub), so it paints as the error checker - pick another with asset_search and type 'tmat', or if it was made just now, call again: its textures load a moment later" );
    }

    static void RequireRoom( int count )
    {
        if ( count >= MaxMaterials )
            throw new Exception( $"The terrain already has {MaxMaterials} materials, the most it can paint with - remove one with terrain_remove_material" );
    }

    /// <summary>
    /// Remove a material from a terrain's list. Later materials move down one index, and texels holding them as base
    /// or overlay are renumbered to match in the same undo step, so they still show the same material, with their
    /// blend and holes kept. TexelsRemapped counts the texels renumbered, those whose overlay is a later material
    /// at blend 0 included. Texels painted with the removed material now show the one that takes its index, or
    /// nothing if it was the last - repaint them with terrain_paint_material first. Traces report the surfaces of
    /// the new list. The user can undo this.
    /// </summary>
    /// <param name="material">The material's index, name or asset path, as terrain_get_info lists them.</param>
    /// <param name="id">Terrain game object id. Empty means the scene's only terrain.</param>
    [McpTool( "terrain_remove_material" )]
    public static object RemoveMaterial( string material, string id = "" )
    {
        var (terrain, session) = ForEdit( id );
        var index = MaterialIndex( terrain, material );
        var removed = terrain.Storage.Materials[index];
        var (control, res) = (terrain.Storage.ControlMap, terrain.Storage.Resolution);

        bool Later( CompactTerrainMaterial m ) => m.BaseTextureId > index || m.OverlayTextureId > index;
        byte Down( byte i ) => i > index ? (byte)(i - 1) : i;

        // Only the rows and columns holding later indices are copied for undo
        int left = res, top = res, right = -1, bottom = -1;
        for ( var i = 0; i < control.Length; i++ )
        {
            if ( !Later( new CompactTerrainMaterial( control[i] ) ) ) continue;
            (left, right, top, bottom) = (Math.Min( left, i % res ), Math.Max( right, i % res ), Math.Min( top, i / res ), Math.Max( bottom, i / res ));
        }

        Action<Terrain> take = t => t.Storage.Materials.RemoveAt( index ), put = t => t.Storage.Materials.Insert( index, removed );
        take( terrain );
        MaterialsChanged( terrain );

        var remapped = 0;
        if ( right < 0 )
            AddUndo( session, terrain, "Remove Terrain Material", put, take );
        else
            CommitControl( session, terrain, "Remove Terrain Material", new RectInt( left, top, right - left + 1, bottom - top + 1 ), () =>
            {
                for ( var y = top; y <= bottom; y++ )
                    for ( var x = left; x <= right; x++ )
                    {
                        var m = new CompactTerrainMaterial( control[y * res + x] );
                        if ( !Later( m ) ) continue;
                        control[y * res + x] = (m with { BaseTextureId = Down( m.BaseTextureId ), OverlayTextureId = Down( m.OverlayTextureId ) }).Packed;
                        remapped++;
                    }
            }, t => { put( t ); MaterialsChanged( t ); }, t => { take( t ); MaterialsChanged( t ); } );

        return new { Id = terrain.GameObject.Id, RemovedIndex = index, RemovedName = removed?.ResourceName, MaterialCount = terrain.Storage.Materials.Count,
            TexelsRemapped = remapped };
    }

    /// <summary>
    /// The materials at a world position: the base and overlay material with their indices, the blend
    /// between them (0 all base, 1 all overlay), which one dominates, and whether the spot is a hole.
    /// </summary>
    /// <param name="position">World position as 'x,y,z'. Only x and y matter.</param>
    /// <param name="id">Terrain game object id. Empty means the scene's only terrain.</param>
    [McpTool.ReadOnly( "terrain_get_material_at" )]
    public static object GetMaterialAt( string position, string id = "" )
    {
        var at = Point( "position", position );
        var terrain = ForRead( id );

        // The engine accepts the far edge itself and reads one texel past the row there, so its bounds are checked here first
        RequireTexel( terrain, at );
        var info = terrain.GetMaterialAtWorldPosition( at )
            ?? throw new Exception( $"{at} is off the terrain '{terrain.GameObject.Name}' - terrain_get_info shows its position and size" );

        return new
        {
            Id = terrain.GameObject.Id,
            BaseIndex = info.BaseTextureId,
            BaseMaterial = info.BaseMaterial?.ResourceName,
            OverlayIndex = info.OverlayTextureId,
            OverlayMaterial = info.OverlayMaterial?.ResourceName,
            Blend = MathF.Round( info.BlendFactor, 3 ),
            Dominant = info.GetDominantMaterial()?.ResourceName,
            info.IsHole
        };
    }

    /// <summary>
    /// Paint one material over a circle, or with to along a stroke from position to to, for paths, roads
    /// and rivers. By default it fades into what was there toward the rim; falloff None replaces whatever base,
    /// overlay and blend were there, solid to the edge. With minSlope or maxSlope only ground that steep takes it, so one big
    /// circle puts rock on every cliff or snow on every ledge. With minHeight or maxHeight only ground that high takes
    /// it, for a snow line or a shore; heights are above the terrain's base, as terrain_get_height_region and
    /// terrain_get_height's Height read them, not world z (a trace's hit, or SurfaceZ). Slope and height limits
    /// together paint only where both allow. Holes are kept. With points the brush runs along a polyline in
    /// place of position and to; where legs meet, each texel takes its nearest leg once. A .tmat path not in the
    /// terrain's list is added first, in the same undo step (Added true). The user can undo this, a stroke in one step.
    /// TexelsChanged counts texels whose material changed; StrokeLength is the distance from position to
    /// to, or along the points, any part off the terrain included. Check with terrain_get_material_at. While the
    /// terrain's height blend is on, the default, a soft-edged patch shows smaller than its brush (terrain_blend_materials
    /// turns it off). To base-coat a
    /// whole terrain, centre position on it, with a radius of at least half its diagonal (terrain_get_info) and
    /// falloff None.
    /// </summary>
    /// <param name="position">Brush centre as 'x,y,z', or where the stroke starts. Leave empty when giving points.</param>
    /// <param name="material">The material's index, name or asset path, as terrain_get_info lists them, or the path of a .tmat to add. Only indices 0 to 31 can be painted.</param>
    /// <param name="radius">Brush radius in units.</param>
    /// <param name="falloff">How the material fades toward the rim. Smooth fades it out with no visible edge; None paints it solid to a stepped edge.</param>
    /// <param name="to">Stroke end as 'x,y,z'. Omit or leave empty to paint one circle. Parts of the stroke off the terrain are skipped.</param>
    /// <param name="points">A polyline as 'x,y,z' points, in place of position and to; one point is one circle. Legs off the terrain are skipped.</param>
    /// <param name="minSlope">Least steep ground it paints, in degrees from level.</param>
    /// <param name="maxSlope">Steepest ground it paints, in degrees from level.</param>
    /// <param name="slopeFade">Degrees over which it fades in past those limits. 0 cuts off sharp at them.</param>
    /// <param name="minHeight">Lowest ground it paints, in units above the terrain's base. Omit for no lower limit.</param>
    /// <param name="maxHeight">Highest ground it paints, in units above the terrain's base. Omit for no upper limit.</param>
    /// <param name="heightFade">Units over which it fades in past those limits. 0 cuts off sharp at them.</param>
    /// <param name="id">Terrain game object id. Empty means the scene's only terrain.</param>
    [McpTool( "terrain_paint_material" )]
    public static object PaintMaterial( string position = "", string material = "", float radius = 50f, TerrainTools.Falloff falloff = TerrainTools.Falloff.Smooth,
        string to = "", [Sandbox.Range( 0, 90 )] float minSlope = 0f, [Sandbox.Range( 0, 90 )] float maxSlope = 90f,
        [Sandbox.Range( 0, 90 )] float slopeFade = 5f, float? minHeight = null, float? maxHeight = null, float heightFade = 0f, string id = "",
        string[] points = null )
    {
        var stroke = StrokePoints( position, to, points );
        RequireFinite( "minSlope, maxSlope and slopeFade", minSlope, maxSlope, slopeFade );
        if ( minSlope > maxSlope ) throw new Exception( $"minSlope {minSlope} is over maxSlope {maxSlope}, so no ground would take it" );
        RequireFinite( "minHeight, maxHeight and heightFade", minHeight ?? 0f, maxHeight ?? 0f, heightFade );
        if ( heightFade < 0f ) throw new Exception( $"heightFade {heightFade} is under 0 - give the units it fades over, or 0 for a sharp cut" );
        if ( minHeight > maxHeight ) throw new Exception( $"minHeight {minHeight} is over maxHeight {maxHeight}, so no ground would take it" );

        var (terrain, session) = ForEdit( id );
        var (index, adding) = PaintTarget( terrain, material );
        var target = new CompactTerrainMaterial( index, index, 0 );
        var (bySlope, byHeight) = (minSlope > 0f || maxSlope < 90f, minHeight is not null || maxHeight is not null);
        var (low, high) = (minHeight ?? float.NegativeInfinity, maxHeight ?? float.PositiveInfinity);

        var changed = EditControl( session, terrain, stroke.Length == 1 ? "Terrain Paint" : "Terrain Paint Stroke", PathAt( terrain, stroke, radius ), falloff,
            ( c, w ) => Mix( c, target, w ),
            bySlope || byHeight ? i => (bySlope ? LimitWeight( SlopeAt( terrain, i ), minSlope, maxSlope, slopeFade ) : 1f)
                * (byHeight ? LimitWeight( HeightOf( terrain, terrain.Storage.HeightMap[i] ), low, high, heightFade ) : 1f) : null,
            adding is null ? null : (t => { t.Storage.Materials.Add( adding ); MaterialsChanged( t ); }, t => { t.Storage.Materials.Remove( adding ); MaterialsChanged( t ); }) );

        return new { Id = terrain.GameObject.Id, Index = index, Name = terrain.Storage.Materials[index]?.ResourceName, Falloff = falloff.ToString(),
            StrokeLength = StrokeLength( stroke ), TexelsChanged = changed, Added = adding is not null };
    }

    /// <summary>
    /// Set a two-material blend over a circle: a base material, an overlay material and how much of the
    /// overlay shows. Holes are kept. With to the brush runs along the line from position to to as one
    /// stroke, with points along a polyline in their place. By default the blend fades into what was there toward the rim (falloff None sets it to
    /// the edge); over a material the blend
    /// doesn't use, it fades through its stronger material, since a texel holds only two. The user can undo
    /// this, a stroke in one step. TexelsChanged and StrokeLength are as for terrain_paint_material. Check
    /// with terrain_get_material_at. heightBlend and blendSharpness set how materials meet all over the terrain; with
    /// no position and no points only they change, and only they are returned.
    /// </summary>
    /// <param name="position">Brush centre as 'x,y,z', or where the stroke starts.</param>
    /// <param name="baseIndex">Index of the base material, from terrain_get_info. Only indices 0 to 31 can be painted.</param>
    /// <param name="overlayIndex">Index of the overlay material.</param>
    /// <param name="blend">0 shows only the base, 1 only the overlay.</param>
    /// <param name="radius">Brush radius in units.</param>
    /// <param name="falloff">How the blend fades toward the rim. Smooth fades it out with no visible edge; None sets it unchanged to a stepped edge.</param>
    /// <param name="to">Stroke end as 'x,y,z'. Omit or leave empty to blend one circle. Parts of the stroke off the terrain are skipped.</param>
    /// <param name="id">Terrain game object id. Empty means the scene's only terrain.</param>
    /// <param name="points">A polyline as 'x,y,z' points, in place of position and to; one point is one circle. Legs off the terrain are skipped.</param>
    /// <param name="heightBlend">Whole terrain: true lets the higher material win where two meet, so gravel sits between stones; false fades evenly across. Omit to leave it.</param>
    /// <param name="blendSharpness">Whole terrain: how hard the edge is with height blend on, 0 (soft) to 1. Omit to leave it.</param>
    [McpTool( "terrain_blend_materials" )]
    public static object BlendMaterials( string position = "", int baseIndex = 0, int overlayIndex = 1, [Sandbox.Range( 0, 1 )] float blend = 0.5f,
        float radius = 50f, TerrainTools.Falloff falloff = TerrainTools.Falloff.Smooth, string to = "", string id = "", string[] points = null,
        bool? heightBlend = null, float? blendSharpness = null )
    {
        if ( blendSharpness is { } given && !(given >= 0f && given <= 1f) )
            throw new Exception( $"blendSharpness {given} must be 0 to 1" );
        var sets = heightBlend is not null || blendSharpness is not null;
        var paints = !sets || points is { Length: > 0 } || !string.IsNullOrWhiteSpace( position ) || !string.IsNullOrWhiteSpace( to );
        var stroke = paints ? StrokePoints( position, to, points ) : null;
        var (terrain, session) = ForEdit( id );

        var settings = terrain.Storage.MaterialSettings;
        var (was, now) = ((settings.HeightBlendEnabled, settings.HeightBlendSharpness),
            (heightBlend ?? settings.HeightBlendEnabled, blendSharpness ?? settings.HeightBlendSharpness));
        // Setting them redraws the terrain
        static Action<Terrain> Settings( (bool, float) to ) => t =>
            (t.Storage.MaterialSettings.HeightBlendEnabled, t.Storage.MaterialSettings.HeightBlendSharpness) = to;

        if ( !paints )
        {
            Settings( now )( terrain );
            AddUndo( session, terrain, "Terrain Height Blend", Settings( was ), Settings( now ) );
            return new { Id = terrain.GameObject.Id, HeightBlend = now.Item1, BlendSharpness = now.Item2 };
        }

        RequireFinite( "blend", blend );
        var b = PaintIndex( terrain, baseIndex.ToString() );
        var o = PaintIndex( terrain, overlayIndex.ToString() );
        var amount = (byte)Math.Clamp( (int)(blend * 255f), 0, 255 );
        var target = new CompactTerrainMaterial( b, o, amount );

        var changed = EditControl( session, terrain, stroke.Length == 1 ? "Terrain Blend" : "Terrain Blend Stroke", PathAt( terrain, stroke, radius ), falloff,
            ( c, w ) => Mix( c, target, w ), also: sets ? (Settings( now ), Settings( was )) : null );

        return new { Id = terrain.GameObject.Id, BaseIndex = b, OverlayIndex = o, Blend = amount / 255f, Falloff = falloff.ToString(),
            StrokeLength = StrokeLength( stroke ), TexelsChanged = changed, HeightBlend = now.Item1, BlendSharpness = now.Item2 };
    }

    /// <summary>
    /// Cut a hole through the terrain over a circle, or fill one back in. Holes don't render and nothing
    /// collides with them - use them for cave mouths and tunnels. Holes are whole texels (TexelSize units), so
    /// the cut is a stepped circle: Centre is the middle of its centre texel, Radius reaches the centres of its
    /// outermost texels, and the stepped edge runs up to half a texel past that - size a lining to Radius plus
    /// TexelSize / 2, or fit it to Rim. Bounds is the box it was cut in. With to it cuts along a stroke. With points it
    /// cuts along a polyline in place of position and to, in one step and one undo; Centre and Radius are then those of
    /// its first leg on the terrain. With rim, Rim is the outline of the whole hole the cut joined, earlier holes
    /// included: world 'x,y,z' points at texel corners with z on the surface, in order counter-clockwise seen from above
    /// the terrain, at most 256 (evenly thinned; RimTotal is the full count); fit a lining, frame or tunnel mouth to it.
    /// The rim is the hole as drawn; the engine's collider cuts it half a texel toward +x and +y, so leave that much
    /// overlap. Where the hole reaches the terrain's edge the loop runs along the edge, and RimOpen lists the indices
    /// whose stretch to the next point is that open edge. A stroke or polyline over two separate holes returns the rim
    /// of the one with a texel nearest its line. Painted materials are kept. The user can undo this. TexelsChanged
    /// counts texels that weren't already as asked. On a 4096 to 8192 terrain each call stages a whole-map upload, so
    /// call terrain writes one at a time, never many in one call_tools batch, which has run the editor out of memory.
    /// </summary>
    /// <param name="position">Brush centre as 'x,y,z', or where the stroke starts. Leave empty when giving points.</param>
    /// <param name="radius">Brush radius in units.</param>
    /// <param name="enabled">True cuts a hole, false fills it.</param>
    /// <param name="id">Terrain game object id. Empty means the scene's only terrain.</param>
    /// <param name="to">Stroke end as 'x,y,z', for a trench-shaped hole. Omit or leave empty for one circle.</param>
    /// <param name="rim">Also return Rim, RimTotal and RimOpen. Empty when no hole is left under the brush.</param>
    /// <param name="points">A polyline as 'x,y,z' points, in place of position and to; one point is one circle. Legs off the terrain are skipped.</param>
    [McpTool( "terrain_set_hole" )]
    public static object SetHole( string position = "", float radius = 10f, bool enabled = true, string id = "", string to = "", bool rim = false,
        string[] points = null )
    {
        var stroke = StrokePoints( position, to, points );
        var (terrain, session) = ForEdit( id );
        var path = PathAt( terrain, stroke, radius );

        var changed = EditControl( session, terrain, enabled ? "Terrain Hole" : "Terrain Fill Hole", path, TerrainTools.Falloff.None,
            ( c, _ ) => c with { IsHole = enabled } );

        var (brush, texel, res) = (path.Legs[0], TexelSize( terrain ), terrain.Storage.Resolution);
        var centre = Corner( terrain, brush.Centre.x + 0.5f, brush.Centre.y + 0.5f,
            Height( terrain, Math.Clamp( brush.Centre.x, 0, res - 1 ), Math.Clamp( brush.Centre.y, 0, res - 1 ) ) );
        var (low, high) = HeightRange( terrain, path.Region );
        var bounds = RegionBounds( terrain, path.Region, low, high );
        var basics = new { Id = terrain.GameObject.Id, Hole = enabled, TexelsChanged = changed, Centre = centre, Radius = brush.Radius * texel,
            TexelSize = texel, Bounds = bounds };
        if ( !rim ) return basics;

        var (outline, total, open) = HoleRim( terrain, path );
        return new { basics.Id, basics.Hole, basics.TexelsChanged, basics.Centre, basics.Radius, basics.TexelSize, basics.Bounds,
            Rim = outline, RimTotal = total, RimOpen = open };
    }

    const int MostRimPoints = 256;

    /// <summary>
    /// The outer outline of the hole holding the hole texel nearest the brush's line: texel corners with the hole on one
    /// side, in order, straight runs merged to their ends, thinned evenly to MostRimPoints keeping both ends of any run along
    /// the terrain's edge. Holes touch only along sides, so two hole texels meeting at a corner alone are separate holes.
    /// </summary>
    static (string[] Rim, int Total, int[] Open) HoleRim( Terrain terrain, TerrainPath path )
    {
        var (res, control) = (terrain.Storage.Resolution, terrain.Storage.ControlMap);
        bool Hole( int i ) => new CompactTerrainMaterial( control[i] ).IsHole;

        var (seed, nearest) = (-1, float.MaxValue);
        path.ForEach( ( i, _, t ) =>
        {
            if ( t < nearest && Hole( i ) ) (seed, nearest) = (i, t);
        } );
        if ( seed < 0 ) return ([], 0, []);

        // The hole's texels, and its first in row order, whose top side is on the outer outline
        var inside = new System.Collections.BitArray( res * res );
        var stack = new System.Collections.Generic.Stack<int>();
        var first = seed;
        inside[seed] = true;
        stack.Push( seed );
        while ( stack.Count > 0 )
        {
            var i = stack.Pop();
            first = Math.Min( first, i );
            var (x, y) = (i % res, i / res);
            foreach ( var (nx, ny) in new[] { (x + 1, y), (x - 1, y), (x, y + 1), (x, y - 1) } )
            {
                if ( nx < 0 || ny < 0 || nx >= res || ny >= res ) continue;
                var n = ny * res + nx;
                if ( inside[n] || !Hole( n ) ) continue;
                inside[n] = true;
                stack.Push( n );
            }
        }

        bool In( int x, int y ) => x >= 0 && y >= 0 && x < res && y < res && inside[y * res + x];
        bool Off( int x, int y ) => x < 0 || y < 0 || x >= res || y >= res;
        int[] dx = [1, 0, -1, 0], dy = [0, 1, 0, -1];

        // The texels either side of the side leaving corner (cx, cy) in direction d, the hole's one turned a quarter toward +y from d
        ((int, int) Hole, (int, int) Other) Sides( int cx, int cy, int d ) => d switch
        {
            0 => ((cx, cy), (cx, cy - 1)),
            1 => ((cx - 1, cy), (cx, cy)),
            2 => ((cx - 1, cy - 1), (cx - 1, cy)),
            _ => ((cx, cy - 1), (cx - 1, cy - 1))
        };
        bool Boundary( int cx, int cy, int d )
        {
            var (h, o) = Sides( cx, cy, d );
            return In( h.Item1, h.Item2 ) && !In( o.Item1, o.Item2 );
        }

        // Walk the outline, turning toward the hole first, so a corner-only touch is not crossed. The start corner
        // has only the first texel round it, so the walk leaves it once, along that texel's top, and ends there.
        var corners = new System.Collections.Generic.List<(int X, int Y, bool Open)>();
        var (sx, sy) = (first % res, first / res);
        var (px, py, pd) = (sx, sy, 0);
        var lastDir = -1;
        do
        {
            var o = Sides( px, py, pd ).Other;
            var open = Off( o.Item1, o.Item2 );
            if ( pd != lastDir || open != corners[^1].Open )
                corners.Add( (px, py, open) );
            lastDir = pd;

            (px, py) = (px + dx[pd], py + dy[pd]);
            pd = new[] { (pd + 1) % 4, pd, (pd + 3) % 4 }.First( d => Boundary( px, py, d ) );
        } while ( px != sx || py != sy || pd != 0 );

        var count = corners.Count;
        var keep = new System.Collections.Generic.SortedSet<int>();
        for ( var k = 0; k < count; k++ )
            if ( count <= MostRimPoints ) keep.Add( k );
            else if ( corners[k].Open ) { keep.Add( k ); keep.Add( (k + 1) % count ); }
        var room = MostRimPoints - keep.Count;
        for ( var j = 0; j < room && count > MostRimPoints; j++ )
            keep.Add( (int)((long)j * count / room) );

        var kept = keep.Take( MostRimPoints ).ToArray();
        var rim = kept.Select( k => Format( Corner( terrain, corners[k].X, corners[k].Y, CornerHeight( terrain, corners[k].X, corners[k].Y ) ) ) ).ToArray();
        var openAt = Enumerable.Range( 0, kept.Length )
            .Where( k => corners[kept[k]].Open && kept[(k + 1) % kept.Length] == (kept[k] + 1) % count ).ToArray();
        return (rim, count, openAt);
    }

    // The surface at a texel corner: the four heights around it, as the surface runs between them
    static float CornerHeight( Terrain terrain, int cx, int cy )
    {
        var last = terrain.Storage.Resolution - 1;
        var (x0, x1, y0, y1) = (Math.Clamp( cx - 1, 0, last ), Math.Clamp( cx, 0, last ), Math.Clamp( cy - 1, 0, last ), Math.Clamp( cy, 0, last ));
        return (Height( terrain, x0, y0 ) + Height( terrain, x1, y0 ) + Height( terrain, x0, y1 ) + Height( terrain, x1, y1 )) / 4f;
    }

    static float Height( Terrain terrain, int x, int y ) => HeightOf( terrain, terrain.Storage.HeightMap[y * terrain.Storage.Resolution + x] );

    // A point in texel units on the terrain's plane, at a height above its base, in world space
    static Vector3 Corner( Terrain terrain, float x, float y, float height )
    {
        var s = terrain.Storage.TerrainSize / terrain.Storage.Resolution;
        return terrain.WorldTransform.PointToWorld( new Vector3( x * s, y * s, height ) );
    }

    static string Format( Vector3 v ) => FormattableString.Invariant( $"{MathF.Round( v.x, 2 )},{MathF.Round( v.y, 2 )},{MathF.Round( v.z, 2 )}" );

    // One region, so a whole stroke is one undo step and one sync; texels the falloff gives no weight are left alone.
    // also is a change made before the paint and taken back on undo, in the same step.
    static int EditControl( SceneEditorSession session, Terrain terrain, string undoName, TerrainPath path,
        TerrainTools.Falloff falloff, Func<CompactTerrainMaterial, float, CompactTerrainMaterial> change, Func<int, float> share = null,
        (Action<Terrain> Do, Action<Terrain> Undo)? also = null )
    {
        var map = terrain.Storage.ControlMap;
        also?.Do( terrain );

        var changed = 0;
        CommitControl( session, terrain, undoName, path.Region, () => path.ForEach( ( i, _, t ) =>
        {
            var weight = FalloffWeight( falloff, t );
            if ( weight > 0f && share is not null ) weight *= share( i );
            if ( weight <= 0f ) return;

            var packed = change( new CompactTerrainMaterial( map[i] ), weight ).Packed;
            if ( packed == map[i] ) return;

            map[i] = packed;
            changed++;
        } ), also?.Undo, also?.Do );

        return changed;
    }

    // Degrees from level across a texel's neighbours, as the terrain lies before any turn of its object
    static float SlopeAt( Terrain terrain, int texel )
    {
        var storage = terrain.Storage;
        var last = storage.Resolution - 1;
        var (x, y) = (texel % storage.Resolution, texel / storage.Resolution);
        var (x0, x1, y0, y1) = (Math.Max( x - 1, 0 ), Math.Min( x + 1, last ), Math.Max( y - 1, 0 ), Math.Min( y + 1, last ));

        float At( int cx, int cy ) => Height( terrain, cx, cy );
        var unit = storage.TerrainSize / storage.Resolution;
        var rise = new Vector2( (At( x1, y ) - At( x0, y )) / ((x1 - x0) * unit), (At( x, y1 ) - At( x, y0 )) / ((y1 - y0) * unit) );
        return MathF.Atan( rise.Length ).RadianToDegree();
    }

    static float LimitWeight( float value, float min, float max, float fade )
    {
        var outside = MathF.Max( min - value, value - max );
        return outside <= 0f ? 1f : fade > 0f ? Math.Max( 0f, 1f - outside / fade ) : 0f;
    }

    /// <summary>
    /// Move a texel toward target by weight. A texel holds two materials whose shares sum to 1: target's
    /// stronger material moves its share toward target's and one other material takes the rest - target's
    /// second material when the texel holds no other, otherwise the texel's strongest other material, which
    /// drops any third as the engine's own paint brush does (cs_terrain_splat.shader). A two-material target
    /// over a material it doesn't use can't show all three at once, so it fades the texel to its stronger
    /// material over the outer half of the weight and from there to its blend over the inner half, with no
    /// step between. Full weight writes target itself, as a brush without falloff always has.
    /// </summary>
    static CompactTerrainMaterial Mix( CompactTerrainMaterial current, CompactTerrainMaterial target, float weight )
    {
        if ( weight >= 1f )
            return target with { IsHole = current.IsHole };

        var main = target.BlendFactor > 127 ? target.OverlayTextureId : target.BaseTextureId;
        var second = main == target.BaseTextureId ? target.OverlayTextureId : target.BaseTextureId;
        var targetShare = Share( target, main );
        var currentShare = Share( current, main );

        var kept = main;
        if ( current.BaseTextureId != main ) kept = current.BaseTextureId;
        if ( current.OverlayTextureId != main && (kept == main || Share( current, current.OverlayTextureId ) > Share( current, kept )) )
            kept = current.OverlayTextureId;
        var keptShare = kept == main ? 0f : Share( current, kept );

        float mainShare;
        byte other;
        if ( targetShare >= 1f )
            (mainShare, other) = (currentShare + (1f - currentShare) * weight, kept);
        else if ( keptShare <= 0f || kept == second )
            (mainShare, other) = (currentShare + (targetShare - currentShare) * weight, second);
        else if ( weight <= 0.5f )
            (mainShare, other) = (currentShare + (1f - currentShare) * weight * 2f, kept);
        else
            (mainShare, other) = (1f + (targetShare - 1f) * (weight * 2f - 1f), second);

        // The stronger material goes in the base slot, as the engine's brush leaves it
        var rest = 1f - mainShare;
        var (baseId, overlayId, overlayShare) = mainShare >= rest ? (main, other, rest) : (other, main, mainShare);
        return new CompactTerrainMaterial( baseId, overlayId, (byte)MathF.Round( overlayShare * 255f ), current.IsHole );
    }

    static float Share( CompactTerrainMaterial m, byte id )
        => (m.BaseTextureId == id ? 1f - m.BlendFactor / 255f : 0f) + (m.OverlayTextureId == id ? m.BlendFactor / 255f : 0f);

    // A list edited in the inspector can hold more materials than the control map can address; removing them stays allowed
    static byte PaintIndex( Terrain terrain, string material )
    {
        var index = MaterialIndex( terrain, material );
        return index < MaxMaterials ? (byte)index
            : throw new Exception( $"Material {index} can't be painted - the control map stores 5-bit indices, so only the first {MaxMaterials} materials (0 to {MaxMaterials - 1}) can be painted; remove materials with terrain_remove_material to move it down" );
    }

    /// <summary>The index to paint with, and a .tmat not yet in the list that the paint adds (refused here, before anything changes, if it can't be).</summary>
    static (byte Index, TerrainMaterial Adding) PaintTarget( Terrain terrain, string material )
    {
        var materials = terrain.Storage.Materials;
        if ( string.IsNullOrWhiteSpace( material ) )
            throw new Exception( "material is required - give its index, name or asset path as terrain_get_info lists them, or a .tmat path to add" );
        if ( !material.EndsWith( ".tmat", StringComparison.OrdinalIgnoreCase ) || FindMaterial( terrain, material ) >= 0 )
            return (PaintIndex( terrain, material ), null);

        var loaded = Loadable( material );
        var index = materials.IndexOf( loaded );
        if ( index >= 0 ) return (PaintIndex( terrain, index.ToString() ), null);

        RequireRoom( materials.Count );
        return ((byte)materials.Count, loaded);
    }

    static int FindMaterial( Terrain terrain, string material )
    {
        bool Matches( string value ) => string.Equals( value, material, StringComparison.OrdinalIgnoreCase );
        return terrain.Storage.Materials.FindIndex( m => m is not null
            && (Matches( m.ResourceName ) || Matches( m.ResourcePath ) || Matches( Path.GetFileNameWithoutExtension( m.ResourcePath ) )) );
    }

    static int MaterialIndex( Terrain terrain, string material )
    {
        var materials = terrain.Storage.Materials;

        if ( materials.Count == 0 )
            throw new Exception( $"'{terrain.GameObject.Name}' has no materials yet - add one with terrain_add_material, or paint with a .tmat path" );

        if ( int.TryParse( material, out var index ) )
        {
            return index >= 0 && index < materials.Count ? index
                : throw new Exception( $"Material index {index} is out of range - '{terrain.GameObject.Name}' has materials 0 to {materials.Count - 1}" );
        }

        var found = FindMaterial( terrain, material );
        return found >= 0 ? found
            : throw new Exception( $"'{material}' isn't one of the terrain's materials ({string.Join( ", ", materials.Select( ( m, i ) => $"{i} {m?.ResourceName}" ) )}) - add it with terrain_add_material{(Path.HasExtension( material ) ? ", which takes only .tmat terrain materials" : "")}" );
    }

    // Material lists are small, so undo replays the list change itself; the terrain is resolved by id as in TerrainEdit.Commit
    static void AddUndo( SceneEditorSession session, Terrain terrain, string name, Action<Terrain> undo, Action<Terrain> redo )
    {
        var scene = session.Scene;
        var componentId = terrain.Id;

        Action Apply( Action<Terrain> change ) => () =>
        {
            if ( scene.Directory.FindComponentByGuid( componentId ) is not Terrain target || target.Storage is null )
                return;

            change( target );
            MaterialsChanged( target );
        };

        session.AddUndo( name, Apply( undo ), Apply( redo ) );
        session.HasUnsavedChanges = true;
    }

    // This also rebuilds the collider when the materials give it different surfaces
    static void MaterialsChanged( Terrain terrain ) => terrain.UpdateMaterialsBuffer();
}
