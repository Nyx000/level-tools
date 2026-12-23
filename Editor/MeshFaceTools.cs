using System;
using System.Collections.Generic;
using System.Linq;
using Editor.Mcp;
using HalfEdgeMesh;
using Sandbox;
using static LevelTools.MeshEdit;

namespace LevelTools;

[McpToolset( "mesh" )]
public static class MeshFaceTools
{
    /// <summary>
    /// Extrude faces: move them out and join them to where they were with new side faces. By default
    /// they move along their average normal by distance; offset moves them by an exact local vector
    /// instead. Side faces take texture scale and axes from the faces they stand on. The user can undo this. Returns the moved and the new side faces' indices,
    /// to extrude again or paint the sides with mesh_set_face_material, and Picked, the faces it was given or found (the first 64; PickedTotal counts them all).
    /// </summary>
    /// <param name="id">Game object id of the mesh.</param>
    /// <param name="faces">Face indices from mesh_get_info.</param>
    /// <param name="distance">How far to move the faces along their average normal. Negative pushes them in.</param>
    /// <param name="offset">Exact offset as 'x,y,z' in the object's local space. Overrides distance.</param>
    /// <param name="facing">Instead of faces: every face that faces this way, in the object's own space: up, down, +x, -x, +y, -y, all, or a direction 'x,y,z'; within 5 degrees.</param>
    /// <param name="inside">Instead of faces, or with facing to narrow it: a box in the object's own space as two corners 'x,y,z;x,y,z'; only faces wholly in it are picked.</param>
    [McpTool( "mesh_extrude_faces" )]
    public static object ExtrudeFaces( string id, int[] faces = null, float distance = 50f, string offset = "", string facing = "", string inside = "" )
    {
        var exact = McpHelpers.OptionalPoint( "offset", offset, "distance along the average normal" );
        var (component, session) = ForEdit( id );
        var handles = Faces( component.Mesh, faces, facing, inside );
        var picked = Indices( handles );

        RequireFinite( "distance", distance );
        if ( exact is { } o )
            RequireFinite( "offset", o.x, o.y, o.z );

        var move = exact ?? AverageNormal( component.Mesh, handles ) * distance;
        if ( move.IsNearlyZero() )
            throw new Exception( "That extrusion moves the faces nowhere - give a non-zero distance, or an offset when the faces' normals cancel out" );

        var (moved, sides) = Edit( session, component, "Extrude Faces", mesh =>
        {
            mesh.ExtrudeFaces( handles, out var newFaces, out var connecting, move );
            CarryTexture( mesh, connecting, newFaces );
            return (newFaces, connecting);
        } );

        return new { Id = component.GameObject.Id, Offset = move, Faces = Indices( moved ), SideFaces = Indices( sides ), Mesh = Counts( component.Mesh ),
            Picked = Capped( picked ), PickedTotal = picked.Length };
    }

    /// <summary>
    /// Delete faces, leaving a hole with open edges. Vertices no face uses any more go too. The user can
    /// undo this. Indices of other faces can change - call mesh_get_info again before the next edit. Returns RimEdges,
    /// the hole's open edges (the first 64; RimEdgesTotal counts them all), which mesh_bridge_edges, mesh_extend_edges
    /// and mesh_add_face take as they are, and Picked, the faces removed by their old indices (the first 64; Removed counts them all).
    /// </summary>
    /// <param name="id">Game object id of the mesh.</param>
    /// <param name="faces">Face indices from mesh_get_info.</param>
    /// <param name="facing">Instead of faces: every face that faces this way, in the object's own space: up, down, +x, -x, +y, -y, all, or a direction 'x,y,z'; within 5 degrees.</param>
    /// <param name="inside">Instead of faces, or with facing to narrow it: a box in the object's own space as two corners 'x,y,z;x,y,z'; only faces wholly in it are picked.</param>
    [McpTool( "mesh_remove_faces" )]
    public static object RemoveFaces( string id, int[] faces = null, string facing = "", string inside = "" )
    {
        var (component, session) = ForEdit( id );
        var handles = Faces( component.Mesh, faces, facing, inside );
        var picked = Indices( handles );

