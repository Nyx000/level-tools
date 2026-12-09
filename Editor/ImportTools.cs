using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Editor;
using Editor.Mcp;
using Sandbox;
using static LevelTools.McpHelpers;

namespace LevelTools;

[McpToolset( "import", "Bring art files into the project - write and compile a material from images or numbers, and a model from a mesh file" )]
public static class ImportTools
{
    public enum Collision
    {
        /// <summary>A convex hull around each separate piece of the mesh.</summary>
        Hull,
        /// <summary>The exact triangles, for what never moves.</summary>
        Mesh,
        None
    }

    static readonly string[] ImageTypes = [".png", ".jpg", ".jpeg", ".tga", ".psd", ".tif", ".tiff"];
    static readonly string[] MeshTypes = [".fbx", ".obj", ".dmx"];

    /// <summary>
    /// Write a material file and compile it, for the engine's standard shader unless shader names another. Images must
    /// already be under Assets; a normal, roughness or translucency image needs both sides a power of two, and so does
    /// the colour image of a translucent material. Roughness, metalness, emission and translucency each take an image or a number from 0 to
    /// 1. Compiled false comes with the compiler's reason in Error, and the written file stays. Waits up to 60 seconds
    /// for the editor's own content build, then says so, and once compiled until the colour texture it was given loads,
    /// so the next call can use it (a Warning if it hasn't in 10 s). A cut-out (alpha test) instead of a blend: leave translucency
    /// empty and give settings 'F_ALPHA_TEST=1' and 'TextureTranslucency=' the image. The user cannot undo this: it
    /// writes a project file.
    /// </summary>
    /// <param name="path">The material, relative to Assets, e.g. 'materials/crate.vmat'. Missing folders are created.</param>
    /// <param name="color">Colour image. Empty uses the tint alone.</param>
    /// <param name="normal">Normal map image, green up (OpenGL). Empty is flat.</param>
    /// <param name="roughness">Image or number. Empty is 0.6.</param>
    /// <param name="metalness">Image or number. Empty is 0.</param>
    /// <param name="emission">What glows: an image in its own colours, or a number for an even glow in the tint's colour. Empty is none.</param>
    /// <param name="emissionStrength">Brightness of the emission, linear: 2 is twice as bright. 0.001 to 1000.</param>
    /// <param name="translucency">Opacity, image or number: 1 is opaque. Empty is an opaque material.</param>
    /// <param name="tint">'r,g,b' from 0 to 1 as a colour picker shows them (sRGB), multiplied into the colour image. Empty is white.</param>
    /// <param name="uvScale">Texture repeats per UV unit.</param>
    /// <param name="twoSided">Draw the faces from behind too, for single layers such as cloth, paper and leaves.</param>
    /// <param name="shader">Shader to write for, e.g. 'shaders/glass.shader'. Empty is 'shaders/standard.shader', which complex, simple and generic stand for. With another shader what you leave empty keeps that shader's own default, and an input it doesn't have is refused.</param>
    /// <param name="settings">What else the shader offers, each 'NAME=value': a feature ('F_OVERLAY_LAYER=1'), one to four numbers ('g_flBlurAmount=0.6') or an image or number for a texture input ('TextureColorB=materials/frost_color.png'). A wrong name is refused with the shader's list.</param>
    /// <param name="overwrite">Replace the file if it exists.</param>
    /// <param name="worldSize">'w,h' in whole units: one repeat of the image covers that much at the mesh tools' default textureScale of 0.25, as the engine's own materials do; uvScale still multiplies on top. Empty sizes it by the image, 4 pixels a unit.</param>
    [McpTool( "import_material" )]
    public static async Task<object> ImportMaterial( string path, string color = "", string normal = "", string roughness = "", string metalness = "",
        string emission = "", float emissionStrength = 1, string translucency = "", string tint = "", float uvScale = 1, bool twoSided = false,
        string shader = "", string[] settings = null, bool overwrite = false, string worldSize = "" )
    {
        var full = NewFile( path, "materials/crate.vmat", overwrite );
        var rgb = OptionalPoint( "tint", tint, "white" ) ?? Vector3.One;
        var mapping = OptionalVector<Vector2>( "worldSize", worldSize, "the image's own size" );

        // The engine reads the world mapping as whole numbers
        if ( mapping is { } m && !(m.x is >= 1 and <= 1_000_000 && m.y is >= 1 and <= 1_000_000 && m.x == MathF.Floor( m.x ) && m.y == MathF.Floor( m.y )) )
            throw new Exception( $"worldSize '{worldSize}' needs two whole numbers of units, 1 or more, e.g. '64,64'" );

        RequireAbove0( "uvScale", uvScale );
        RequireAbove0( "emissionStrength", emissionStrength );
        RequireFinite( "tint", rgb.x, rgb.y, rgb.z );

        if ( rgb.ComponentMin( Vector3.Zero ) != Vector3.Zero || rgb.ComponentMax( Vector3.One ) != Vector3.One )
            throw new Exception( $"tint '{tint}' needs every part from 0 to 1" );
        if ( emissionStrength is < 0.001f or > 1000 )
            throw new Exception( $"emissionStrength {emissionStrength} is outside what the shader takes - give 0.001 to 1000" );
        if ( emissionStrength != 1 && string.IsNullOrWhiteSpace( emission ) )
            throw new Exception( "emissionStrength needs emission - give emission an image, or 1 for an even glow" );

        var sheet = new Sheet( string.IsNullOrWhiteSpace( shader ) ? StandardShader : shader.Trim() );
        var own = sheet.Shader != StandardShader; // another shader keeps its own defaults
        var flat = Numbers( rgb.x, rgb.y, rgb.z );

        // Features first: which inputs a shader takes depends on them
        foreach ( var entry in (settings ?? []).Where( sheet.NamesFeature ) )
            sheet.Take( entry );

        if ( twoSided ) sheet.Set( "F_RENDER_BACKFACES", "1", "twoSided" );

        var translucent = !string.IsNullOrWhiteSpace( translucency );
        var image = Image( "color", color, translucent );
        if ( image is not null || !own || rgb != Vector3.One ) sheet.Set( "TextureColor", image ?? flat, "color" );
        if ( image is not null && (!own || rgb != Vector3.One) ) sheet.Set( sheet.Has( "g_vColorTint" ) ? "g_vColorTint" : "g_flTintColor", flat, "tint" );
        if ( Image( "normal", normal, true ) is { } bumps ) sheet.Set( "TextureNormal", bumps, "normal" );
        if ( ImageOrNumber( "roughness", roughness, own ? "" : "0.6", true ) is { } rough ) sheet.Set( "TextureRoughness", rough, "roughness" );
        if ( !own || uvScale != 1 ) sheet.Set( "g_vTexCoordScale", Invariant( $"[{uvScale:0.000000} {uvScale:0.000000}]" ), "uvScale" );

        if ( ImageOrNumber( "metalness", metalness, own ? "" : "0", false ) is { } metal )
        {
            // With the feature off the standard shader ignores a metalness image and reads one number
            var number = metal.StartsWith( '[' ) && sheet.Has( "g_flMetalness" );
            if ( !number && sheet.Has( "F_METALNESS_TEXTURE" ) ) sheet.Set( "F_METALNESS_TEXTURE", "1", "metalness" );
            sheet.Set( number ? "g_flMetalness" : "TextureMetalness", number ? metal.TrimStart( '[' ).Split( ' ' )[0] : metal, "metalness" );
        }

        if ( !string.IsNullOrWhiteSpace( emission ) )
        {
            var glow = ImageOrNumber( "emission", emission, "", false );
            sheet.Set( "F_SELF_ILLUM", "1", "emission" );
            sheet.Set( "TextureSelfIllumMask", glow, "emission" );
            sheet.Set( "g_vSelfIllumTint", glow.StartsWith( '[' ) ? flat : Numbers( 1, 1, 1 ), "emission" );
            sheet.Set( "g_flSelfIllumAlbedoFactor", "0.000000", "emission" );
            // In stops: the shader raises 2 to it, and clamps g_flSelfIllumScale to 1
            sheet.Set( "g_flSelfIllumBrightness", Invariant( $"{MathF.Log2( emissionStrength ):0.000000}" ), "emission" );
        }

        if ( translucent )
        {
            if ( sheet.Has( "F_TRANSLUCENT" ) ) sheet.Set( "F_TRANSLUCENT", "1", "translucency" );
            sheet.Set( "TextureTranslucency", ImageOrNumber( "translucency", translucency, "", true ), "translucency" );
        }

        foreach ( var entry in (settings ?? []).Where( x => !sheet.NamesFeature( x ) ) )
            sheet.Take( entry );

        if ( mapping is { } size )
            sheet.Attributes = Invariant( $"\tSystemAttributes\n\t{{\n\t\tWorldMappingWidth \"{size.x:0}\"\n\t\tWorldMappingHeight \"{size.y:0}\"\n\t}}\n" );

        var (asset, error) = await Compile( full, sheet.Text );
        var result = new Dictionary<string, object> { ["Path"] = AssetsRelative( full ), ["Shader"] = sheet.Shader, ["Compiled"] = asset is not null, ["Error"] = error };

        if ( asset is not null && sheet.Wrote( "TextureColor" ) && sheet.BindsColor && !await ColorLoaded( asset.Path ) )
            result["Warning"] = $"Compiled, but its colour texture hadn't loaded after {TextureWaitSeconds} s - wait a moment before reading or using it";

        return result;
    }

