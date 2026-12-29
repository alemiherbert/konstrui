using System.Globalization;
using Konstrui.Display;
using Konstrui.Scene;

namespace Konstrui.Analysis;

/// <summary>A frame to show: its members as solid shapes, and for each result how every corner of them moves, or what it is worth.</summary>
public sealed record DrawnFrame(DisplayMesh Mesh, IReadOnlyList<ShapeSetInput> Sets, IReadOnlyList<string> Names);

/// <summary>Draws analysed members with their real cross-sections, so they bend with the frame and can be coloured by how hard they work.</summary>
public static class FrameDrawing
{
    /// <summary>Grey for a member that was not checked, then a colour for each tenth of a check used up, and red for more than all of it.</summary>
    public static ColorMap UseColours => ColorMap.Utilisation;

    /// <summary>The value that stands for a part of a check on <see cref="UseColours"/>.</summary>
    internal static double Shade(double? use) => ColorMap.Shade(use);

    public static DrawnFrame Of(FrameResults r)
    {
        var mesh = Members(r.Structure, out var memberOf);
        var uses = new float[3 * mesh.NodeCount];
        for (var i = 0; i < mesh.NodeCount; i++) uses[3 * i] = (float)Shade(r.Members[memberOf[i]].Use);
        var sets = new List<ShapeSetInput> { new("Member use (how hard each one works)", ShapeKind.Values, new[] { new NodalField(uses) }) };
        var names = new List<string> { sets[0].Name };
        foreach (var s in r.Shapes)
        {
            names.Add(s.Kind == ShapeKind.Mode ? string.Create(CultureInfo.InvariantCulture, $"{s.Name}: {s.Period:0.00} s") : s.Name);
            sets.Add(new(names[^1], s.Kind, new[] { Moves(r.Structure, s.Moves) }, s.Period));
        }
        return new(mesh, sets, names);
    }

    /// <summary>The corners of every member: a ring at each of its nodes, square to it.</summary>
    private static IEnumerable<(int Member, int Node, int Before, int After, (double Y, double Z)[] Corners)> Rings(FrameStructure s)
    {
        for (var m = 0; m < s.PiecesOf.Length; m++)
        {
            var pieces = s.PiecesOf[m];
            if (pieces.Length == 0) continue;
            var section = s.Input.Members[m].Section;
            var corners = SectionOutline.Of(s.Input.Sections[section]).Corners;
            for (var k = 0; k <= pieces.Length; k++)
                yield return (m, k == 0 ? s.Pieces[pieces[0]].I : s.Pieces[pieces[k - 1]].J, pieces[Math.Max(k - 1, 0)], pieces[Math.Min(k, pieces.Length - 1)], corners);
        }
    }

    internal static DisplayMesh Members(FrameStructure s, out int[] memberOf)
    {
        var mesh = new DisplayMeshBuilder();
        var of = new List<int>();
        var ring = 0; // the first corner of the ring before, or 0 at a member's start
        var last = -1;
        foreach (var (m, node, _, after, corners) in Rings(s))
        {
            var p = s.Pieces[after];
            var first = of.Count + 1;
            foreach (var (y, z) in corners)
            {
                var at = s.Nodes[node] + y * p.Y + z * p.Z;
                of.Add(m);
                mesh.AddNode(of.Count, at.X, at.Y, at.Z);
            }
            var ends = SectionOutline.Of(s.Input.Sections[s.Input.Members[m].Section]).Ends;
            void Close(int from) { for (var i = 0; i < ends.Length; i += 4) mesh.AddFace(m, from + ends[i], from + ends[i + 1], from + ends[i + 2], from + ends[i + 3]); }
            if (m != last) Close(first);
            else
                for (var i = 0; i < corners.Length; i++)
                {
                    var next = (i + 1) % corners.Length;
                    mesh.AddFace(m, ring + i, ring + next, first + next, first + i);
                }
            if (node == s.Pieces[s.PiecesOf[m][^1]].J) Close(first);
            (ring, last) = (first, m);
        }
        memberOf = of.ToArray();
        return mesh.Build();
    }

    /// <summary>How the corners of the drawn members move when the joints move so (six numbers a node).</summary>
    internal static NodalField Moves(FrameStructure s, double[] moves)
    {
        Point3 Move(int n) => new(moves[6 * n], moves[6 * n + 1], moves[6 * n + 2]);
        Point3 Turn(int n) => new(moves[6 * n + 3], moves[6 * n + 4], moves[6 * n + 5]);
        // A ring turns with the line of the member there, so its sides stay straight where a pinned end lets the joint turn by itself.
        Point3 Lean(int piece) { var p = s.Pieces[piece]; return p.X.Cross(1 / p.Length * (Move(p.J) - Move(p.I))); }
        var values = new List<float>();
        foreach (var (_, node, before, after, corners) in Rings(s))
        {
            var p = s.Pieces[after];
            var turn = 0.5 * (Lean(before) + Lean(after)) + Turn(node).Dot(p.X) * p.X;
            foreach (var (y, z) in corners)
            {
                var m = Move(node) + turn.Cross(y * p.Y + z * p.Z);
                values.Add((float)m.X); values.Add((float)m.Y); values.Add((float)m.Z);
            }
        }
        return new NodalField(values.ToArray());
    }
}