        var rim = Edit( session, component, "Remove Faces", mesh =>
        {
            // Known by their ends: an edge that keeps a face on its other side stays, open now
            var sides = handles.SelectMany( f =>
            {
                var v = mesh.GetFaceVertices( f );
                return v.Select( ( a, i ) => (A: a, B: v[(i + 1) % v.Length]) );
            } ).ToArray();
            mesh.RemoveFaces( handles );
            return sides.Where( s => s.A.IsValid && s.B.IsValid ).Select( s => mesh.FindEdgeConnectingVertices( s.A, s.B ) )
                .Where( e => e.IsValid && mesh.IsEdgeOpen( e ) ).Select( e => FullEdge( mesh, e ).Index ).Distinct().ToArray();
        } );

        return new { Id = component.GameObject.Id, Removed = handles.Length, Mesh = Counts( component.Mesh ), RimEdges = Capped( rim ), RimEdgesTotal = rim.Length,
            Picked = Capped( picked ) };
    }

    /// <summary>
    /// Add a face through existing vertices, e.g. to fill a hole left by mesh_remove_faces. List the
    /// vertices counter-clockwise as seen from the side the face should face. Its texture
    /// takes scale and axes from a face it borders. The user can undo this. Returns the new face's index.
    /// </summary>
    /// <param name="id">Game object id of the mesh.</param>
    /// <param name="vertices">Three or more vertex indices from mesh_get_info, in winding order.</param>
    /// <param name="material">Material asset path for the face. Empty uses the material of a face it borders, or leaves it with none if it borders no face.</param>
    [McpTool( "mesh_add_face" )]
    public static object AddFace( string id, int[] vertices, string material = "" )
    {
        var (component, session) = ForEdit( id );
        var handles = Vertices( component.Mesh, vertices );

        if ( handles.Length < vertices.Length )
            throw new Exception( "A vertex appears twice - list each corner of the face once" );

        if ( handles.Length < 3 )
            throw new Exception( "A face needs at least three vertices" );

        var mat = string.IsNullOrWhiteSpace( material ) ? null : LoadMaterial( material );

        var face = Edit( session, component, "Add Face", mesh =>
        {
            var added = mesh.AddFace( handles );
            if ( !added.IsValid ) return added;

            // The engine leaves a new face with no material; a filled hole should match the faces around it
            var paint = mat ?? (mesh.GetFacesConnectedToFace( added, out var around ) ? around.Select( mesh.GetFaceMaterial ).FirstOrDefault( m => m is not null ) : null);
            if ( paint is not null ) mesh.AssignMaterialToFaces( [added], paint );

            // AddFace leaves the texture axes zero, so every corner would share one UV; the engine's hole fill aligns too
            mesh.TextureAlignToGrid( mesh.Transform, added );
            CarryTexture( mesh, [added] );
            return added;
        }, added => added.IsValid );

        if ( !face.IsValid )
            throw new Exception( "Those vertices can't make a face - each edge can only border one face per side, so try the opposite winding or vertices around an open hole (Open edges in mesh_get_info)" );

        return new { Id = component.GameObject.Id, Face = face.Index, Mesh = Counts( component.Mesh ) };
    }

    /// <summary>
    /// Cut faces along a plane in the object's local space, splitting every face it crosses. Faces on the
    /// side the normal points away from are removed unless keepBoth is set, and the cut can be capped to
    /// close the mesh; caps take texture scale and axes from a face they border. The user can undo this. Returns the cap faces' indices,
    /// NewEdges, how many edges the cut made, and NewEdgeIndices, the edges along the cut (the first 64; NewEdgeIndicesTotal counts them all), to bevel or extend.
    /// </summary>
    /// <param name="id">Game object id of the mesh.</param>
    /// <param name="point">A point on the plane as 'x,y,z', local space.</param>
    /// <param name="normal">The plane's normal as 'x,y,z'. Faces in front of it are kept.</param>
    /// <param name="faces">Face indices to cut. Empty cuts the whole mesh.</param>
    /// <param name="keepBoth">Split faces along the plane but remove nothing.</param>
    /// <param name="cap">Close the cut with new faces where possible.</param>
    [McpTool( "mesh_clip_faces" )]
    public static object ClipFaces( string id, string point, string normal, int[] faces = null, bool keepBoth = false, bool cap = true )
    {
        var (p, n) = (McpHelpers.Point( "point", point ), McpHelpers.Point( "normal", normal ));
        var (component, session) = ForEdit( id );
        var handles = FacesOrAll( component.Mesh, faces );

