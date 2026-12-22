using System;
using System.Collections.Generic;
using System.Linq;
using Editor.Mcp;
using HalfEdgeMesh;
using Sandbox;
using static LevelTools.MeshEdit;

namespace LevelTools;

[McpToolset( "mesh" )]
public static class MeshEdgeTools
{
    /// <summary>
    /// Round off edges: replace each with a band of faces cut distance back into its neighbours. More
    /// segments make a smoother curve; shape sets how round it is. The texture wraps round the bevel from the
    /// larger of the two faces, which leaves one seam, against the other. On the rim of a recess, such as a sunk panel,
    /// the engine cuts each corner short; for a true mitre, first merge the two coplanar edges that meet the rim at
    /// each corner with mesh_dissolve_edges. The user can undo this. Returns the new faces' indices, to paint the
    /// bevel apart with mesh_set_face_material, and Picked, the edges it rounded by their old indices (the first 64; PickedTotal counts them all).
    /// </summary>
    /// <param name="id">Game object id of the mesh.</param>
    /// <param name="edges">Edge indices from mesh_get_info.</param>
    /// <param name="distance">How far back from each edge to cut, in units. The engine shortens a cut wider than the neighbouring faces. Refused where the cuts would cross inside a face; the error names the largest distance that fits. A triangle with two of its edges cut can still turn over just under that distance (43.3 of 44.8 on a 100 unit equilateral one), so check its Normal in mesh_get_info.</param>
    /// <param name="segments">Faces across the bevel, 1 to 32.</param>
    /// <param name="shape">0 to 1, needs 2 or more segments. 0 is a flat chamfer, 0.42 a true round, 1 keeps the original sharp corner.</param>
    /// <param name="smoothing">Set the whole mesh's smoothing angle as well, 0 to 180 degrees. About 5 keeps the flat faces beside the bevel flat. Leave out to keep the mesh's own.</param>
    /// <param name="facing">Instead of edges: the rim of the side that faces this way, in the object's own space: up, down, +x, -x, +y, -y, all, or a direction 'x,y,z'; within 5 degrees. all is every edge whose two faces meet at an angle. Open edges and edges on a flat surface are never picked. The floor of a recess faces up too: narrow with inside.</param>
    /// <param name="inside">Instead of edges, or with facing to narrow it: a box in the object's own space as two corners 'x,y,z;x,y,z'; only edges wholly in it are picked.</param>
    [McpTool( "mesh_bevel_edges" )]
    public static object BevelEdges( string id, int[] edges = null, float distance = 5f, [Sandbox.Range( 1, 32 )] int segments = 1, [Sandbox.Range( 0, 1 )] float shape = 0.42f, float? smoothing = null,
        string facing = "", string inside = "" )
    {
        var (component, session) = ForEdit( id );
        var handles = Edges( component.Mesh, edges, facing, inside );

        RequireFinite( "distance and shape", distance, shape );
        if ( distance <= 0 )
            throw new Exception( "Distance must be above 0" );
        if ( smoothing is { } angle )
            RequireSmoothing( angle );

        // The engine never checks that a face's new corners stay in order; past this they cross into a bow-tie face
        // the engine can't triangulate (it lands in PolygonMesh.BadFaces), so it neither renders nor collides
        var (limit, edge, face) = FoldLimit( component.Mesh, handles );
        if ( distance >= limit )
            throw new Exception( $"Distance {distance} folds face {face}: the cuts either side of edge {edge} cross, leaving a face the engine can't triangulate, so it neither renders nor collides - stay under {limit:0.##}" );

        var picked = EdgeIndices( handles );
        var added = new List<FaceHandle>();
        var ok = Edit( session, component, "Bevel Edges", mesh =>
        {
            // The same mode and UV follow-up as the editor's bevel: faces the bevel can't texture are aligned to the grid
            var sides = BevelSides( mesh, handles );
            var needingUVs = new List<FaceHandle>();
            if ( !mesh.BevelEdges( handles, PolygonMesh.BevelEdgesMode.RemoveClosedEdges, segments, distance, shape, outNewFaces: added, outFacesNeedingUVs: needingUVs ) )
                return false;

            foreach ( var face in needingUVs )
                mesh.TextureAlignToGrid( mesh.Transform, face );

            mesh.ComputeFaceTextureParametersFromCoordinates( added );
            WrapBevel( mesh, sides, added );

            // With one segment the engine gives the corner triangles where a bevel stops no material, so they draw
            // as the default grey: each takes its bevel's, or failing that a neighbour's
            foreach ( var face in added.Where( f => mesh.GetFaceMaterial( f ) is null ) )
                if ( Neighbours( mesh, face ).OrderByDescending( added.Contains ).Select( mesh.GetFaceMaterial ).FirstOrDefault( m => m is not null ) is { } material )
                    mesh.SetFaceMaterial( face, material );

            component.SmoothingAngle = smoothing ?? component.SmoothingAngle;
            return true;
        }, ok => ok );

        if ( !ok )
            throw Refused( "bevel those edges" );

        return new { Id = component.GameObject.Id, Faces = Indices( added ), Mesh = Counts( component.Mesh ),
            Picked = Capped( picked ), PickedTotal = picked.Length };
    }

