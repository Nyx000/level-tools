using System;
using System.Collections.Generic;
using System.Linq;
using Editor.Mcp;
using HalfEdgeMesh;
using Sandbox;
using static LevelTools.MeshEdit;

namespace LevelTools;

[McpToolset( "mesh" )]
public static class MeshSurfaceTools
{
    /// <summary>
    /// Paint faces with a material, recomputing their texture coordinates as the editor's material tool
    /// does. along lays the grain along one of the object's axes in the same step, as mesh_set_texture_params does,
    /// for a board, beam or post given a wood. The user can undo this.
    /// </summary>
    /// <param name="id">Game object id of the mesh.</param>
    /// <param name="material">Material asset path, from asset_search with type 'vmat'.</param>
    /// <param name="faces">Face indices from mesh_get_info. Empty paints every face.</param>
    /// <param name="along">Axis of the object the texture's U follows on the faces painted, keeping their offset and scale; faces looking along it keep their own axes. Default changes no axes.</param>
    [McpTool( "mesh_set_face_material" )]
    public static object SetFaceMaterial( string id, string material, int[] faces = null, TextureAlong along = TextureAlong.Default )
    {
        var (component, session) = ForEdit( id );
        var handles = FacesOrAll( component.Mesh, faces );
        var mat = LoadMaterial( material );

        Edit( session, component, "Apply Material", mesh =>
        {
            mesh.AssignMaterialToFaces( handles, mat );
            foreach ( var face in handles )
            {
                if ( along == TextureAlong.Default || AxesAlong( mesh, face, along ) is not { } axes )
                    continue;
                mesh.GetFaceTextureParameters( face, out var u, out var v, out var scale );
                mesh.SetFaceTextureParameters( face, new Vector4( axes.U, u.w ), new Vector4( axes.V, v.w ), scale );
            }

            return 0;
        } );

        return new { Id = component.GameObject.Id, Material = mat.ResourcePath, Faces = handles.Length };
    }

    /// <summary>
    /// Change how a texture is projected onto faces: the U and V axes it runs along (world space), its
    /// offset in texels and its scale in units per texel. Only the arguments you give change; each face
    /// keeps the rest of its own, except that scale without offset or axes scales the offset with it, so
    /// neighbours stay aligned. The user can undo this. Returns the id and how many faces it was given; mesh_get_info reads
    /// the results. The engine derives
    /// axes, offset and scale again from the face's UVs on load, clone and any transform change, so mesh_get_info can
    /// later report other values that map the same.
    /// </summary>
    /// <param name="id">Game object id of the mesh.</param>
    /// <param name="faces">Face indices from mesh_get_info. Empty changes every face.</param>
    /// <param name="uAxis">Direction the texture's U runs as 'x,y,z', e.g. '1,0,0'.</param>
    /// <param name="vAxis">Direction the texture's V runs as 'x,y,z', e.g. '0,-1,0'.</param>
    /// <param name="offset">Texture offset as 'u,v' in texels.</param>
    /// <param name="scale">Texture scale as 'u,v'. The editor's default is 0.25,0.25.</param>
    /// <param name="along">Axis of the object U follows, projected into each face, instead of uAxis and vAxis - for planks, beams and posts. Faces looking along it keep their own axes. Default changes nothing.</param>
    [McpTool( "mesh_set_texture_params" )]
    public static object SetTextureParams( string id, int[] faces = null, string uAxis = "", string vAxis = "", string offset = "", string scale = "",
        TextureAlong along = TextureAlong.Default )
    {
        const string Kept = "each face's own";
        var u = McpHelpers.OptionalPoint( "uAxis", uAxis, Kept );
        var v = McpHelpers.OptionalPoint( "vAxis", vAxis, Kept );
        var o = McpHelpers.OptionalVector<Vector2>( "offset", offset, Kept );
        var s = McpHelpers.OptionalVector<Vector2>( "scale", scale, Kept );
        var (component, session) = ForEdit( id );
        var handles = FacesOrAll( component.Mesh, faces );

        if ( u is null && v is null && o is null && s is null && along == TextureAlong.Default )
            throw new Exception( "Give at least one of uAxis, vAxis, offset, scale or along" );
        if ( along != TextureAlong.Default && (u is not null || v is not null) )
            throw new Exception( "Give along or uAxis and vAxis, not both - along sets both axes" );

        Vector3 ua = u ?? default, va = v ?? default;
        Vector2 of = o ?? default, sc = s ?? default;
        RequireFinite( "uAxis, vAxis, offset and scale", ua.x, ua.y, ua.z, va.x, va.y, va.z, of.x, of.y, sc.x, sc.y );
        if ( u is not null && ua.IsNearlyZero() || v is not null && va.IsNearlyZero() || s is not null && (sc.x == 0 || sc.y == 0) )
            throw new Exception( "Axes and scale can't be zero" );

        Edit( session, component, "Set Texture Parameters", mesh =>
        {
            foreach ( var face in handles )
            {
                mesh.GetFaceTextureParameters( face, out var axisU, out var axisV, out var faceScale );

                var axes = along == TextureAlong.Default ? null : AxesAlong( mesh, face, along );

                // The engine keeps the offset in each axis' w component, in texels, so a new scale shifts the texture
                // unless the offset follows it
                var keep = s is { } to && u is null && v is null ? faceScale / to : Vector2.One;
                var newU = new Vector4( u ?? axes?.U ?? (Vector3)axisU, o?.x ?? axisU.w * keep.x );
                var newV = new Vector4( v ?? axes?.V ?? (Vector3)axisV, o?.y ?? axisV.w * keep.y );
                mesh.SetFaceTextureParameters( face, newU, newV, s ?? faceScale );
            }

            return 0;
        } );

        return new { Id = component.GameObject.Id, Faces = handles.Length };
    }