        RequireFinite( "point and normal", p.x, p.y, p.z, n.x, n.y, n.z );
        if ( n.IsNearlyZero() )
            throw new Exception( "The plane normal can't be zero" );

        var capFaces = new List<FaceHandle>();
        var newEdges = new List<HalfEdgeHandle>();
        Edit( session, component, "Clip Faces", mesh =>
        {
            mesh.ClipFacesByPlaneAndCap( handles, new Plane( p, n.Normal ), !keepBoth, cap, newEdges, capFaces );
            CarryTexture( mesh, capFaces );
            return 0;
        } );

        var cut = newEdges.Where( e => e.IsValid ).Select( e => FullEdge( component.Mesh, e ).Index ).Distinct().ToArray();
        return new { Id = component.GameObject.Id, NewEdges = newEdges.Count, CapFaces = Indices( capFaces ), Mesh = Counts( component.Mesh ),
            NewEdgeIndices = Capped( cut ), NewEdgeIndicesTotal = cut.Length };
    }

    /// <summary>
    /// Give faces thickness: copies them amount units back along their normals and joins the copy to the
    /// original with side faces - a plane becomes a slab. Every edge on the outline of the faces must be
    /// open, as on a plane or around a hole. The solid faces outward. New faces take texture scale and axes from the originals. The user can undo this. Returns the
    /// indices of its front faces: with a positive amount the ones given, with a negative one new ones.
    /// </summary>
    /// <param name="id">Game object id of the mesh.</param>
    /// <param name="faces">Face indices from mesh_get_info.</param>
    /// <param name="amount">Thickness in units. Negative thickens toward the front: the faces given stay in place as the back, turned around under new indices.</param>
    [McpTool( "mesh_thicken_faces" )]
    public static object ThickenFaces( string id, int[] faces, float amount )
    {
        var (component, session) = ForEdit( id );
        var handles = Faces( component.Mesh, faces );

        RequireFinite( "amount", amount );
        if ( amount == 0 )
            throw new Exception( "Give a non-zero amount" );

        // The engine skips any face island with a closed edge on its outline, and refuses when that leaves none
        component.Mesh.FindBoundaryEdgesConnectedToFaces( handles, out var boundary );
        var closed = boundary.Where( e => !component.Mesh.IsEdgeOpen( e ) ).Select( e => FullEdge( component.Mesh, e ).Index ).FirstOrDefault( -1 );
        if ( boundary.Count == 0 || closed >= 0 )
            throw new Exception( $"Only faces whose outline is all open edges can be thickened, like a plane or a shell with a hole - {(closed >= 0 ? $"edge {closed} borders another face" : "those faces have no outline")}; mesh_get_info marks open edges" );

        var (ok, added) = Edit( session, component, "Thicken Faces", mesh =>
        {
            if ( amount < 0 )
                return ThickenForward( mesh, handles, -amount );

            var (thickened, outFaces, _) = Thicken( mesh, handles, amount );
            return (thickened, outFaces);
        }, r => r.Item1 );
        if ( !ok )
            throw Refused( "thicken those faces" );

        return new { Id = component.GameObject.Id, Faces = Indices( added ), Mesh = Counts( component.Mesh ) };
    }

    static (bool Ok, List<FaceHandle> Faces, FaceHandle[] New) Thicken( PolygonMesh mesh, IReadOnlyList<FaceHandle> faces, float amount )
    {
        var before = mesh.FaceHandles.ToHashSet();
        var ok = mesh.ThickenFaces( faces, amount, out var outFaces );
        var added = mesh.FaceHandles.Where( f => !before.Contains( f ) ).ToArray();
        CarryTexture( mesh, added );
        mesh.ComputeFaceTextureCoordinatesFromParameters();
        return (ok, outFaces, added);
    }