    /// <summary>
    /// Cut corners off: replace each vertex with a small face whose corners sit distance along each edge
    /// that met there; it takes texture scale and axes from a face it borders, and the faces round it, which the engine
    /// rebuilds under new indices, keep their own. The user can undo this. Returns the new vertices' indices and
    /// NewFaces, the corner faces, which mesh_set_face_material takes as they are.
    /// </summary>
    /// <param name="id">Game object id of the mesh.</param>
    /// <param name="vertices">Vertex indices from mesh_get_info.</param>
    /// <param name="distance">How far along each edge to cut, in units. Must stay under the shortest edge at those vertices, and under half of an edge whose both ends are listed.</param>
    [McpTool( "mesh_bevel_vertices" )]
    public static object BevelVertices( string id, int[] vertices, float distance = 5f )
    {
        var (component, session) = ForEdit( id );
        var handles = Vertices( component.Mesh, vertices );

        RequireFinite( "distance", distance );
        if ( distance <= 0 )
            throw new Exception( "Distance must be above 0" );

        // The engine never refuses a cut that reaches the next vertex, or the other end's cut when both ends
        // of an edge are bevelled; it collapses the corner into a degenerate mesh
        var mesh = component.Mesh;
        var limit = handles.Min( v =>
        {
            mesh.GetEdgesConnectedToVertex( v, out var connected );
            return connected.Min( e =>
            {
                mesh.GetEdgeVertices( e, out var a, out var b );
                var length = mesh.GetVertexPosition( a ).Distance( mesh.GetVertexPosition( b ) );
                return handles.Contains( a == v ? b : a ) ? length / 2 : length;
            } );
        } );

        if ( distance >= limit )
            throw new Exception( $"Distance {distance} reaches the next vertex, or the cut from the other end where both ends of an edge are bevelled - stay under {limit:0.##}" );

        var (ok, added, faces) = Edit( session, component, "Bevel Vertices", mesh =>
        {
            // The engine rebuilds the faces round each corner under new indices, on the world grid. A corner face lies
            // within distance of one cut vertex; any other new face gets back the projection of the old face it shares
            // most surviving vertices with, or failing that (every corner cut) the old face in its plane
            var before = mesh.FaceHandles.ToHashSet();
            var cutAt = handles.Select( mesh.GetVertexPosition ).ToArray();
            var old = handles.SelectMany( v => FacesAt( mesh, v ) ).Distinct().Select( f =>
            {
                mesh.GetFaceTextureParameters( f, out var u, out var v, out var scale );
                return (Face: OldFace.Of( mesh, f ), Vertices: mesh.GetFaceVertices( f ).Except( handles ).ToHashSet(), U: u, V: v, Scale: scale);
            } ).ToArray();
            var done = mesh.BevelVertices( handles, distance, out var outVertices );
            var fresh = mesh.FaceHandles.Where( f => !before.Contains( f ) ).ToLookup( f =>
                cutAt.Any( p => mesh.GetFaceVertices( f ).All( v => mesh.GetVertexPosition( v ).Distance( p ) <= distance * 1.01f ) ) );
            foreach ( var face in fresh[false] )
            {
                var (now, at) = (OldFace.Of( mesh, face ), mesh.GetFaceVertices( face ));
                var shared = old.MaxBy( o => at.Count( o.Vertices.Contains ) );
                var match = at.Any( shared.Vertices.Contains ) ? [shared] : old.Where( o => o.Face.Holds( now ) ).Take( 1 ).ToArray();
                foreach ( var was in match )
                    mesh.SetFaceTextureParameters( face, was.U, was.V, was.Scale );
            }

            var corners = fresh[true].ToArray();
            CarryTexture( mesh, corners );
            return (done, outVertices, corners);
        }, r => r.Item1 );
        if ( !ok )
            throw Refused( "bevel those vertices" );

