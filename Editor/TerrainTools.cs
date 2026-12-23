using System;
using System.IO;
using System.Linq;
using Editor;
using Editor.Mcp;
using Sandbox;
using static LevelTools.McpHelpers;
using static LevelTools.TerrainEdit;

namespace LevelTools;

[McpToolset( "terrain", "Heightmap terrain - create terrains, read and sculpt heights, generate noise, erosion and stamps, import and export heightmaps, manage and paint terrain materials and holes, and regenerate clutter" )]
public static class TerrainTools
{
    public enum HeightMode { Set, Raise, Lower, Flatten, Smooth }

    public enum Falloff { Linear, Smooth, None }

    /// <summary>
    /// Create a game object with a flat Terrain whose data is embedded in the scene, as adding a Terrain
    /// in the editor does. Size and maximum height can be changed later with set_component (TerrainSize,
    /// TerrainHeight). It starts flat at baseHeight: give it one for terrain_set_height Lower or terrain_stamp
    /// Subtract to dig into, since heights can't go below 0. The user can undo this. Returns the new object's id - shape it with
    /// terrain_set_height, terrain_noise or terrain_stamp, and give it materials with terrain_add_material. At 4096 to
    /// 8192 the call can time out while the editor still finishes it: check terrain_get_info before retrying, since a
    /// retry makes a second terrain.
    /// </summary>
    /// <param name="name">Name for the new object.</param>
    /// <param name="position">World position of the terrain's corner as 'x,y,z'. The terrain extends along +X and +Y from it.</param>
    /// <param name="size">Width and length in units.</param>
    /// <param name="height">Maximum height in units. Heights are stored as fractions of it.</param>
    /// <param name="resolution">Heightmap texels per side: 256, 512, 1024, 2048, 4096 or 8192.</param>
    /// <param name="parent">Parent game object id in the active scene, from scene_tree or find_game_objects. Empty puts the new object at the scene root. Position stays a world position: the object keeps its world transform under the parent.</param>
    /// <param name="baseHeight">Height in units, 0 to height, the whole terrain starts at.</param>
    [McpTool( "terrain_create" )]
    public static object Create( string name = "Terrain", string position = "", float size = 1024f, float height = 512f, int resolution = 512, string parent = "",
        float baseHeight = 0f )
    {
        if ( resolution < 256 || resolution > 8192 || !System.Numerics.BitOperations.IsPow2( resolution ) )
            throw new Exception( $"Resolution {resolution} isn't one the terrain editor offers - use 256, 512, 1024, 2048, 4096 or 8192" );

        var p = OptionalPoint( "position", position, "the origin" ) ?? Vector3.Zero;
        RequireFinite( "position, size, height and baseHeight", p.x, p.y, p.z, size, height, baseHeight );
        if ( size <= 0 || height <= 0 )
            throw new Exception( "Size and height must both be above zero" );
        if ( baseHeight < 0 || baseHeight > height )
            throw new Exception( $"baseHeight {baseHeight} is outside 0 to the maximum height {height}" );

        var (session, parentGo) = CreationTarget( parent );

        using var sceneScope = session.Scene.Push();
        using var undoScope = session.UndoScope( "Create Terrain" ).WithGameObjectCreations().Push();

        var go = CreateObject( name, p, parentGo );

        var storage = new TerrainStorage { TerrainSize = size, TerrainHeight = height };
        storage.SetResolution( resolution );
        Array.Fill( storage.HeightMap, (ushort)MathF.Round( baseHeight / height * ushort.MaxValue ) );

        // Without this a storage made in code saves as a null reference and the terrain is empty on reload - the inspector does the same
        storage.EmbeddedResource = new Sandbox.Resources.EmbeddedResource { ResourceCompiler = "embed" };

        var terrain = go.Components.Create<Terrain>( false );
        terrain.Storage = storage;
        terrain.Enabled = true;

        return new { Id = go.Id, ComponentId = terrain.Id, Name = go.Name, Parent = ParentOf( go ), Position = go.WorldPosition, Size = size, Height = height, Resolution = resolution, BaseHeight = baseHeight };
    }

