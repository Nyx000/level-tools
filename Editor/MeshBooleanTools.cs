using System;
using System.Collections.Generic;
using System.Linq;
using Editor.Mcp;
using HalfEdgeMesh;
using Sandbox;
using static LevelTools.MeshEdit;

namespace LevelTools;

/// <summary>What mesh_boolean makes of two meshes: the first less the second, both as one, or only where they overlap.</summary>
public enum MeshBoolean { Subtract, Union, Intersect }

[McpToolset( "mesh" )]
public static class MeshBooleanTools
{
    // A side this near a side of the other mesh counts as flush with it, and is moved this far past it
    const float FlushGap = 0.05f;

    // The engine splits every face by every plane of the other mesh, on the editor's own thread: this many took 2 seconds
    const long MostSplits = 600000;

    // Shorter edges than this are worth a word: hard to select, bevel or texture
    const float ShortEdge = 1;

    readonly record struct Flush( FaceHandle Face, FaceHandle Target, Vector3 Normal, bool Same );

    /// <summary>
    /// Cut one mesh with another, join two into one, or keep only where they overlap, as the editor's Boolean Tool does. Subtract
    /// opens a doorway or window in a wall that is already there: place a block the size of the opening, sticking out of the wall
    /// on both sides or flush with it, and cut with it; for an arched one cut again with a cylinder as wide, its middle at the block's
    /// top. Blocks, wedges and cylinders cut clean; a ball is often refused, since the engine leaves holes, and one with few segments
    /// has the best chance. The new faces of a Subtract or an Intersect take the material and texture layout of the faces they meet; a
    /// Union's keep their own. The engine merges faces lying in one plane over the whole mesh, so cut before slicing or painting:
    /// FlatEdgesMerged counts the edges that went, and Warning names materials that met there. A cutter's side flush with the mesh's is
    /// moved 0.05 past it (MovedPastFlush); one that rests on a side of the same mesh, such as a doorway's on the floor, is held 0.05
    /// off it (HeldOffFlush), which leaves a skin that thin where it also cuts: reach a little into that side to cut it away. ShortestEdge is returned when under 1 unit. The other mesh's object is removed unless keepOther.
    /// Refused, with both meshes as they were, when either has open edges, when they don't meet, when a Union's sides lie flush, and
    /// when the result would have holes. The user can undo it in one step. Returns NewFaces (the first 64), the faces the other mesh left, to paint or trim apart.
    /// </summary>
    /// <param name="id">Game object id of the mesh to change. It keeps its object, components and place.</param>
    /// <param name="other">Game object id of the mesh to cut, join or intersect it with, where it stands. Unless keepOther, its object must have no children and no component but its MeshComponent, since it is removed.</param>
    /// <param name="operation">Subtract takes other's shape out of the mesh, Union makes the two one, Intersect keeps only what is inside both.</param>
    /// <param name="keepOther">Leave the other mesh's object as it is, such as to cut several walls with one cutter.</param>
    [McpTool( "mesh_boolean" )]
    public static object Boolean( string id, string other, MeshBoolean operation = MeshBoolean.Subtract, bool keepOther = false )
    {
        if ( !Enum.IsDefined( operation ) )
            throw new Exception( $"operation {(int)operation} is not one of {string.Join( ", ", Enum.GetNames<MeshBoolean>() )}" );

        var (component, session) = ForEdit( id );
        var second = SecondMesh( component, session, other, "other", "mesh_boolean", removed: !keepOther, "keep it with keepOther" );
        var (at, otherAt) = (component.WorldTransform, second.WorldTransform);
        RequirePlainScale( component.GameObject, at, otherAt );
        RequirePlainScale( second.GameObject, otherAt, at );
        var (faces, otherFaces) = (component.Mesh.FaceHandles.Count(), second.Mesh.FaceHandles.Count());
        var (planes, otherPlanes) = (Planes( component.Mesh ), Planes( second.Mesh ));
        if ( otherPlanes * (faces + otherPlanes) + planes * (otherFaces + planes) > MostSplits )
            throw new Exception( $"The meshes' {faces} and {otherFaces} faces lie in {planes} and {otherPlanes} planes, and working through them would hold the editor up for seconds - use a simpler shape, such as a ball with fewer segments" );

        // Both in the first mesh's space, on copies, so a refusal leaves the meshes and the undo history alone
        var result = Copy( component.Mesh, component.Mesh, Transform.Zero );
        var cutter = Copy( component.Mesh, second.Mesh, at.ToLocal( otherAt ) );
        var (own, others) = (SolidVolume( result, component.GameObject.Name ), SolidVolume( cutter, second.GameObject.Name ));