        return new { Id = component.GameObject.Id, Vertices = added?.Select( v => v.Index ).ToArray() ?? [], NewFaces = Indices( faces ), Mesh = Counts( component.Mesh ) };
    }

    /// <summary>
    /// Cut the mesh open along edges: each edge becomes two open edges with vertices of their own, so the
    /// faces either side are no longer joined there. Nothing moves. The user can undo this. Returns the
    /// two new open edges of each one.
    /// </summary>
    /// <param name="id">Game object id of the mesh.</param>
    /// <param name="edges">Edge indices from mesh_get_info.</param>
    [McpTool( "mesh_split_edges" )]
    public static object SplitEdges( string id, int[] edges )
    {
        var (component, session) = ForEdit( id );
        var handles = Edges( component.Mesh, edges );

        var (ok, a, b) = Edit( session, component, "Split Edges", mesh => (mesh.SplitEdges( handles, out var halvesA, out var halvesB ), halvesA, halvesB), r => r.Item1 );
        if ( !ok )
            throw Refused( "split those edges" );

        return new { Id = component.GameObject.Id, EdgesA = EdgeIndices( a ), EdgesB = EdgeIndices( b ), Mesh = Counts( component.Mesh ) };
    }

    /// <summary>
    /// Remove edges and merge the faces either side of each into one; vertices left in a straight line are
    /// removed too. mustBePlanar skips edges between faces that aren't flat with each other. The user can
    /// undo this. Face indices change - call mesh_get_info again before the next edit.
    /// </summary>
    /// <param name="id">Game object id of the mesh.</param>
    /// <param name="edges">Edge indices from mesh_get_info.</param>
    /// <param name="mustBePlanar">Only dissolve edges whose two faces lie in one plane.</param>
    [McpTool( "mesh_dissolve_edges" )]
    public static object DissolveEdges( string id, int[] edges, bool mustBePlanar = false )
    {
        var (component, session) = ForEdit( id );
        var handles = Edges( component.Mesh, edges );
        var before = Counts( component.Mesh ).Edges;

        var removed = Edit( session, component, "Dissolve Edges", mesh =>
        {
            mesh.DissolveEdges( handles, mustBePlanar, PolygonMesh.DissolveRemoveVertexCondition.Colinear );
            mesh.ComputeFaceTextureCoordinatesFromParameters();
            return before - Counts( mesh ).Edges;
        }, removed => removed > 0 );

        if ( removed == 0 )
            throw new Exception( mustBePlanar ? "None of those edges lie between coplanar faces, so nothing was dissolved" : Refused( "dissolve those edges" ).Message );

        return new { Id = component.GameObject.Id, EdgesRemoved = removed, Mesh = Counts( component.Mesh ) };
    }