    /// <summary>
    /// Set the vertex colour of vertices, on every face corner that uses them. It shows only with a material
    /// whose shader uses vertex colour (blendable.shader); a Warning names the painted faces' materials whose
    /// shader doesn't declare vertex-paint colour support, and the paint is still applied. No Warning is not a
    /// guarantee: a blendable material can limit the colour to its tint mask. The colour multiplies the material's own,
    /// so it can darken or tint but never lighten. The user can undo this.
    /// </summary>
    /// <param name="id">Game object id of the mesh.</param>
    /// <param name="vertices">Vertex indices from mesh_get_info.</param>
    /// <param name="color">Colour as 'r,g,b,a' (0-1 floats), '#rrggbb' or a name like 'red'.</param>
    [McpTool( "mesh_set_vertex_color" )]
    public static object SetVertexColor( string id, int[] vertices, string color )
    {
        var value = ColorOf( color );
        return Paint( id, vertices, "Set Vertex Color", ( mesh, corner ) => mesh.SetVertexColor( corner, value ),
            m => m is not null && m.Flags.GetInt( "VertexPaintUIPickColor" ) == 1 ? null
                : "its shader doesn't declare vertex-paint colour support, so the colour likely won't show - give those faces a blendable.shader material with mesh_set_face_material" );
    }

    /// <summary>
    /// Set the blend weights of vertices, on every face corner that uses them - what the editor's vertex
    /// paint tool writes in Blend mode for materials that blend several layers. r blends in the second layer,
    /// g the third, b the fourth; a is never read. A Warning names the painted faces' materials that have no
    /// layers to blend or don't read a non-zero weight, and the weights are still written. No Warning is not a
    /// guarantee: the layers can look alike. Weights blend from vertex to vertex along the edges, so a large face blends
    /// corner to corner: slice it first (mesh_quad_slice_faces) where the blend should run. The user can undo this.
    /// </summary>
    /// <param name="id">Game object id of the mesh.</param>
    /// <param name="vertices">Vertex indices from mesh_get_info.</param>
    /// <param name="blend">All four weights as 'r,g,b,a', each 0 to 1.</param>
    [McpTool( "mesh_set_vertex_blend" )]
    public static object SetVertexBlend( string id, int[] vertices, string blend )
    {
        var w = McpHelpers.Vector<Vector4>( "blend", blend );
        RequireFinite( "blend", w.x, w.y, w.z, w.w );
        if ( new[] { w.x, w.y, w.z, w.w }.Any( x => x < 0 || x > 1 ) )
            throw new Exception( "Each blend weight must be 0 to 1" );