    const int TextureWaitSeconds = 10;

    // Right after a compile the loaded material can have no colour texture for a few frames
    static async Task<bool> ColorLoaded( string path )
    {
        for ( RealTimeSince waited = 0; waited < TextureWaitSeconds; await Task.Delay( 20 ) )
        {
            if ( Material.Load( path )?.GetTexture( "g_tColor" ) is not null )
                return true;
        }

        return false;
    }

    const string StandardShader = "shaders/standard.shader";

    // A material file being written, checked against what its shader offers: the compiler drops a name it doesn't know
    // without a word
    sealed class Sheet
    {
        public string Shader { get; }
        readonly Borealis.Slang.PassModule _module;
        readonly Dictionary<string, (int Min, int Max)> _features = [];
        readonly Dictionary<string, int> _picked = [];
        Dictionary<string, Input> _inputs = [];
        readonly Dictionary<string, string> _lines = [];

        // An input as the material editor describes it (MaterialEditorDescription's variable lines)
        sealed record Input( int Register, string Ui, float[] Min, float[] Max, string Ending );
        const int TextureRegister = 7, FloatRegister = 3;

        // Written inside the layer, after the inputs
        public string Attributes { get; set; } = "";

        public Sheet( string shader )
        {
            // A name standing for another (complex for standard) compiles as that one's material
            Shader = Borealis.Source2.Shaders.ShaderAliases.Resolve( shader );

            // Inputs are in the shader's source now: a Slang .shader_c's schema is empty, and an old VFX one won't load
            var path = Shader.EndsWith( ".shader" ) ? Sandbox.FileSystem.Mounted.GetFullPath( Shader ) : null;
            if ( path is null )
                throw new Exception( $"shader '{shader}' isn't a shader - give one like 'shaders/glass.shader'; asset_search with type 'shader' lists them" );

            // A VFX shader is read as the module the material compiler converts it to
            var text = File.ReadAllText( path );
            if ( Borealis.Slang.ShaderFormat.IsVfxSource( text ) )
            {
                // The material compiler refuses these the same way (SlangMaterialCompiler), after writing the file
                if ( Borealis.Slang.PassConverter.Refuse( text ) is { } reason )
                    throw new Exception( $"shader '{shader}' can't be used: {reason}. Use a Slang shader; asset_search with type 'shader' lists them" );
                text = Borealis.Slang.PassConverter.ConvertStandalone( text, Path.GetFileNameWithoutExtension( path ) );
            }

            _module = Borealis.Slang.PassModule.FromText( path, text, [Path.GetDirectoryName( path ), Editor.FileSystem.Root.GetFullPath( "/core/shaders" )] );
            BindsColor = Borealis.Slang.MaterialInputs.Read( _module, _picked ).Textures.Any( t => t.Name == "g_tColor" );
            Describe();
        }