    /// <summary>
    /// Join two open edges (Open in mesh_get_info, e.g. the rims of holes) with a new face between them.
    /// The edges can be on two meshes, as with the editor's bridge tool: give idB, and that mesh is merged into
    /// id's where it stands (its faces keep their places, materials and paint) and its object is removed, so
    /// two banks built apart can be joined by one deck. edgesA and edgesB bridge several pairs in order, a whole rim
    /// in one call. New faces take texture scale and axes from a face they border. The user can undo this, as one
    /// step. Returns the new faces' indices (Face is the first); read indices again with mesh_get_info, since a merge
    /// renumbers them.
    /// </summary>
    /// <param name="id">Game object id of the mesh.</param>
    /// <param name="edgeA">The first open edge's index, on id's mesh.</param>
    /// <param name="edgeB">The second open edge's index, on idB's mesh when idB is given, else on id's.</param>
    /// <param name="idB">Game object id of a second mesh that edgeB is on. Its object must have no children and no component but its MeshComponent, since it is removed.</param>
    /// <param name="edgesA">Several first edges, instead of edgeA: edgesA[i] is bridged to edgesB[i].</param>
    /// <param name="edgesB">Several second edges, instead of edgeB, as many as edgesA.</param>
    [McpTool( "mesh_bridge_edges" )]
    public static object BridgeEdges( string id, int edgeA = -1, int edgeB = -1, string idB = "", int[] edgesA = null, int[] edgesB = null )
    {
        var one = edgeA != -1 || edgeB != -1;
        if ( one == (edgesA is { Length: > 0 } || edgesB is { Length: > 0 }) )
            throw new Exception( $"Give edgeA and edgeB, or edgesA and edgesB{(one ? ", not both" : "")}" );
        if ( one && (edgeA == -1 || edgeB == -1) )
            throw new Exception( $"Give both edgeA and edgeB - {(edgeA == -1 ? "edgeA" : "edgeB")} is missing, and a bridge joins two edges" );
        if ( one )
            (edgesA, edgesB) = ([edgeA], [edgeB]);
        if ( edgesA?.Length != edgesB?.Length )
            throw new Exception( $"edgesA has {edgesA?.Length ?? 0} edges and edgesB {edgesB?.Length ?? 0} - give edgesA and edgesB as pairs, as many of each" );

        var (component, session) = ForEdit( id );
        if ( !string.IsNullOrWhiteSpace( idB ) )
            return BridgeAcross( component, session, edgesA, edgesB, idB );

        var (a, b) = (OpenEdges( component.Mesh, edgesA, "id" ), OpenEdges( component.Mesh, edgesB, "id" ));
        if ( a.Concat( b ).DistinctBy( e => e.Index ).Count() < a.Length * 2 )
            throw new Exception( "An edge is in more than one place in edgeA, edgeB, edgesA and edgesB - each open edge can be bridged once, to another" );

        var failed = -1;
        var faces = Edit( session, component, "Bridge Edges", mesh =>
        {
            var made = new List<FaceHandle>();
            for ( var i = 0; i < a.Length && failed < 0; i++ )
            {
                if ( mesh.BridgeEdges( a[i], b[i], out var face ) ) made.Add( face );
                else failed = i;
            }

            CarryTexture( mesh, made );
            return made;
        }, _ => failed < 0 );
        if ( failed >= 0 )
            throw Refused( $"bridge edges {edgesA[failed]} and {edgesB[failed]} - they must border different faces" );

        return new { Id = component.GameObject.Id, Face = faces[0].Index, Faces = Indices( faces ), Mesh = Counts( component.Mesh ) };
    }

    // Handles of open edges in the order given; what for names the edit in the refusal
    static HalfEdgeHandle[] OpenEdges( PolygonMesh mesh, int[] indices, string name, string what = "bridging" )
    {
        var handles = indices.Select( e => Edges( mesh, [e] )[0] ).ToArray();
        if ( handles.FirstOrDefault( e => !mesh.IsEdgeOpen( e ) ) is { IsValid: true } closed )
            throw new Exception( $"Edge {closed.Index} of {name}'s mesh has faces on both sides - {what} needs open edges, the ones mesh_get_info marks Open" );
        return handles;
    }

    // The editor's bridge tool (BridgeTool.OnEnabled) merges the second mesh into a new one with the first, bridges
    // there and removes the second's object; built aside here, so a refusal leaves both meshes as they were
    static object BridgeAcross( MeshComponent component, Editor.SceneEditorSession session, int[] edgesA, int[] edgesB, string idB )
    {
        var (other, otherSession) = ForEdit( idB );
        if ( other == component )
            throw new Exception( "idB is the same mesh as id - leave idB out to bridge two edges of one mesh" );
        if ( otherSession != session )
            throw new Exception( "id and idB are in different scenes - a bridge joins meshes in one scene" );

        var go = other.GameObject;
        if ( go.Children.Count > 0 )
            throw new Exception( $"'{go.Name}' has a child ('{go.Children[0].Name}'), and bridging removes its object - move its children elsewhere first" );
        if ( go.Components.GetAll().FirstOrDefault( c => c != other ) is { } extra )
            throw new Exception( $"'{go.Name}' has a {extra.GetType().Name} besides its mesh, and bridging removes its object - remove the component or bridge the other way round" );