    // The engine takes a negative amount but leaves the solid inside out, and can only flip a whole mesh: so the faces
    // are turned around in a mesh of their own, thickened backward there and put back
    static (bool, List<FaceHandle>) ThickenForward( PolygonMesh mesh, FaceHandle[] faces, float amount )
    {
        var solid = new PolygonMesh { Transform = mesh.Transform };
        solid.MergeMesh( mesh, Transform.Zero, out _, out _, out var copies );
        var backs = faces.Select( f => copies[f] ).ToArray();
        solid.RemoveFaces( solid.FaceHandles.Except( backs ).ToArray() );
        solid.FlipAllFaces();

        var (ok, _, added) = Thicken( solid, backs, amount );
        if ( !ok )
            return (false, null);

        // Side faces stand on the back; the front shares no vertex with it
        var rim = backs.SelectMany( f => solid.GetFaceVertices( f ) ).ToHashSet();
        var fronts = added.Where( f => !solid.GetFaceVertices( f ).Any( rim.Contains ) ).ToArray();

        mesh.RemoveFaces( faces );
        mesh.MergeMesh( solid, Transform.Zero, out _, out _, out var merged );
        return (true, fronts.Select( f => merged[f] ).ToList());
    }

    /// <summary>
    /// Slice faces into a grid of cutsX by cutsY extra cuts, measured along each face's own corners. Works
    /// best on four-cornered faces. The user can undo this. Returns the resulting faces' indices, such as
    /// for mesh_extrude_faces to sink or raise a panel, and Cells: for each, the face it was cut From, its Row and Column, and its
    /// Center (local, the middle of its bounds). Columns count the parts cutsX makes and rows those cutsY makes, both from 0 at the low end of the
    /// object's x, y or z axis they run nearest, so on a block's side row 0 is the bottom one
    /// (the first 256; CellsTotal counts them all).
    /// </summary>
    /// <param name="id">Game object id of the mesh.</param>
    /// <param name="faces">Face indices from mesh_get_info.</param>
    /// <param name="cutsX">Cuts across the first direction, 0 to 64.</param>
    /// <param name="cutsY">Cuts across the second direction, 0 to 64.</param>
    [McpTool( "mesh_quad_slice_faces" )]
    public static object QuadSliceFaces( string id, int[] faces, [Sandbox.Range( 0, 64 )] int cutsX = 1, [Sandbox.Range( 0, 64 )] int cutsY = 1 )
    {
        var (component, session) = ForEdit( id );
        var handles = Faces( component.Mesh, faces );

        if ( cutsX + cutsY == 0 )
            throw new Exception( "Give at least one cut" );

        var added = new List<FaceHandle>();
        var cells = new List<object>();
        Edit( session, component, "Quad Slice Faces", mesh =>
        {
            // One at a time, as the engine's own loop goes, to know which face each new one came from
            foreach ( var face in handles )
            {
                // 60 degrees is the corner angle the editor's slice uses to find a face's four corners
                const float CornerAngle = 60f;
                var corners = mesh.GetFaceVertices( face ).ToList();
                if ( corners.Count != 4 )
                    mesh.FindCornerVerticesForFace( face, CornerAngle, out corners );
                var at = corners.Select( mesh.GetVertexPosition ).ToArray();

                var made = new List<FaceHandle>();
                mesh.QuadSliceFaces( [face], cutsX, cutsY, CornerAngle, made );
                added.AddRange( made );
                if ( made.Count > 0 && cells.Count < MostCells )
                    cells.AddRange( Cells( mesh, made.Take( MostCells - cells.Count ), face, at, cutsX + 1, cutsY + 1 ) );
            }

            // The slice leaves the new faces' UVs unset; the editor's slice recomputes them the same way
            mesh.ComputeFaceTextureCoordinatesFromParameters();
            return 0;
        } );

        return new { Id = component.GameObject.Id, Faces = Indices( added ), Mesh = Counts( component.Mesh ), Cells = cells, CellsTotal = added.Count };
    }

    // About 30 KB of reply; a finer grid is for blending or sculpting, where nobody picks a cell by number
    const int MostCells = 256;