        // What the material editor shows for the features picked so far: a feature adds inputs (F_SELF_ILLUM) or takes
        // them away (F_METALNESS_TEXTURE takes g_flMetalness)
        void Describe()
        {
            _inputs = [];
            foreach ( var line in Borealis.Slang.MaterialEditorDescription.Describe( _module, _picked ).Split( '\n' ) )
            {
                var parts = line.Split( '\t' );
                var field = parts.Skip( 2 ).Select( x => x.Split( '=', 2 ) ).Where( x => x.Length == 2 ).ToDictionary( x => x[0], x => x[1] );

                if ( parts[0] == "feature" )
                    _features.TryAdd( parts[1], (int.Parse( field["min"] ), int.Parse( field["max"] )) );
                else if ( parts[0] == "variable" )
                    _inputs[parts[1]] = new Input( int.Parse( field["register"] ), field["ui"], Floats( field["fmin"] ), Floats( field["fmax"] ), field["ending"] );
            }
        }

        static float[] Floats( string text ) => text.Split( ' ' ).Select( x => float.Parse( x, CultureInfo.InvariantCulture ) ).ToArray();

        public bool Has( string name ) => _features.ContainsKey( name ) || _inputs.ContainsKey( name );

        public bool NamesFeature( string entry ) => entry?.IndexOf( '=' ) is > 0 and var at && _features.ContainsKey( entry[..at].Trim() );