    /// <summary>
    /// A terrain's size, maximum height, resolution, clipmap settings, the range of heights it holds, how its materials
    /// blend (HeightBlend and BlendSharpness, set with terrain_blend_materials), and its materials with the index each
    /// one paints with.
    /// </summary>
    /// <param name="id">Terrain game object id. Empty means the scene's only terrain.</param>
    [McpTool.ReadOnly( "terrain_get_info" )]
    public static object GetInfo( string id = "" )
    {
        var terrain = ForRead( id );
        var storage = terrain.Storage;
        var heights = storage.HeightMap;

        return new
        {
            Id = terrain.GameObject.Id,
            ComponentId = terrain.Id,
            Name = terrain.GameObject.Name,
            Enabled = terrain.Active,
            Position = terrain.WorldPosition,
            Size = storage.TerrainSize,
            MaxHeight = storage.TerrainHeight,
            storage.Resolution,
            Storage = storage.EmbeddedResource is not null ? "embedded in the scene" : storage.ResourcePath,
            terrain.ClipMapLodLevels,
            terrain.SubdivisionFactor,
            LowestHeight = MathF.Round( HeightOf( terrain, heights.Min() ), 2 ),
            HighestHeight = MathF.Round( HeightOf( terrain, heights.Max() ), 2 ),
            HeightBlend = storage.MaterialSettings.HeightBlendEnabled,
            BlendSharpness = storage.MaterialSettings.HeightBlendSharpness,
            Materials = storage.Materials.Select( ( m, i ) => new { Index = i, Name = m?.ResourceName, Path = m?.ResourcePath } ).ToArray()
        };
    }

    /// <summary>
    /// The terrain height at a world position, read bilinearly between the centres of the four heightmap texels round
    /// it. A trace down meets the same height where those four lie in one plane; on a twisted square the collider's
    /// two triangles differ from it a little, and in the outer half texel by the terrain's edge, where the collider
    /// doesn't reach, it gives the edge texels' height. Height is above the terrain's own base; SurfaceZ is the
    /// world Z of the surface there. Texel is the one under the position; IsHole says that texel is cut out, so
    /// nothing stands on it there, though Height is still read.
    /// </summary>
    /// <param name="position">World position as 'x,y,z'. Only x and y matter.</param>
    /// <param name="id">Terrain game object id. Empty means the scene's only terrain.</param>
    [McpTool.ReadOnly( "terrain_get_height" )]
    public static object GetHeight( string position, string id = "" )
    {
        var at = Point( "position", position );
        var terrain = ForRead( id );
        var texel = RequireTexel( terrain, at );
        var i = texel.y * terrain.Storage.Resolution + texel.x;
        var height = SurfaceHeight( terrain, at );

        var local = terrain.WorldTransform.PointToLocal( at );
        var surface = terrain.WorldTransform.PointToWorld( new Vector3( local.x, local.y, height ) );

        return new { Id = terrain.GameObject.Id, Height = MathF.Round( height, 3 ), SurfaceZ = MathF.Round( surface.z, 3 ), Texel = texel, MaxHeight = terrain.Storage.TerrainHeight,
            new CompactTerrainMaterial( terrain.Storage.ControlMap[i] ).IsHole };
    }