    // The engine lists new faces in the order it cut them. The slice lays its cuts evenly between the old corners, the
    // first set along corner 0 to 1, so a cell is the one whose middle this face's is nearest
    static IEnumerable<object> Cells( PolygonMesh mesh, IEnumerable<FaceHandle> faces, FaceHandle from, Vector3[] corners, int columns, int rows )
    {
        Vector3 At( float x, float y ) => Vector3.Lerp( Vector3.Lerp( corners[0], corners[1], x ), Vector3.Lerp( corners[3], corners[2], x ), y );
        static bool Falls( Vector3 way ) => new[] { way.x, way.y, way.z }.MaxBy( MathF.Abs ) < 0;

        var (down, left) = (Falls( At( 0.5f, 1 ) - At( 0.5f, 0 ) ), Falls( At( 1, 0.5f ) - At( 0, 0.5f ) ));
        var grid = Enumerable.Range( 0, columns ).SelectMany( c => Enumerable.Range( 0, rows ).Select( r =>
            (Row: down ? rows - 1 - r : r, Column: left ? columns - 1 - c : c, Middle: At( (c + 0.5f) / columns, (r + 0.5f) / rows )) ) ).ToArray();

        return faces.Select( face =>
        {
            // The bounds' middle: a neighbour's cuts can leave extra corners along one side, which pull the average off it
            var middle = BBox.FromPoints( mesh.GetFaceVertices( face ).Select( mesh.GetVertexPosition ) ).Center;
            var cell = grid.MinBy( x => x.Middle.Distance( middle ) );
            return (object)new { face.Index, From = from.Index, cell.Row, cell.Column, Center = middle };
        } ).ToArray();
    }

    /// <summary>
    /// Turn every face of the mesh inside out, reversing its normals - for a mesh that renders inside out
    /// or that should be seen from inside, like a room. The user can undo this.
    /// </summary>
    /// <param name="id">Game object id of the mesh.</param>
    [McpTool( "mesh_flip_faces" )]
    public static object FlipFaces( string id )
    {
        var (component, session) = ForEdit( id );

        Edit( session, component, "Flip Faces", mesh =>
        {
            mesh.FlipAllFaces();
            return 0;
        } );

        return new { Id = component.GameObject.Id, Mesh = Counts( component.Mesh ) };
    }

    /// <summary>
    /// Scale the mesh's vertices about the object's origin, changing its geometry rather than the
    /// object's transform (set_game_object does that). The texture stretches with it: follow with mesh_set_texture_params
    /// (scale, and offset '0,0' to start it at the world origin again) to put it back on its grid. The user can undo this.
    /// Returns the new local bounds.
    /// </summary>
    /// <param name="id">Game object id of the mesh.</param>
    /// <param name="scale">Scale factor per axis as 'x,y,z', e.g. '2,2,1'. A negative factor mirrors the mesh; its faces are flipped to keep facing outward.</param>
    [McpTool( "mesh_scale_mesh" )]
    public static object ScaleMesh( string id, string scale )
    {
        var s = McpHelpers.Point( "scale", scale );
        var (component, session) = ForEdit( id );

        RequireFinite( "scale", s.x, s.y, s.z );
        if ( s.x == 0 || s.y == 0 || s.z == 0 )
            throw new Exception( "A zero scale would flatten the mesh - give every axis a non-zero factor" );

        Edit( session, component, "Scale Mesh", mesh =>
        {
            mesh.Scale( s );

            // The texture stretches with the mesh, as the editor's scale bake does
            mesh.ComputeFaceTextureParametersFromCoordinates();

            // An odd number of negative axes mirrors the mesh and reverses its winding, as the editor's mirror tool corrects for
            if ( (s.x < 0) ^ (s.y < 0) ^ (s.z < 0) )
                mesh.FlipAllFaces();

            return 0;
        } );

        var bounds = component.Mesh.CalculateBounds();
        return new { Id = component.GameObject.Id, Bounds = new { bounds.Mins, bounds.Maxs } };
    }

    static Vector3 AverageNormal( PolygonMesh mesh, FaceHandle[] faces )
    {
        var sum = Vector3.Zero;
        foreach ( var face in faces )
        {
            mesh.ComputeFaceNormal( face, out var normal );
            sum += normal;
        }

        return sum.Normal;
    }
}