        public bool Wrote( string name ) => _lines.ContainsKey( name );

        // The texture a colour input fills; a shader without it has nothing to wait for
        public bool BindsColor { get; }

        public void Set( string name, string value, string from )
        {
            if ( !Has( name ) ) throw new Exception( $"{from} isn't something {Shader} takes: it has no {name}. {Offers}" );
            if ( !_lines.TryAdd( name, value ) ) throw new Exception( $"settings sets {name}, which is set already - give it once" );

            if ( !_features.ContainsKey( name ) ) return;
            _picked[name] = int.Parse( value );
            Describe();
        }

        public void Take( string entry )
        {
            var at = entry?.IndexOf( '=' ) ?? -1;
            if ( at < 1 || at == entry.Length - 1 ) throw new Exception( $"settings '{entry}' isn't in the form 'g_flBlurAmount=0.6'" );

            var (name, value) = (entry[..at].Trim(), entry[(at + 1)..].Trim());

            if ( _features.TryGetValue( name, out var feature ) )
            {
                if ( !int.TryParse( value, out var pick ) || pick < feature.Min || pick > feature.Max )
                    throw new Exception( $"settings '{entry}': {name} takes {feature.Min} to {feature.Max}" );
            }
            else if ( _inputs.TryGetValue( name, out var input ) )
                value = input.Register == TextureRegister ? ImageOrNumber( name, value, "", input.Ending is "normal" or "rough" or "trans" ) : Values( entry, value, input );

            Set( name, value, "settings" );
        }

        static string Values( string entry, string value, Input input )
        {
            var parts = value.Split( ',' ).Select( x => float.TryParse( x, NumberStyles.Float, CultureInfo.InvariantCulture, out var n ) ? n : float.NaN ).ToArray();
            var (low, high) = (input.Min, input.Max);

            if ( parts.Length > 4 || !parts.All( float.IsFinite ) || input.Ui == "Color" && parts.Length < 3 )
                throw new Exception( $"settings '{entry}' needs {(input.Ui == "Color" ? "'r,g,b'" : "one to four numbers with commas")}" );
            for ( var i = 0; i < parts.Length; i++ )
                if ( parts[i] < low[i] || parts[i] > high[i] )
                    throw new Exception( Invariant( $"settings '{entry}': {parts[i]} is outside {low[i]} to {high[i]}" ) );

            var text = parts.Select( x => Invariant( $"{x:0.000000}" ) );
            return parts.Length == 1 ? (input.Register == FloatRegister ? text.First() : Invariant( $"{parts[0]:0}" )) : $"[{string.Join( ' ', text )}]";
        }

        string Offers => $"It takes {string.Join( ", ", _features.Keys.Concat( _inputs.Keys ).Order() )}";