        var (a, b) = (OpenEdges( component.Mesh, edgesA, "id" ), OpenEdges( other.Mesh, edgesB, "idB" ));
        if ( a.DistinctBy( e => e.Index ).Count() < a.Length || b.DistinctBy( e => e.Index ).Count() < b.Length )
            throw new Exception( "An edge is in edgesA or edgesB twice - each open edge can be bridged once" );

        var merged = new PolygonMesh { Transform = component.Mesh.Transform };
        merged.MergeMesh( component.Mesh, Transform.Zero, out _, out var mapA, out _ );
        merged.MergeMesh( other.Mesh, component.WorldTransform.ToLocal( other.WorldTransform ), out _, out var mapB, out _ );
        var faces = new List<FaceHandle>();
        for ( var i = 0; i < a.Length; i++ )
        {
            if ( !merged.BridgeEdges( FullEdge( merged, mapA[a[i]] ), FullEdge( merged, mapB[b[i]] ), out var face ) )
                throw Refused( $"bridge edges {edgesA[i]} and {edgesB[i]}" );
            faces.Add( face );
        }

        CarryTexture( merged, faces );

        using var sceneScope = session.Scene.Push();
        using ( session.UndoScope( "Bridge Edges" ).WithComponentChanges( component ).WithGameObjectDestructions( go ).Push() )
        {
            component.Mesh = merged;
            component.RebuildMesh();
            go.DestroyImmediate();
        }

        return new { Id = component.GameObject.Id, Face = faces[0].Index, Faces = Indices( faces ), Merged = idB, Mesh = Counts( component.Mesh ) };
    }

    /// <summary>
    /// Split a face by adding an edge between two of its vertices. Both vertices must be on the same face
    /// and the new edge must stay inside it. The user can undo this. Returns the new edge's index.
    /// </summary>
    /// <param name="id">Game object id of the mesh.</param>
    /// <param name="vertexA">The first vertex's index.</param>
    /// <param name="vertexB">The second vertex's index.</param>
    [McpTool( "mesh_connect_vertices" )]
    public static object ConnectVertices( string id, int vertexA, int vertexB )
    {
        var (component, session) = ForEdit( id );
        var handles = Vertices( component.Mesh, [vertexA, vertexB] );
        if ( handles.Length < 2 )
            throw new Exception( "Give two different vertices" );

        var check = component.Mesh.CanConnectVertices( handles[0], handles[1] );
        if ( check != PolygonMesh.ConnectVerticesResult.Success )
        {
            throw new Exception( check switch
            {
                PolygonMesh.ConnectVerticesResult.AlreadyConnected => $"Vertices {vertexA} and {vertexB} already share an edge",
                PolygonMesh.ConnectVerticesResult.NoSharedFace => $"Vertices {vertexA} and {vertexB} aren't on the same face - mesh_get_info lists each face's vertices",
                PolygonMesh.ConnectVerticesResult.OutsideFace => "The edge would leave the face they share, which happens on concave faces - connect via another vertex",
                PolygonMesh.ConnectVerticesResult.BothVerticesInternal => "Both vertices are inside a face, not on its outline - at least one must be on the outline",
                _ => "Give two different vertices"
            } );
        }

        var (ok, edge) = Edit( session, component, "Connect Vertices", mesh => (mesh.ConnectVertices( handles[0], handles[1], out var newEdge ), newEdge), r => r.Item1 );
        if ( !ok )
            throw Refused( "connect those vertices" );

        return new { Id = component.GameObject.Id, Edge = edge.Index, Mesh = Counts( component.Mesh ) };
    }

    /// <summary>
    /// Grow new faces out of open edges, each extended amount units outward in the plane of its face - to
    /// widen a floor or continue a wall. New faces take texture scale and axes from the face each grew from, so a flat
    /// extension continues its texture. The user can undo this. Returns the new faces and outer edges; the
    /// outer edges extend again or bridge to another edge with mesh_bridge_edges.
    /// </summary>
    /// <param name="id">Game object id of the mesh.</param>
    /// <param name="edges">Open edge indices from mesh_get_info.</param>
    /// <param name="amount">How far to extend, in units.</param>
    [McpTool( "mesh_extend_edges" )]
    public static object ExtendEdges( string id, int[] edges, float amount )
    {
        var (component, session) = ForEdit( id );
        RequireFinite( "amount", amount );
        if ( amount == 0 )
            throw new Exception( "Give a non-zero amount" );