    /// <summary>
    /// Sample a square grid of terrain heights centred on a position, with the lowest, highest and average.
    /// Heights[row][column]: rows run from -Y to +Y, columns from -X to +X. Samples off the terrain or in a hole
    /// are null; Holes counts the ones in holes. Heights are above the terrain's base; BaseZ is the world Z of that
    /// base under position, so a height plus BaseZ is a world Z. For slopes use trace_sample_grid, which reads the surface normal.
    /// </summary>
    /// <param name="position">Centre of the square as 'x,y,z'.</param>
    /// <param name="regionSize">Side length of the square in units.</param>
    /// <param name="samples">Samples per side, 2 to 64.</param>
    /// <param name="id">Terrain game object id. Empty means the scene's only terrain.</param>
    [McpTool.ReadOnly( "terrain_get_height_region" )]
    public static object GetHeightRegion( string position, float regionSize = 100f, [Sandbox.Range( 2, 64 )] int samples = 10, string id = "" )
    {
        var centre = Point( "position", position );
        RequireFinite( "position and regionSize", centre.x, centre.y, centre.z, regionSize );
        var terrain = ForRead( id );
        var storage = terrain.Storage;
        var step = regionSize / (samples - 1);
        var start = centre - new Vector3( regionSize / 2, regionSize / 2, 0 );

        var heights = new float?[samples][];
        var holes = 0;
        for ( var row = 0; row < samples; row++ )
        {
            heights[row] = new float?[samples];
            for ( var column = 0; column < samples; column++ )
            {
                if ( TexelAtOrEdge( terrain, start + new Vector3( column * step, row * step, 0 ) ) is not { } t ) continue;

                var i = t.y * storage.Resolution + t.x;
                if ( new CompactTerrainMaterial( storage.ControlMap[i] ).IsHole ) holes++;
                else heights[row][column] = MathF.Round( HeightOf( terrain, storage.HeightMap[i] ), 2 );
            }
        }

        var found = heights.SelectMany( x => x ).Where( x => x.HasValue ).Select( x => x.Value ).ToArray();
        if ( found.Length == 0 && holes == 0 )
            throw new Exception( $"No sample of that square falls on the terrain '{terrain.GameObject.Name}' - terrain_get_info shows its position and size" );

        // All holes is an answer, not a miss, with nothing to sum up
        var ground = found.Length > 0;
        var local = terrain.WorldTransform.PointToLocal( centre );
        return new
        {
            Id = terrain.GameObject.Id,
            BaseZ = MathF.Round( terrain.WorldTransform.PointToWorld( local.WithZ( 0 ) ).z, 3 ),
            Lowest = ground ? found.Min() : (float?)null,
            Highest = ground ? found.Max() : (float?)null,
            Average = ground ? MathF.Round( found.Average(), 2 ) : (float?)null,
            Holes = holes,
            Heights = heights
        };
    }