        var flush = FlushSides( result, cutter );
        if ( operation == MeshBoolean.Union && flush.Count > 0 )
            throw new Exception( $"The side of '{second.GameObject.Name}' facing {Look( flush[0].Normal )} lies in one plane with a side of '{component.GameObject.Name}', over it or close beside it, and the engine leaves holes when it joins those - move it, or make it larger or smaller, by 0.1 or more on that side. For a plain extension use mesh_extrude_faces" );
        foreach ( var side in flush )
            MovePast( result, cutter, side );

        var (flat, lost) = FlatEdges( result );
        if ( operation == MeshBoolean.Union && FlatEdges( cutter ) is var more )
            (flat, lost) = (flat + more.Count, lost.Union( more.Materials ).ToArray());
        var marks = Mark( cutter );
        result.PerformBoolean( cutter, Transform.Zero, operation switch
        {
            MeshBoolean.Union => PolygonMesh.BooleanOperation.Union,
            MeshBoolean.Intersect => PolygonMesh.BooleanOperation.Intersect,
            _ => PolygonMesh.BooleanOperation.Subtract
        } );

        var added = result.FaceHandles.Where( f => result.GetFaceMaterial( f ) is { } m && marks.ContainsKey( m ) ).ToArray();
        RequireMet( operation, result, added, own, others, component.GameObject.Name, second.GameObject.Name );
        if ( Edges( result ).Count( result.IsEdgeOpen ) is var open and > 0 )
            throw new Exception( $"The engine left {open} open edges where the meshes meet, so nothing was changed - its cuts are clean with straight-sided shapes such as blocks and cylinders, and often not with a ball: give a ball fewer segments, or move '{second.GameObject.Name}' a little" );

        if ( operation == MeshBoolean.Union )
            foreach ( var face in added )
                result.SetFaceMaterial( face, marks[result.GetFaceMaterial( face )] );
        else
            Dress( result, added, component.Mesh );
        result.ComputeFaceTextureCoordinatesFromParameters();

        var placed = Replace( session, component, $"Boolean {operation}", result, keepOther ? null : second.GameObject );

        var made = new Dictionary<string, object>
        {
            ["Id"] = component.GameObject.Id,
            ["NewFaces"] = Capped( Indices( added.Select( f => placed[f] ) ) ),
            ["NewFacesTotal"] = added.Length,
            ["Mesh"] = Counts( component.Mesh )
        };
        if ( !keepOther )
            made["Removed"] = other;
        foreach ( var sides in flush.GroupBy( f => f.Same ) )
            made[sides.Key ? "MovedPastFlush" : "HeldOffFlush"] = sides.Select( f => Look( f.Normal ) ).Distinct().ToArray();
        var shortest = Edges( result ).Min( e => Length( result, e ) );
        if ( shortest < ShortEdge )
            made["ShortestEdge"] = MathF.Round( shortest, 3 );
        if ( flat > 0 )
            made["FlatEdgesMerged"] = flat;
        if ( lost.Length > 0 )
            made["Warning"] = $"The engine merged faces lying in one plane, and some had different materials ({string.Join( ", ", lost )}): each merged face has one of them now";
        return made;
    }

    static PolygonMesh Copy( PolygonMesh into, PolygonMesh source, Transform place )
    {
        var copy = new PolygonMesh();
        copy.SetTransform( into.Transform );
        copy.MergeMesh( source, place, out _, out _, out _ );
        return copy;
    }

    // An uneven scale on a mesh turned against the other shears it, which a Transform can't hold
    static void RequirePlainScale( GameObject go, Transform own, Transform against )
    {
        var s = own.Scale;
        if ( s.x <= 0 || s.y <= 0 || s.z <= 0 )
            throw new Exception( $"'{go.Name}' has a scale of {s}, and a mirrored or flat mesh can't be cut or joined - set its scale to 1 and scale its geometry with mesh_scale_mesh" );
        if ( (MathF.Abs( s.x - s.y ) > 0.001f || MathF.Abs( s.x - s.z ) > 0.001f) && own.Rotation.Distance( against.Rotation ) > 0.01f )
            throw new Exception( $"'{go.Name}' has an uneven scale of {s} and is turned against the other mesh - set its scale to 1 and scale its geometry with mesh_scale_mesh" );
    }