        var handles = OpenEdges( component.Mesh, Edges( component.Mesh, edges ).Select( e => e.Index ).ToArray(), "id", "extending" );

        var (ok, newEdges, newFaces) = Edit( session, component, "Extend Edges", mesh =>
        {
            var done = mesh.ExtendEdges( handles, amount, out var outEdges, out var outFaces );
            CarryTexture( mesh, outFaces );
            return (done, outEdges, outFaces);
        }, r => r.Item1 );
        if ( !ok )
            throw Refused( "extend those edges" );

        return new { Id = component.GameObject.Id, Edges = EdgeIndices( newEdges ), Faces = Indices( newFaces ), Mesh = Counts( component.Mesh ) };
    }

    /// <summary>
    /// Move vertices to new positions in the object's local space; the faces using them follow. Give vertex and
    /// position for one, or vertices and positions for several in one undo step. One returns its previous and new
    /// position; several return only how many moved. Warning names the faces this call bent: a corner more than 0.5
    /// units off the plane of the others, where it was flat before; it is left out when there are none. The user can
    /// undo this.
    /// </summary>
    /// <param name="id">Game object id of the mesh.</param>
    /// <param name="vertex">One vertex's index from mesh_get_info.</param>
    /// <param name="position">That vertex's new local position as 'x,y,z'.</param>
    /// <param name="vertices">Several vertices' indices, instead of vertex.</param>
    /// <param name="positions">Their new local positions, each 'x,y,z', in the same order.</param>
    [McpTool( "mesh_set_vertex_position" )]
    public static object SetVertexPosition( string id, int vertex = -1, string position = "", int[] vertices = null, string[] positions = null )
    {
        var one = vertex != -1 || !string.IsNullOrWhiteSpace( position );
        var several = vertices is { Length: > 0 } || positions is { Length: > 0 };
        if ( one == several )
            throw new Exception( $"Give vertex and position, or vertices and positions{(one ? ", not both" : "")}" );

        if ( one )
            (vertices, positions) = ([vertex], [position]);
        if ( vertices?.Length != positions?.Length )
            throw new Exception( $"{vertices?.Length ?? 0} vertices and {positions?.Length ?? 0} positions - give one position for each vertex" );

        var to = positions.Select( ( p, i ) => McpHelpers.Point( one ? "position" : $"positions[{i}]", p ) ).ToArray();
        var (component, session) = ForEdit( id );
        var handles = Vertices( component.Mesh, vertices );
        if ( handles.Length < vertices.Length )
            throw new Exception( "A vertex appears twice in vertices - give each one position" );
        RequireFinite( one ? "position" : "positions", to.SelectMany( p => new[] { p.x, p.y, p.z } ).ToArray() );
        var previous = handles.Select( component.Mesh.GetVertexPosition ).ToArray();
        var touched = handles.SelectMany( v => FacesAt( component.Mesh, v ) ).Distinct().ToArray();
        var flat = touched.Where( f => OutOfPlane( component.Mesh, f ) <= MostBend ).ToArray();

        Edit( session, component, one ? "Move Vertex" : "Move Vertices", mesh =>
        {
            for ( var i = 0; i < handles.Length; i++ )
                mesh.SetVertexPosition( handles[i], to[i] );

            // The texture stays put while the faces move, as with the editor's texture lock off (its default)
            mesh.ComputeFaceTextureCoordinatesFromParameters();
            return 0;
        } );

        // A face whose corners leave one plane is split into triangles along a diagonal the engine picks; only faces
        // this call bent are named
        var mesh = component.Mesh;
        var bent = flat.Select( f => (f.Index, Off: OutOfPlane( mesh, f )) ).Where( x => x.Off > MostBend ).OrderBy( x => x.Index ).ToArray();
        var warning = bent.Length == 0 ? null
            : $"{(bent.Length == 1 ? "Face" : "Faces")} {string.Join( ", ", bent.Select( x => x.Index ) )} {(bent.Length == 1 ? "is" : "are")} no longer flat (up to {bent.Max( x => x.Off ):0.#} units out of plane): each renders and collides as triangles with a crease - move the other corners too, or split it with mesh_connect_vertices";

