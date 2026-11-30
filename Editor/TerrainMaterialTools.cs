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
    /// can undo this. Find materials with asset_search with type 'tmat'; one without textures is refused.
    /// </summary>
    /// <param name="materialPath">Terrain material asset path, e.g. 'materials/sbox/terrain/grass/terrain_grass_a.tmat'.</param>
    /// <param name="id">Terrain game object id. Empty means the scene's only terrain.</param>
    [McpTool( "terrain_add_material" )]
    public static object AddMaterial( string materialPath, string id = "" )
    {
        var (terrain, session) = ForEdit( id );
        var materials = terrain.Storage.Materials;

        var material = ResourceLibrary.Get<TerrainMaterial>( materialPath )
            ?? throw new Exception( $"No terrain material at '{materialPath}' - asset_search with type 'tmat' lists them" );

        if ( material.BCRTexture is null )
            throw new Exception( $"'{materialPath}' has no textures (a compiled stub), so it paints as the error checker - pick another with asset_search and type 'tmat', or if it's your own, compile it first" );

        var index = materials.IndexOf( material );
        if ( index < 0 )
        {
            if ( materials.Count >= MaxMaterials )
                throw new Exception( $"The terrain already has {MaxMaterials} materials, the most it can paint with - remove one with terrain_remove_material" );

            materials.Add( material );
            index = materials.Count - 1;
            terrain.UpdateMaterialsBuffer();
            AddUndo( session, terrain, "Add Terrain Material", t => t.Storage.Materials.Remove( material ), t => t.Storage.Materials.Add( material ) );
        }

        return new { Id = terrain.GameObject.Id, Index = index, Name = material.ResourceName, MaterialCount = materials.Count };
    }

    /// <summary>
    /// Remove a material from a terrain's list. Later materials move down one index but painted texels
    /// keep theirs, so texels of each later material now show the next one in the list, or nothing past
    /// its end - repaint them with terrain_paint_material. The user can undo this.
    /// </summary>
    /// <param name="material">The material's index, name or asset path, as terrain_get_info lists them.</param>
    /// <param name="id">Terrain game object id. Empty means the scene's only terrain.</param>
    [McpTool( "terrain_remove_material" )]
    public static object RemoveMaterial( string material, string id = "" )
    {
        var (terrain, session) = ForEdit( id );
        var index = MaterialIndex( terrain, material );
        var removed = terrain.Storage.Materials[index];

        terrain.Storage.Materials.RemoveAt( index );
        terrain.UpdateMaterialsBuffer();
        AddUndo( session, terrain, "Remove Terrain Material", t => t.Storage.Materials.Insert( index, removed ), t => t.Storage.Materials.RemoveAt( index ) );

        return new { Id = terrain.GameObject.Id, RemovedIndex = index, RemovedName = removed?.ResourceName, MaterialCount = terrain.Storage.Materials.Count };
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
    /// and rivers. Without falloff it replaces whatever base, overlay and blend were there; with falloff it
    /// fades into them toward the rim. With minSlope or maxSlope only ground that steep takes it, so one big
    /// circle puts rock on every cliff or snow on every ledge. With minHeight or maxHeight only ground that high takes
    /// it, for a snow line or a shore; heights are above the terrain's base, as terrain_get_height_region and
    /// terrain_get_height's Height read them, not world z (a trace's hit, or SurfaceZ). Slope and height limits
    /// together paint only where both allow. Holes are kept. The user can undo this, a stroke in one step.
    /// TexelsChanged counts texels whose material changed; StrokeLength is the distance from position to
    /// to, any part off the terrain included. Check with terrain_get_material_at.
    /// </summary>
    /// <param name="position">Brush centre as 'x,y,z', or where the stroke starts.</param>
    /// <param name="material">The material's index, name or asset path, as terrain_get_info lists them. Only indices 0 to 31 can be painted.</param>
    /// <param name="radius">Brush radius in units.</param>
    /// <param name="falloff">How the material fades toward the rim. None paints it solid to the edge.</param>
    /// <param name="to">Stroke end as 'x,y,z'. Omit or leave empty to paint one circle. Parts of the stroke off the terrain are skipped.</param>
    /// <param name="minSlope">Least steep ground it paints, in degrees from level.</param>
    /// <param name="maxSlope">Steepest ground it paints, in degrees from level.</param>
    /// <param name="slopeFade">Degrees over which it fades in past those limits. 0 cuts off sharp at them.</param>
    /// <param name="minHeight">Lowest ground it paints, in units above the terrain's base. Omit for no lower limit.</param>
    /// <param name="maxHeight">Highest ground it paints, in units above the terrain's base. Omit for no upper limit.</param>
    /// <param name="heightFade">Units over which it fades in past those limits. 0 cuts off sharp at them.</param>
    /// <param name="id">Terrain game object id. Empty means the scene's only terrain.</param>
    [McpTool( "terrain_paint_material" )]
    public static object PaintMaterial( string position, string material, float radius = 50f, TerrainTools.Falloff falloff = TerrainTools.Falloff.None,
        string to = "", [Sandbox.Range( 0, 90 )] float minSlope = 0f, [Sandbox.Range( 0, 90 )] float maxSlope = 90f,
        [Sandbox.Range( 0, 90 )] float slopeFade = 5f, float? minHeight = null, float? maxHeight = null, float heightFade = 0f, string id = "" )
    {
        var (at, end) = (Point( "position", position ), StrokeEnd( to ));
        RequireFinite( "minSlope, maxSlope and slopeFade", minSlope, maxSlope, slopeFade );
        if ( minSlope > maxSlope ) throw new Exception( $"minSlope {minSlope} is over maxSlope {maxSlope}, so no ground would take it" );
        RequireFinite( "minHeight, maxHeight and heightFade", minHeight ?? 0f, maxHeight ?? 0f, heightFade );
        if ( heightFade < 0f ) throw new Exception( $"heightFade {heightFade} is under 0 - give the units it fades over, or 0 for a sharp cut" );
        if ( minHeight > maxHeight ) throw new Exception( $"minHeight {minHeight} is over maxHeight {maxHeight}, so no ground would take it" );

        var (terrain, session) = ForEdit( id );
        var index = PaintIndex( terrain, material );
        var target = new CompactTerrainMaterial( index, index, 0 );
        var (bySlope, byHeight) = (minSlope > 0f || maxSlope < 90f, minHeight is not null || maxHeight is not null);
        var (low, high) = (minHeight ?? float.NegativeInfinity, maxHeight ?? float.PositiveInfinity);

        var changed = EditControl( session, terrain, end is null ? "Terrain Paint" : "Terrain Paint Stroke", at, end, radius, falloff,
            ( c, w ) => Mix( c, target, w ),
            bySlope || byHeight ? i => (bySlope ? LimitWeight( SlopeAt( terrain, i ), minSlope, maxSlope, slopeFade ) : 1f)
                * (byHeight ? LimitWeight( HeightOf( terrain, terrain.Storage.HeightMap[i] ), low, high, heightFade ) : 1f) : null );

        return new { Id = terrain.GameObject.Id, Index = index, Name = terrain.Storage.Materials[index]?.ResourceName, Falloff = falloff.ToString(),
            StrokeLength = StrokeLength( at, end ), TexelsChanged = changed };
    }

    /// <summary>
    /// Set a two-material blend over a circle: a base material, an overlay material and how much of the
    /// overlay shows. Holes are kept. With to the brush runs along the line from position to to as one
    /// stroke. With falloff the blend fades into what was there toward the rim; over a material the blend
    /// doesn't use, it fades through its stronger material, since a texel holds only two. The user can undo
    /// this, a stroke in one step. TexelsChanged and StrokeLength are as for terrain_paint_material. Check
    /// with terrain_get_material_at.
    /// </summary>
    /// <param name="position">Brush centre as 'x,y,z', or where the stroke starts.</param>
    /// <param name="baseIndex">Index of the base material, from terrain_get_info. Only indices 0 to 31 can be painted.</param>
    /// <param name="overlayIndex">Index of the overlay material.</param>
    /// <param name="blend">0 shows only the base, 1 only the overlay.</param>
    /// <param name="radius">Brush radius in units.</param>
    /// <param name="falloff">How the blend fades toward the rim. None sets it unchanged to the edge.</param>
    /// <param name="to">Stroke end as 'x,y,z'. Omit or leave empty to blend one circle. Parts of the stroke off the terrain are skipped.</param>
    /// <param name="id">Terrain game object id. Empty means the scene's only terrain.</param>
    [McpTool( "terrain_blend_materials" )]
    public static object BlendMaterials( string position, int baseIndex = 0, int overlayIndex = 1, [Sandbox.Range( 0, 1 )] float blend = 0.5f,
        float radius = 50f, TerrainTools.Falloff falloff = TerrainTools.Falloff.None, string to = "", string id = "" )
    {
        var (at, end) = (Point( "position", position ), StrokeEnd( to ));
        var (terrain, session) = ForEdit( id );
        RequireFinite( "blend", blend );
        var b = PaintIndex( terrain, baseIndex.ToString() );
        var o = PaintIndex( terrain, overlayIndex.ToString() );
        var amount = (byte)Math.Clamp( (int)(blend * 255f), 0, 255 );
        var target = new CompactTerrainMaterial( b, o, amount );

        var changed = EditControl( session, terrain, end is null ? "Terrain Blend" : "Terrain Blend Stroke", at, end, radius, falloff,
            ( c, w ) => Mix( c, target, w ) );

        return new { Id = terrain.GameObject.Id, BaseIndex = b, OverlayIndex = o, Blend = amount / 255f, Falloff = falloff.ToString(),
            StrokeLength = StrokeLength( at, end ), TexelsChanged = changed };
    }

    /// <summary>
    /// Cut a hole through the terrain over a circle, or fill one back in. Holes don't render and nothing
    /// collides with them - use them for cave mouths and tunnels. Painted materials are kept. The user
    /// can undo this. TexelsChanged counts texels that weren't already as asked.
    /// </summary>
    /// <param name="position">Brush centre as 'x,y,z'.</param>
    /// <param name="radius">Brush radius in units.</param>
    /// <param name="enabled">True cuts a hole, false fills it.</param>
    /// <param name="id">Terrain game object id. Empty means the scene's only terrain.</param>
    [McpTool( "terrain_set_hole" )]
    public static object SetHole( string position, float radius = 10f, bool enabled = true, string id = "" )
    {
        var at = Point( "position", position );
        var (terrain, session) = ForEdit( id );

        var changed = EditControl( session, terrain, enabled ? "Terrain Hole" : "Terrain Fill Hole", at, null, radius, TerrainTools.Falloff.None,
            ( c, _ ) => c with { IsHole = enabled } );

        return new { Id = terrain.GameObject.Id, Hole = enabled, TexelsChanged = changed };
    }

    // One region, so a whole stroke is one undo step and one sync; texels the falloff gives no weight are left alone
    static int EditControl( SceneEditorSession session, Terrain terrain, string undoName, Vector3 position, Vector3? to, float radius,
        TerrainTools.Falloff falloff, Func<CompactTerrainMaterial, float, CompactTerrainMaterial> change, Func<int, float> share = null )
    {
        var map = terrain.Storage.ControlMap;
        var brush = BrushAt( terrain, position, radius, to );

        var changed = 0;
        CommitControl( session, terrain, undoName, brush.Region, () => brush.ForEach( ( i, _, _, t ) =>
        {
            var weight = FalloffWeight( falloff, t );
            if ( weight > 0f && share is not null ) weight *= share( i );
            if ( weight <= 0f ) return;

            var packed = change( new CompactTerrainMaterial( map[i] ), weight ).Packed;
            if ( packed == map[i] ) return;

            map[i] = packed;
            changed++;
        } ) );

        return changed;
    }

    // Degrees from level across a texel's neighbours, as the terrain lies before any turn of its object
    static float SlopeAt( Terrain terrain, int texel )
    {
        var storage = terrain.Storage;
        var last = storage.Resolution - 1;
        var (x, y) = (texel % storage.Resolution, texel / storage.Resolution);
        var (x0, x1, y0, y1) = (Math.Max( x - 1, 0 ), Math.Min( x + 1, last ), Math.Max( y - 1, 0 ), Math.Min( y + 1, last ));

        float At( int cx, int cy ) => HeightOf( terrain, storage.HeightMap[cy * storage.Resolution + cx] );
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

    static int MaterialIndex( Terrain terrain, string material )
    {
        var materials = terrain.Storage.Materials;

        if ( materials.Count == 0 )
            throw new Exception( $"'{terrain.GameObject.Name}' has no materials yet - add one with terrain_add_material" );

        if ( int.TryParse( material, out var index ) )
        {
            return index >= 0 && index < materials.Count ? index
                : throw new Exception( $"Material index {index} is out of range - '{terrain.GameObject.Name}' has materials 0 to {materials.Count - 1}" );
        }

        bool Matches( string value ) => string.Equals( value, material, StringComparison.OrdinalIgnoreCase );

        var found = materials.FindIndex( m => m is not null
            && (Matches( m.ResourceName ) || Matches( m.ResourcePath ) || Matches( Path.GetFileNameWithoutExtension( m.ResourcePath ) )) );

        return found >= 0 ? found
            : throw new Exception( $"'{material}' isn't one of the terrain's materials ({string.Join( ", ", materials.Select( ( m, i ) => $"{i} {m?.ResourceName}" ) )}) - add it with terrain_add_material" );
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
            target.UpdateMaterialsBuffer();
        };

        session.AddUndo( name, Apply( undo ), Apply( redo ) );
        session.HasUnsavedChanges = true;
    }
}