        public string Text => $"Layer0\n{{\n\tshader \"{Shader}\"\n\t{string.Join( "\n\t", _lines.Select( x => x.Key.StartsWith( "F_" ) ? $"{x.Key} {x.Value}" : $"{x.Key} \"{x.Value}\"" ) )}\n{Attributes}}}\n";
    }

    /// <summary>
    /// Write a model file for an FBX, OBJ or DMX mesh already under Assets, compile it and read it back. One unit in the
    /// file is one inch times scale. The engine turns a file's axes as it imports it (an OBJ is taken as y up), so check
    /// Size, which covers every LOD; Triangles is the first mesh's. Unmapped lists, in lower case, the mesh's material
    /// names that resolve to nothing and draw as the error material: map them in materials. CollisionSize past Size
    /// means a piece with no thickness: the engine makes its hull an inch thick and an inch wider. A convex hull also
    /// fills an arch or a U shape. Compiled false comes with the compiler's reason in Error, and the written file
    /// stays. Waits up to 60 seconds for the editor's own content build, then says so. The user cannot undo this: it
    /// writes a project file.
    /// </summary>
    /// <param name="source">The mesh file, relative to Assets, e.g. 'models/crate.fbx'.</param>
    /// <param name="path">The model, relative to Assets, e.g. 'models/crate.vmdl'. Missing folders are created.</param>
    /// <param name="scale">Inches per unit in the file: 39.37 for metres, 0.3937 for centimetres. Collision and LODs take it too.</param>
    /// <param name="collision">Hull (a convex hull around each separate piece), Mesh (the exact triangles, for what never moves) or None.</param>
    /// <param name="collisionSource">A mesh file to make the collision from. Empty uses source.</param>
    /// <param name="materials">Material per name in the mesh file, as 'name=materials/crate.vmat'; the name's case doesn't matter.</param>
    /// <param name="lods">Simpler meshes for further away, nearest first, as 'models/crate_lod1.fbx@35'. The number grows as the model gets smaller on screen and is not a distance: 1920 wide, it switches at very roughly 8.6 units away per point.</param>
    /// <param name="surface">Physics surface of the collision, e.g. 'wood'. Empty is 'default'.</param>
    /// <param name="overwrite">Replace the file if it exists.</param>
    [McpTool( "import_model" )]
    public static async Task<object> ImportModel( string source, string path, float scale = 1, Collision collision = Collision.Hull, string collisionSource = "",
        string[] materials = null, string[] lods = null, string surface = "", bool overwrite = false )
    {
        var full = NewFile( path, "models/crate.vmdl", overwrite );
        var meshes = new List<(string File, float Switch)> { (Existing( "source", source, "models/crate.fbx", MeshTypes ), 0) };
        var solid = string.IsNullOrWhiteSpace( collisionSource ) ? null : Existing( "collisionSource", collisionSource, "models/crate_col.fbx", MeshTypes );

        RequireAbove0( "scale", scale );
        if ( solid is not null && collision == Collision.None )
            throw new Exception( "collisionSource needs a collision - give Hull or Mesh, or leave collisionSource empty" );

        surface = string.IsNullOrWhiteSpace( surface ) ? "default" : surface.Trim();
        if ( Surface.FindByName( surface ) is null )
            throw new Exception( $"surface '{surface}' isn't a physics surface - asset_search with type 'surface' lists them" );

        foreach ( var lod in lods ?? [] )
        {
            var (file, size) = Split( "lods", lod, '@', "models/crate_lod1.fbx@35" );
            if ( !float.TryParse( size, NumberStyles.Float, CultureInfo.InvariantCulture, out var at ) || !float.IsFinite( at ) || at <= meshes[^1].Switch )
                throw new Exception( Invariant( $"lods '{lod}' needs a number after @ above {meshes[^1].Switch} - each further LOD's is above the one before" ) );
            meshes.Add( (Existing( "lods", file, "models/crate_lod1.fbx", MeshTypes ), at) );
        }

        var remaps = new List<string>();
        foreach ( var entry in materials ?? [] )
        {
            var (name, to) = Split( "materials", entry, '=', "wood=materials/crate.vmat" );
            if ( !to.EndsWith( ".vmat", StringComparison.OrdinalIgnoreCase ) || AssetSystem.FindByPath( to ) is not { } material )
                throw new Exception( $"materials '{entry}': no material at '{to}' - find one with asset_search, or make it with import_material" );

            // The engine reads a mesh's material names as files, whatever they look like
            remaps.Add( $"{{ from = {Quoted( name + ".vmat" )} to = {Quoted( material.Path )} }}" );
        }

        string Mesh( string file ) => Invariant( $"filename = {Quoted( file )} import_scale = {scale:0.0#########}" );
        string NodeList( string type, IEnumerable<string> items ) => $"{{ _class = \"{type}\" children = [ {string.Join( ", ", items )} ] }}";

        var nodes = new List<string>
        {
            NodeList( "MaterialGroupList", [$"{{ _class = \"DefaultMaterialGroup\" remaps = [ {string.Join( ", ", remaps )} ] use_global_default = false }}"] ),
            NodeList( "RenderMeshList", meshes.Select( ( x, i ) => $"{{ _class = \"RenderMeshFile\" name = \"lod{i}\" {Mesh( x.File )} }}" ) )
        };

        if ( meshes.Count > 1 )
            nodes.Add( NodeList( "LODGroupList", meshes.Select( ( x, i ) => Invariant( $"{{ _class = \"LODGroup\" switch_threshold = {x.Switch:0.0#####} meshes = [ \"lod{i}\" ] }}" ) ) ) );

        if ( collision != Collision.None )
        {
            var kind = collision == Collision.Hull ? "_class = \"PhysicsHullFile\" import_mode = \"HullPerElement\"" : "_class = \"PhysicsMeshFile\"";
            nodes.Add( NodeList( "PhysicsShapeList", [$"{{ {kind} name = \"collision\" surface_prop = {Quoted( surface )} {Mesh( solid ?? meshes[0].File )} }}"] ) );
        }

        var (asset, error) = await Compile( full, "<!-- kv3 encoding:text:version{e21c7f3c-8a33-41c5-9977-a76d3a32aa0d} format:modeldoc29:version{3cec427c-1b0e-4d48-a90a-0436f33a6041} -->\n"
            + $"{{ rootNode = {{ _class = \"RootNode\" children = [ {string.Join( ",\n", nodes )} ] }} }}\n" );

        if ( asset is null )
            return new { Path = AssetsRelative( full ), Compiled = false, Error = error };

        var model = Model.Load( asset.Path );
        return new
        {
            Path = AssetsRelative( full ),
            Compiled = !model.IsError,
            Error = model.IsError ? "It compiled, but loads as the error model - read_console has the reason" : null,
            Size = model.Bounds.Size,
            Triangles = model.MeshInfo.Meshes.Where( x => (x.LodMask & 1) != 0 ).Sum( x => x.Triangles ),
            Lods = meshes.Count,
            Hulls = model.Physics?.Parts.Sum( x => x.Hulls.Count ) ?? 0,
            CollisionSize = collision == Collision.None ? (Vector3?)null : model.PhysicsBounds.Size,
            Materials = model.Materials.Select( x => x.ResourcePath ).Where( x => x != "materials/error.vmat" ).Distinct().ToList(),
            Unmapped = asset.GetUnrecognizedReferencePaths().Where( x => x.EndsWith( ".vmat" ) ).Select( x => x[..^5] ).ToList()
        };
    }

    const int BuildWaitSeconds = 60;

    // Said on every compile, and by a content build that gives way to this one, about other files
    static readonly string[] Noise = ["Failed to split search path", "describe failed"];

    // The asset is null when it didn't compile, with the reason
    static async Task<(Asset Asset, string Error)> Compile( string full, string text )
    {
        Directory.CreateDirectory( Path.GetDirectoryName( full ) );
        File.WriteAllText( full, text );

        for ( RealTimeSince waited = 0; ; )
        {
            var log = new List<string>();
            // A content build's compiles log from threads of their own
            void Listen( LogEvent e )
            {
                lock ( log ) log.Add( e.Message );
            }

            bool ok;
            Asset asset;
            EditorUtility.AddLogger( Listen );
            try
            {
                asset = AssetSystem.RegisterFile( full );
                ok = asset is not null && asset.Compile( true ) && !asset.IsCompileFailed;
            }
            finally
            {
                EditorUtility.RemoveLogger( Listen );
            }

            if ( ok ) return (asset, null);

            // Compile only says false while the editor's content build runs; the console line is the one public sign
            var building = log.Any( x => x.Contains( "content build is running", StringComparison.OrdinalIgnoreCase ) );

            if ( building && waited < BuildWaitSeconds )
            {
                await Task.Delay( 500 );
                continue;
            }

            var why = building ? $"The editor's content build was still running after {BuildWaitSeconds} seconds - asset_compile this path when it ends"
                : asset is null ? "The asset system didn't take the file"
                : string.Join( "\n", log.Where( x => !Noise.Any( x.Contains ) && !string.IsNullOrWhiteSpace( x ) ).Distinct().Take( 10 ) );
            return (null, $"{(why == "" ? "The compiler gave no reason - try asset_compile" : why)}\nThe file was written and stays at '{AssetsRelative( full )}'.");
        }
    }

    static string NewFile( string path, string example, bool overwrite )
    {
        var full = AssetsFile( "path", path, example, Path.GetExtension( example ) );

        if ( File.Exists( full ) && !overwrite )
            throw new Exception( $"path '{path}' already exists - set overwrite to replace it, or pick a new path" );

        return full;
    }

    static string Existing( string name, string path, string example, string[] types )
    {
        var full = AssetsFile( name, path, example, types );

        if ( !File.Exists( full ) )
            throw new Exception( $"{name} '{path}' doesn't exist - copy the file under Assets first" );

        return AssetsRelative( full );
    }

    // The mip filters of normals, roughness and anything translucent refuse other sizes; plain ones take any
    static string Image( string name, string path, bool powerOfTwo )
    {
        if ( string.IsNullOrWhiteSpace( path ) )
            return null;

        var file = Existing( name, path, "materials/crate_color.png", ImageTypes );
        using var bitmap = Bitmap.CreateFromBytes( File.ReadAllBytes( Path.Combine( Project.Current.GetAssetsPath(), file ) ) );

        if ( bitmap is null || !bitmap.IsValid )
            throw new Exception( $"{name} '{path}' isn't an image the engine can read - use PNG, JPG or TGA" );
        if ( powerOfTwo && !(System.Numerics.BitOperations.IsPow2( bitmap.Width ) && System.Numerics.BitOperations.IsPow2( bitmap.Height )) )
            throw new Exception( $"{name} '{path}' is {bitmap.Width} x {bitmap.Height} and here each side must be a power of two - resize it, e.g. to 256, 512 or 1024" );

        return file;
    }

    // An image's path, or a number as the vector a texture input takes in its place
    static string ImageOrNumber( string name, string value, string orElse, bool powerOfTwo )
    {
        var text = string.IsNullOrWhiteSpace( value ) ? orElse : value;

        if ( string.IsNullOrEmpty( text ) )
            return null;
        if ( !float.TryParse( text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number ) )
            return Image( name, text, powerOfTwo );
        if ( !(number >= 0 && number <= 1) )
            throw new Exception( $"{name} {value} must be from 0 to 1, or an image path" );

        return Numbers( number, number, number );
    }

    static (string Left, string Right) Split( string name, string entry, char at, string example )
    {
        var i = entry?.LastIndexOf( at ) ?? -1;
        if ( i < 1 || i == entry.Length - 1 )
            throw new Exception( $"{name} '{entry}' isn't in the form '{example}'" );

        return (entry[..i].Trim(), entry[(i + 1)..].Trim());
    }

    static void RequireAbove0( string name, float value )
    {
        RequireFinite( name, value );
        if ( value <= 0 ) throw new Exception( $"{name} must be above 0" );
    }

    // Always with decimals: the engine reads [1 1 1] as bytes, nearly black
    static string Numbers( float x, float y, float z ) => Invariant( $"[{x:0.000000} {y:0.000000} {z:0.000000} 0.000000]" );

    static string Invariant( FormattableString s ) => FormattableString.Invariant( s );

    static string Quoted( string s ) => "\"" + s.Replace( "\\", "\\\\" ).Replace( "\"", "\\\"" ) + "\"";
}