        return Paint( id, vertices, "Set Vertex Blend", ( mesh, corner ) => mesh.SetVertexBlend( corner, new Color( w.x, w.y, w.z, w.w ) ),
            m => BlendProblem( m, [w.x, w.y, w.z, w.w] ) );
    }

    // blendable.shader reads r from 2 layers, g from 3, b from 4 and never a (as x, y, z, w; blendable.shader, MaterialMultiblend::From)
    static string BlendProblem( Material material, float[] weights )
    {
        var layers = BlendLayers( material );
        if ( layers == 0 )
            return "it has no layers to blend, so the weights won't show - give those faces a blendable.shader material with layers (often named *_blend) with mesh_set_face_material";

        var unread = "rgba".Where( ( _, i ) => weights[i] > 0 && (i == 3 || i >= layers) ).ToArray();
        return unread.Length == 0 ? null
            : $"it blends {layers + 1} layers and reads only {string.Join( ", ", "rgb".Take( Math.Min( layers, 3 ) ) )}, so {string.Join( ", ", unread )} won't show - move it to a weight the material reads, or use a material with more layers";
    }

    // Layers past the base one, counted from the shader flags as the editor's vertex paint tool counts them
    static int BlendLayers( Material material )
    {
        for ( var n = 5; n >= 2; n-- )
            if ( material is not null && material.Flags.GetInt( $"VertexPaintUI{n}Layer" ) == 1 )
                return n - 1;

        return 0;
    }

    // problem gives why a material won't show the paint, or null. The callers read the shader flags the editor's vertex
    // paint tool reads (VertexPaintTool.UI.cs); blendable.shader declares them and is the engine shader that reads the
    // mesh's paint. A face with no material renders the default dev material, which shows neither.
    static object Paint( string id, int[] vertices, string undoName, Action<PolygonMesh, HalfEdgeHandle> paint, Func<Material, string> problem )
    {
        var (component, session) = ForEdit( id );
        var handles = Vertices( component.Mesh, vertices );

        // Colour and blend live on face corners (half-edges), not vertices, so paint every corner a vertex has.
        // The engine's list also holds the face-less half-edges of open boundaries, and is null for a lone vertex.
        var mesh = component.Mesh;
        var corners = handles.Select( v => mesh.GetFaceVerticesConnectedToVertex( v, out var all )
            ? all.Where( c => mesh.GetHalfEdgeFace( c ).IsValid ).ToArray()
            : [] ).ToArray();

        if ( Array.FindIndex( corners, c => c.Length == 0 ) is var lone and >= 0 )
            throw new Exception( $"Vertex {handles[lone].Index} is on no face, so it has no corners to paint" );

        var hidden = corners.SelectMany( c => c ).Select( c => mesh.GetFaceMaterial( mesh.GetHalfEdgeFace( c ) ) ).Distinct()
            .Select( m => (Name: m?.ResourcePath ?? "(no material, renders the default dev material)", Problem: problem( m )) )
            .Where( x => x.Problem is not null ).Select( x => $"Faces with {x.Name}: {x.Problem}" ).ToArray();

        // On 26.12.08a the engine's in-place paint update never reaches the screen (the drawn model keeps its own copy
        // of the vertex buffers), so the mesh is rebuilt whole: setting an edge's own smoothing marks it changed and
        // nothing else. A whole rebuild also forgets where a baked lightmap sits in the atlas; the shape is unchanged,
        // so the place is given back, inside the undo step so a redo keeps it too. Drop both when painting draws again.
        var atlas = component.LightmapOffset;
        Edit( session, component, undoName, m =>
        {
            foreach ( var corner in corners.SelectMany( c => c ) )
                paint( m, corner );

            var touched = corners[0][0];
            m.SetEdgeSmoothing( touched, m.GetEdgeSmoothing( touched ) );
            return 0;
        }, rebuilt: () =>
        {
            if ( atlas is not null )
                component.LightmapOffset = atlas;
        } );

        var response = new Dictionary<string, object>
        {
            ["Id"] = component.GameObject.Id,
            ["Vertices"] = handles.Length,
            ["Corners"] = corners.Sum( c => c.Length )
        };

        if ( hidden.Length > 0 )
            response["Warning"] = string.Join( "; ", hidden );

        return response;
    }
}