    static float SolidVolume( PolygonMesh mesh, string name )
    {
        var open = Edges( mesh ).Count( mesh.IsEdgeOpen );
        if ( open > 0 || !mesh.FaceHandles.Any() )
            throw new Exception( $"'{name}' isn't closed: {open} of its edges are open, so it has no inside to cut or join - close it with mesh_add_face or mesh_bridge_edges, or give a flat piece thickness with mesh_thicken_faces" );

        var volume = Volume( mesh );
        return volume > 0 ? volume : throw new Exception( $"'{name}' is inside out - turn its faces with mesh_flip_faces first" );
    }

    static float Volume( PolygonMesh mesh )
    {
        // From a corner of the mesh, not the origin: far from it, rounding outgrows a small mesh's volume
        var from = mesh.GetVertexPosition( mesh.VertexHandles.First() );
        double six = 0;
        foreach ( var face in mesh.FaceHandles )
        {
            var p = Corners( mesh, face ).Select( c => c - from ).ToArray();
            for ( var i = 1; i < p.Length - 1; i++ )
                six += p[0].Dot( p[i].Cross( p[i + 1] ) );
        }

        return (float)(six / 6);
    }

    static Vector3[] Corners( PolygonMesh mesh, FaceHandle face ) =>
        mesh.GetVerticesConnectedToFace( face, out var vertices ) ? vertices.Select( mesh.GetVertexPosition ).ToArray() : [];

    static float Length( PolygonMesh mesh, HalfEdgeHandle edge )
    {
        mesh.GetEdgeVertices( edge, out var a, out var b );
        return mesh.GetVertexPosition( a ).Distance( mesh.GetVertexPosition( b ) );
    }

    /// <summary>Sides of the cutter lying in one plane with a side of the mesh and over it. The engine asks whether each piece's
    /// middle is inside the other mesh, and there the answer is a coin toss.</summary>
    static List<Flush> FlushSides( PolygonMesh mesh, PolygonMesh cutter )
    {
        var sides = mesh.FaceHandles.Select( f => (Face: f, Normal: NormalOf( mesh, f ), Corners: Corners( mesh, f )) ).ToArray();
        var flush = new List<Flush>();
        foreach ( var face in cutter.FaceHandles )
        {
            var normal = NormalOf( cutter, face );
            var corners = Corners( cutter, face );
            var hit = sides.FirstOrDefault( s => MathF.Abs( normal.Dot( s.Normal ) ) > 0.99f
                && corners.All( c => MathF.Abs( (c - s.Corners[0]).Dot( s.Normal ) ) < FlushGap ) && Overlap( corners, s.Corners, normal ) );
            if ( hit.Corners is not null )
                flush.Add( new( face, hit.Face, normal, normal.Dot( hit.Normal ) > 0 ) );
        }

        return flush;
    }

    static Vector3 NormalOf( PolygonMesh mesh, FaceHandle face )
    {
        mesh.ComputeFaceNormal( face, out var normal );
        return normal;
    }

    // By their boxes in the plane, so sides close beside each other count too: one missed would be a hole
    static bool Overlap( Vector3[] a, Vector3[] b, Vector3 normal )
    {
        var turn = Rotation.LookAt( normal ).Inverse;
        var (boxA, boxB) = (BBox.FromPoints( a.Select( p => turn * p ) ), BBox.FromPoints( b.Select( p => turn * p ) ));
        return boxA.Mins.y < boxB.Maxs.y && boxB.Mins.y < boxA.Maxs.y && boxA.Mins.z < boxB.Maxs.z && boxB.Mins.z < boxA.Maxs.z;
    }

    /// <summary>Moves a flush side of the cutter just past the mesh's: out of it where both face the same way, so it cuts clean through,
    /// and off it where they face each other. Corners slide along the edge leading away from the side, so its neighbours stay flat.</summary>
    static void MovePast( PolygonMesh mesh, PolygonMesh cutter, Flush side )
    {
        var normal = side.Normal;
        var plane = Corners( mesh, side.Target )[0].Dot( normal ) + (side.Same ? FlushGap : -FlushGap);
        if ( !cutter.GetVerticesConnectedToFace( side.Face, out var vertices ) )
            return;

        // Worked out first: an edge between two moved corners would point the wrong way
        var moves = vertices.Select( v =>
        {
            var from = cutter.GetVertexPosition( v );
            cutter.GetEdgesConnectedToVertex( v, out var edges );
            var away = edges.Select( e =>
            {
                cutter.GetEdgeVertices( e, out var a, out var b );
                return (from - cutter.GetVertexPosition( a == v ? b : a )).Normal;
            } ).Where( d => MathF.Abs( d.Dot( normal ) ) > 0.1f ).ToArray();
            var along = away.Length == 1 ? away[0] : normal;
            return (Vertex: v, To: from + along * ((plane - from.Dot( normal )) / along.Dot( normal )));
        } ).ToArray();
        foreach ( var (vertex, to) in moves )
            cutter.SetVertexPosition( vertex, to );
    }