        var result = one
            ? new Dictionary<string, object> { ["Id"] = component.GameObject.Id, ["Vertex"] = vertex, ["Previous"] = previous[0], ["Position"] = to[0] }
            : new Dictionary<string, object> { ["Id"] = component.GameObject.Id, ["Vertices"] = handles.Length };
        if ( warning is not null )
            result["Warning"] = warning;
        return result;
    }

    static IEnumerable<FaceHandle> FacesAt( PolygonMesh mesh, VertexHandle vertex ) =>
        mesh.GetFaceVerticesConnectedToVertex( vertex, out var corners ) ? corners.Select( mesh.GetHalfEdgeFace ).Where( f => f.IsValid ) : [];

    const float MostBend = 0.5f;

    // How far the farthest corner lies from the plane of three consecutive others, the worst over the face: a corner lifted
    // by d reads about d, where the average plane would split it four ways
    static float OutOfPlane( PolygonMesh mesh, FaceHandle face )
    {
        var p = mesh.GetFaceVertices( face ).Select( mesh.GetVertexPosition ).ToArray();
        var worst = 0f;
        for ( var i = 0; i < p.Length; i++ )
        {
            var (a, b) = (p[(i + 1) % p.Length] - p[i], p[(i + 2) % p.Length] - p[i]);
            var normal = Vector3.Cross( a, b );
            // three corners nearly in a line make a plane that tips at the slightest bend
            if ( normal.Length < 0.05f * a.Length * b.Length )
                continue;
            worst = MathF.Max( worst, p.Max( q => MathF.Abs( normal.Normal.Dot( q - p[i] ) ) ) );
        }

        return worst;
    }

    // Known by its plane: the engine can leave a face's index on a piece the bevel cuts off it
    readonly record struct OldFace( int Index, Vector3 Normal, Vector3 Center, float Area )
    {
        internal static OldFace Of( PolygonMesh mesh, FaceHandle face )
        {
            mesh.ComputeFaceNormal( face, out var normal );
            var p = mesh.GetFaceVertices( face ).Select( mesh.GetVertexPosition ).ToArray();
            var area = p.Select( ( a, i ) => Vector3.Cross( a - p[0], p[(i + 1) % p.Length] - p[0] ) ).Aggregate( ( a, b ) => a + b ).Length / 2;
            return new( face.Index, normal, mesh.GetFaceCenter( face ), area );
        }

        internal bool Holds( OldFace other ) => Normal.Dot( other.Normal ) > 0.999f && MathF.Abs( Normal.Dot( other.Center - Center ) ) < 0.1f;
    }

    /// <summary>The two faces of each edge before a bevel, the larger first: the texture is wrapped from that one.</summary>
    static (OldFace From, OldFace To)[] BevelSides( PolygonMesh mesh, HalfEdgeHandle[] edges ) => edges.Where( e => !mesh.IsEdgeOpen( e ) ).Select( e =>
    {
        mesh.GetFacesConnectedToEdge( e, out var a, out var b );
        var sides = new[] { OldFace.Of( mesh, a ), OldFace.Of( mesh, b ) }.OrderByDescending( f => f.Area ).ThenBy( f => f.Index ).ToArray();
        return (sides[0], sides[1]);
    } ).ToArray();