    /// <summary>
    /// Sculpt a circle of the heightmap, or with to a stroke from position to to, for stream beds, roads and
    /// trenches: one even band along the line, with no bumps where circles would overlap. Set moves heights
    /// toward height, Raise and Lower add or subtract it, Flatten moves them toward the height under position
    /// (with points, the first point on the terrain) and Smooth toward their neighbours' average. Strength and falloff scale the change toward the rim,
    /// by default with no crease where it meets the ground.
    /// Hardness holds full strength out to that share of the radius before the falloff starts, for a level pad
    /// or floor with a soft edge. Separate Raise and Lower strokes add up where they overlap, so chained calls dip or
    /// bulge at their shared ends; give points instead, a polyline in one call, where each texel takes only its
    /// nearest leg, so joints are as deep as the legs. For a bed, road or ramp that falls along its length, give Set
    /// a toHeight, or with points a heights list, one a point. The user can undo this, a stroke in one step.
    /// TexelsChanged counts texels whose height changed; StrokeLength is the distance from position to to, or along
    /// the points, any part off the terrain included; Bounds is the world box the edit could change. After a sculpt:
    /// rebuild the navmesh there with navmesh_generate_tile, Bounds as its box; Volume clutter needs
    /// terrain_regenerate_clutter (Infinite clutter redoes the edited tiles itself); props on the ground stay
    /// where they were, so re-ground them. Check the result with terrain_get_height. For a bank no steeper than an angle,
    /// make the falloff band, radius times (1 - hardness), at least the height it bridges divided by tan(angle), with
    /// falloff Linear: a narrow band cut into a slope leaves near-vertical faces.
    /// </summary>
    /// <param name="position">Brush centre as 'x,y,z', or where the stroke starts. Leave empty when giving points.</param>
    /// <param name="mode">How heights change.</param>
    /// <param name="height">Target height above the terrain base for Set; the amount for Raise and Lower. Unused by Flatten and Smooth.</param>
    /// <param name="radius">Brush radius in units.</param>
    /// <param name="strength">0 to 1, how far each texel moves toward its target at the centre.</param>
    /// <param name="falloff">How strength fades to the rim, measured from the stroke's line. Smooth meets the ground with no crease; Linear leaves one at the rim and a point at the centre.</param>
    /// <param name="to">Stroke end as 'x,y,z'. Omit or leave empty to sculpt one circle. Parts of the stroke off the terrain are skipped.</param>
    /// <param name="hardness">0 to 1, the share of the radius held at full strength before the falloff starts. 0 fades from the line.</param>
    /// <param name="toHeight">Set along a stroke only: the target height at to, running evenly from height at position, over any part off the terrain too. Omit for one height.</param>
    /// <param name="id">Terrain game object id. Empty means the scene's only terrain.</param>
    /// <param name="points">A polyline as 'x,y,z' points, in place of position and to; one point is one circle. Legs off the terrain are skipped.</param>
    /// <param name="heights">Set with points only: the target height at each point, one a point, running evenly along each leg. Omit for one height.</param>
    [McpTool( "terrain_set_height" )]
    public static object SetHeight( string position = "", HeightMode mode = HeightMode.Set, float height = 0f, float radius = 50f,
        [Sandbox.Range( 0, 1 )] float strength = 1f, Falloff falloff = Falloff.Smooth, string to = "",
        [Sandbox.Range( 0, 1 )] float hardness = 0f, float? toHeight = null, string id = "", string[] points = null, float[] heights = null )
    {
        RequireFinite( "height, strength, hardness and toHeight", height, strength, hardness, toHeight ?? 0f );
        var stroke = StrokePoints( position, to, points );
        var byPoints = points is { Length: > 0 };
        if ( toHeight is not null && (stroke.Length == 1 || byPoints) )
            throw new Exception( byPoints ? "toHeight is for a stroke from position to to - with points give heights, one a point"
                : "toHeight needs a stroke - give to as 'x,y,z', or leave toHeight out for one height" );
        if ( toHeight is not null && mode != HeightMode.Set )
            throw new Exception( $"toHeight only applies to Set, not {mode} - leave it out, or use mode Set" );
        if ( heights is { Length: > 0 } )
        {
            if ( !byPoints ) throw new Exception( "heights needs points - give points as 'x,y,z' each, or use height and toHeight" );
            if ( heights.Length != stroke.Length ) throw new Exception( $"heights has {heights.Length} values for {stroke.Length} points - give one a point" );
            if ( mode != HeightMode.Set ) throw new Exception( $"heights only applies to Set, not {mode} - leave it out, or use mode Set" );
            RequireFinite( "heights", heights );
        }

        var (terrain, session) = ForEdit( id );
        var map = terrain.Storage.HeightMap;
        var res = terrain.Storage.Resolution;
        var path = PathAt( terrain, stroke, radius );
        float[] ramp = heights is { Length: > 0 } ? heights : toHeight is { } last ? [height, last] : null;

        var centreHeight = 0f;
        if ( mode == HeightMode.Flatten )
        {
            // The first point on the terrain, since legs off it are skipped
            var centre = stroke.Select( p => TexelAt( terrain, p ) ).FirstOrDefault( t => t is not null ) ?? RequireTexel( terrain, stroke[0] );
            centreHeight = HeightOf( terrain, map[centre.y * res + centre.x] );
        }

        // Smooth reads the untouched heights, so the result doesn't depend on the order texels are visited
        var source = mode == HeightMode.Smooth ? (ushort[])map.Clone() : map;

        var changed = 0;
        var bounds = CommitHeights( session, terrain, stroke.Length == 1 ? $"Terrain {mode}" : $"Terrain {mode} Stroke", path.Region, () => path.ForEach( ( i, along, t ) =>
        {
            var weight = strength * FalloffWeight( falloff, hardness >= 1f ? 0f : Math.Max( 0f, (t - hardness) / (1f - hardness) ) );
            var goal = ramp is null ? height : TerrainPath.Ramp( ramp, along );

            var current = HeightOf( terrain, map[i] );
            var target = mode switch
            {
                HeightMode.Raise => current + height * weight,
                HeightMode.Lower => current - height * weight,
                HeightMode.Flatten => current + (centreHeight - current) * weight,
                HeightMode.Smooth => current + (HeightOf( terrain, Average( source, res, i, 6 ) ) - current) * weight,
                _ => current + (goal - current) * weight
            };

            var raw = RawOf( terrain, target );
            if ( raw == map[i] ) return;

            map[i] = raw;
            changed++;
        } ) );

        return new { Id = terrain.GameObject.Id, Mode = mode.ToString(), StrokeLength = StrokeLength( stroke ), TexelsChanged = changed, Bounds = bounds };
    }