    /// <summary>Gives the cutter's faces copies of their materials that no other face has, to know them by afterwards.</summary>
    static Dictionary<Material, Material> Mark( PolygonMesh cutter )
    {
        var marks = new Dictionary<Material, Material>();
        foreach ( var faces in cutter.FaceHandles.ToArray().GroupBy( cutter.GetFaceMaterial ) )
        {
            var mark = (faces.Key ?? Material.Load( DefaultMaterial )).CreateCopy( $"leveltools_boolean_{marks.Count}" );
            marks[mark] = faces.Key;
            foreach ( var face in faces )
                cutter.SetFaceMaterial( face, mark );
        }

        return marks;
    }

    static void RequireMet( MeshBoolean operation, PolygonMesh result, FaceHandle[] added, float own, float others, string name, string other )
    {
        var left = result.FaceHandles.Any() ? Volume( result ) : 0;
        var least = MathF.Min( own, others ) * 0.0001f;
        if ( operation != MeshBoolean.Union && left < least )
            throw new Exception( operation == MeshBoolean.Subtract
                ? $"Nothing of '{name}' would be left: '{other}' covers all of it - delete it with delete_game_object if that is what you want"
                : $"'{name}' and '{other}' don't overlap, so nothing would be left - both are placed in the world, so check their positions" );
        if ( operation == MeshBoolean.Subtract && own - left < least )
            throw new Exception( $"'{other}' doesn't reach into '{name}', so there is nothing to cut - both are placed in the world, so check their positions" );
        if ( operation == MeshBoolean.Intersect && own - left < least )
            throw new Exception( $"'{name}' lies wholly inside '{other}', so there is nothing to take off" );
        if ( operation == MeshBoolean.Union && own + others - left < least )
            throw new Exception( $"'{name}' and '{other}' don't overlap, so there is nothing to join - to keep two apart pieces together, parent both to one object" );
        if ( operation == MeshBoolean.Union && (left - own < least || left - others < least) )
            throw new Exception( $"One of '{name}' and '{other}' lies wholly inside the other, so there is nothing to join" );
    }

    /// <summary>Edges between two faces in one plane, which the engine dissolves over the whole mesh, and the materials that meet across them.</summary>
    static (int Count, string[] Materials) FlatEdges( PolygonMesh mesh )
    {
        var flat = Edges( mesh ).Select( e =>
        {
            mesh.GetFacesConnectedToEdge( e, out var a, out var b );
            return (A: a, B: b);
        } ).Where( f => NormalOf( mesh, f.A ).Dot( NormalOf( mesh, f.B ) ) > 0.999f ).ToArray();
        return (flat.Length, flat.Select( f => (mesh.GetFaceMaterial( f.A )?.ResourcePath ?? "none", mesh.GetFaceMaterial( f.B )?.ResourcePath ?? "none") )
            .Where( m => m.Item1 != m.Item2 ).SelectMany( m => new[] { m.Item1, m.Item2 } ).Distinct().ToArray());
    }

    static long Planes( PolygonMesh mesh ) => mesh.FaceHandles.Select( f =>
    {
        var normal = NormalOf( mesh, f );
        return ((normal * 100).SnapToGrid( 1 ), MathF.Round( Corners( mesh, f ).FirstOrDefault().Dot( normal ), 1 ));
    } ).Distinct().Count();

    /// <summary>The cut's faces continue what they meet, material and texture; a hollow inside, which meets nothing, takes the mesh's first face's.</summary>
    static void Dress( PolygonMesh mesh, FaceHandle[] added, PolygonMesh before )
    {
        var first = before.FaceHandles.First();
        before.GetFaceTextureParameters( first, out _, out _, out var scale );
        var left = added.ToHashSet();
        while ( left.Count > 0 )
        {
            var next = left.Select( f => (Face: f, Source: Neighbours( mesh, f ).FirstOrDefault( n => !left.Contains( n ) )) ).Where( x => x.Source.IsValid ).ToArray();
            if ( next.Length == 0 )
                break;
            foreach ( var (face, source) in next )
            {
                mesh.SetFaceMaterial( face, mesh.GetFaceMaterial( source ) );
                left.Remove( face );
            }
        }

        foreach ( var face in left )
        {
            mesh.SetFaceMaterial( face, before.GetFaceMaterial( first ) );
            SetTextureAxes( mesh, face, AlongOf( before, first ), scale );
        }

        CarryTexture( mesh, added.Except( left ) );
    }
}