    /// <summary>
    /// Wrap the texture over each band of a bevel, face by face from the larger old face, then over the corner patches from
    /// a face already wrapped. The engine textures each half of a band from its own side, and a one-segment band from the
    /// world grid. A face that can't be wrapped keeps that.
    /// </summary>
    static void WrapBevel( PolygonMesh mesh, (OldFace From, OldFace To)[] sides, List<FaceHandle> added )
    {
        var bevel = added.Where( f => f.IsValid ).ToHashSet();
        var wrapped = new HashSet<FaceHandle>();

        foreach ( var first in bevel )
        {
            mesh.GetFaceVerticesConnectedToFace( first, out var rim );
            foreach ( var start in rim )
            {
                var from = mesh.GetHalfEdgeFace( mesh.GetOppositeHalfEdge( start ) );
                if ( !from.IsValid || bevel.Contains( from ) )
                    continue;

                // Cross the band from edge to opposite edge until it reaches an old face again
                var band = new List<FaceHandle>();
                var (edge, face) = (start, first);
                while ( bevel.Contains( face ) && !band.Contains( face ) && mesh.GetFaceVertices( face ).Length == 4 )
                {
                    band.Add( face );
                    edge = mesh.GetOppositeHalfEdge( mesh.GetNextVertexInFace( mesh.GetNextVertexInFace( edge ) ) );
                    face = mesh.GetHalfEdgeFace( edge );
                }

                if ( !face.IsValid || bevel.Contains( face ) || band.Any( wrapped.Contains ) )
                    continue;

                var (a, b) = (OldFace.Of( mesh, from ), OldFace.Of( mesh, face ));
                if ( !sides.Any( s => s.From.Holds( a ) && s.To.Holds( b ) ) )
                    continue;

                foreach ( var next in band )
                {
                    if ( !mesh.TextureWrapFromFace( from, next ) )
                        break;

                    wrapped.Add( next );
                    from = next;
                }
            }
        }

        for ( var any = true; any; )
        {
            any = false;
            foreach ( var patch in bevel.Except( wrapped ).OrderBy( f => f.Index ).ToArray() )
            {
                var source = Neighbours( mesh, patch ).Where( wrapped.Contains ).OrderBy( f => f.Index ).FirstOrDefault();
                if ( source.IsValid && mesh.TextureWrapFromFace( source, patch ) )
                    any = wrapped.Add( patch );
            }
        }
    }

    /// <summary>
    /// The largest bevel distance before a cut edge of a face shrinks to nothing and turns over, with that edge and face.
    /// Each cut edge keeps length L - distance * (start + end). Per PolygonMesh.Bevel.cs (26.11.24), an end shared with
    /// another cut edge moves to where the two cuts cross (tan of half the turn; left in place under 5 degrees), and an end
    /// beside an edge that isn't cut slides along that edge (-cos of the turn). Approximate: each cut edge is tested alone, so a
    /// triangle's corner between two cuts can pass its third edge first, and the engine's own cap per edge isn't counted.
    /// </summary>
    static (float Limit, int Edge, int Face) FoldLimit( PolygonMesh mesh, HalfEdgeHandle[] edges )
    {
        var cut = edges.Select( e => e.Index ).ToHashSet();
        var worst = (float.PositiveInfinity, -1, -1);
        var faces = edges.SelectMany( e => new[] { e, mesh.GetOppositeHalfEdge( e ) } )
            .Where( h => h.IsValid ).Select( mesh.GetHalfEdgeFace ).Where( f => f.IsValid ).Distinct();

        foreach ( var face in faces )
        {
            var v = mesh.GetFaceVertices( face );
            var p = v.Select( mesh.GetVertexPosition ).ToArray();
            mesh.ComputeFaceNormal( face, out var normal );
            var n = v.Length;
            int At( int i ) => (i % n + n) % n;
            int EdgeAt( int i ) => FullEdge( mesh, mesh.FindEdgeConnectingVertices( v[At( i )], v[At( i + 1 )] ) ).Index;
            Vector3 Dir( int i ) => (p[At( i + 1 )] - p[At( i )]).Normal;

            float End( int corner, int other )
            {
                var (a, b) = (Dir( corner - 1 ), Dir( corner ));
                var turn = MathF.Atan2( normal.Dot( Vector3.Cross( a, b ) ), a.Dot( b ) );
                if ( !cut.Contains( EdgeAt( other ) ) )
                    return -MathF.Cos( turn );
                return MathF.Abs( turn ) < MathF.PI / 36 ? 0 : MathF.Tan( turn / 2 );
            }

            for ( var i = 0; i < n; i++ )
            {
                if ( !cut.Contains( EdgeAt( i ) ) )
                    continue;

                var shrink = End( i, i - 1 ) + End( i + 1, i + 1 );
                var limit = shrink > 0 ? p[i].Distance( p[At( i + 1 )] ) / shrink : float.PositiveInfinity;
                if ( limit < worst.Item1 )
                    worst = (limit, EdgeAt( i ), face.Index);
            }
        }

        return worst;
    }

    static int[] EdgeIndices(IEnumerable<HalfEdgeHandle> edges ) => edges?.Where( e => e.IsValid ).Select( e => e.Index ).ToArray() ?? [];
}