    /// <summary>
    /// Replace the whole heightmap from a file in the project. A .r16 or .raw file is read as 16-bit
    /// little-endian heights, as the editor's own Import Heightmap reads it. A .r8 file is read as 8-bit
    /// heights scaled to the full height range - the editor's importer keeps the raw byte instead, so the
    /// same .r8 gives a terrain 257 times taller here. Raw files must be square and match the terrain's
    /// resolution. Any other file is read as an image, resized to the resolution, with brightness as
    /// height; PNG and JPG are read at 8 bits a channel whatever their depth, so use .r16 for 16-bit heights.
    /// Warning says when the heights are 8-bit (a .r8, or such an image): the surface then climbs in visible steps
    /// of the size it names. Bounds is the whole terrain's world box. The user can undo this.
    /// </summary>
    /// <param name="path">File path relative to the project folder, e.g. 'heightmaps/island.png'.</param>
    /// <param name="id">Terrain game object id. Empty means the scene's only terrain.</param>
    [McpTool( "terrain_import_heightmap" )]
    public static object ImportHeightmap( string path, string id = "" )
    {
        var (terrain, session) = ForEdit( id );
        var file = ProjectPath( path );

        if ( !File.Exists( file ) )
            throw new Exception( $"No file at '{path}' in the project" );

        var res = terrain.Storage.Resolution;
        var (heights, eightBit) = Path.GetExtension( file ).ToLowerInvariant() switch
        {
            ".r16" or ".raw" => (ReadRaw( file, res, 2 ), false),
            ".r8" => (ReadRaw( file, res, 1 ), true),
            _ => ReadImage( file, res )
        };

        var bounds = CommitHeights( session, terrain, "Import Heightmap", Whole( terrain ), () => heights.CopyTo( terrain.Storage.HeightMap, 0 ) );
        var step = MathF.Round( terrain.Storage.TerrainHeight / 255f, 3 );

        return new { Id = terrain.GameObject.Id, Imported = path, Resolution = res, LowestHeight = HeightOf( terrain, heights.Min() ), HighestHeight = HeightOf( terrain, heights.Max() ),
            Bounds = bounds,
            Warning = !eightBit ? null
                : $"The heights are 8-bit: the surface climbs in steps of up to {step} units - import a 16-bit .r16, or soften it with terrain_set_height mode Smooth" };
    }

    /// <summary>
    /// Write the heightmap to a file in the project, replacing any file already there - this cannot be
    /// undone. A .r16 or .raw path writes exact 16-bit little-endian heights that terrain_import_heightmap
    /// and the editor's Import Heightmap read back; a .png path writes an 8-bit grayscale image, which
    /// loses precision. Other extensions are refused. Changes no scene state.
    /// </summary>
    /// <param name="path">File path relative to the project folder ending in .r16, .raw or .png, e.g. 'heightmaps/island.r16'.</param>
    /// <param name="id">Terrain game object id. Empty means the scene's only terrain.</param>
    [McpTool( "terrain_export_heightmap" )]
    public static object ExportHeightmap( string path, string id = "" )
    {
        var terrain = ForRead( id );
        var file = ProjectPath( path );
        var heights = terrain.Storage.HeightMap;
        var res = terrain.Storage.Resolution;
        var extension = Path.GetExtension( file ).ToLowerInvariant();

        // The write replaces the file outright, so only paths that are heightmaps by name may be overwritten
        if ( extension is not (".r16" or ".raw" or ".png") )
            throw new Exception( $"'{path}' isn't a heightmap path - end it in .r16 or .raw for exact 16-bit heights, or .png for an 8-bit image" );

        byte[] bytes;

        if ( extension is ".r16" or ".raw" )
        {
            bytes = new byte[heights.Length * 2];
            Buffer.BlockCopy( heights, 0, bytes, 0, bytes.Length );
        }
        else
        {
            using var bitmap = new Bitmap( res, res );
            bitmap.SetPixels( heights.Select( h => new Color( h / (float)ushort.MaxValue, h / (float)ushort.MaxValue, h / (float)ushort.MaxValue ) ).ToArray() );
            bytes = bitmap.ToPng();
        }

        var replaced = File.Exists( file );
        Directory.CreateDirectory( Path.GetDirectoryName( file ) );
        File.WriteAllBytes( file, bytes );

        return new { Id = terrain.GameObject.Id, Written = file, Replaced = replaced, Bytes = bytes.Length, Resolution = res, Format = extension is ".r16" or ".raw" ? "r16" : "png8" };
    }

    static ushort Average( ushort[] map, int res, int index, int kernel )
    {
        int cx = index % res, cy = index / res, sum = 0, count = 0;

        for ( var y = Math.Max( 0, cy - kernel ); y <= Math.Min( res - 1, cy + kernel ); y++ )
        {
            for ( var x = Math.Max( 0, cx - kernel ); x <= Math.Min( res - 1, cx + kernel ); x++ )
            {
                sum += map[y * res + x];
                count++;
            }
        }

        return (ushort)((sum + count / 2) / count);
    }

    static ushort[] ReadRaw( string file, int res, int bytesPerTexel )
    {
        var bytes = File.ReadAllBytes( file );

        if ( bytes.Length != res * res * bytesPerTexel )
            throw new Exception( $"That file holds {bytes.Length} bytes, but a {res}x{res} terrain needs {res * res * bytesPerTexel} at {bytesPerTexel * 8} bits - export or resample it at the terrain's resolution" );

        var heights = new ushort[res * res];

        if ( bytesPerTexel == 2 )
            Buffer.BlockCopy( bytes, 0, heights, 0, bytes.Length );
        else
            for ( var i = 0; i < heights.Length; i++ ) heights[i] = (ushort)(bytes[i] * 257);

        return heights;
    }

    // Eight-bit unless the loader kept floats: it decodes PNG and JPG to 8 bits a channel, 16-bit PNGs included
    static (ushort[] Heights, bool EightBit) ReadImage( string file, int res )
    {
        using var loaded = Bitmap.CreateFromBytes( File.ReadAllBytes( file ) );

        if ( loaded is null || !loaded.IsValid )
            throw new Exception( $"'{Path.GetFileName( file )}' isn't an image the engine can read - use PNG, TGA or JPG, or a .r16 raw heightmap" );

        using var sized = loaded.Width == res && loaded.Height == res ? null : loaded.Resize( res, res );

        return ((sized ?? loaded).GetPixels()
            .Select( p => (ushort)(Math.Clamp( p.r * 0.299f + p.g * 0.587f + p.b * 0.114f, 0f, 1f ) * ushort.MaxValue) )
            .ToArray(), !loaded.IsFloatingPoint);
    }
}
