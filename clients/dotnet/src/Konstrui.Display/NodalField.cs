using System.Text.Json;

namespace Konstrui.Display;

/// <summary>A movement (ux, uy, uz, metres) per mesh node index: a deflected shape or a mode shape.</summary>
public sealed class NodalField
{
    public NodalField(float[] values)
    {
        if (values.Length % 3 != 0) throw new ArgumentException("A nodal field has 3 values per node.");
        Values = values;
    }

    /// <summary>ux, uy, uz per node index.</summary>
    public float[] Values { get; }

    public int NodeCount => Values.Length / 3;

    /// <summary>Largest movement length at any node.</summary>
    public float MaxMagnitude()
    {
        var v = Values;
        var max = 0f;
        for (var i = 0; i < v.Length; i += 3)
        {
            var m = v[i] * v[i] + v[i + 1] * v[i + 1] + v[i + 2] * v[i + 2];
            if (m > max) max = m;
        }
        return MathF.Sqrt(max);
    }

    /// <summary>
    /// Reads an engine displacement list (<c>[{"nodeId", "ux", "uy", "uz", ...}]</c>, as in
    /// <c>linear3d</c> results or a mode's <c>displacements</c>) onto <paramref name="mesh"/>'s node
    /// order. Nodes the list leaves out (for example fully fixed ones) get zero movement.
    /// </summary>
    public static NodalField FromDisplacements(JsonElement displacements, DisplayMesh mesh)
    {
        var v = new float[mesh.NodeCount * 3];
        foreach (var d in displacements.EnumerateArray())
        {
            var i = mesh.IndexOf(d.GetProperty("nodeId").GetInt32());
            if (i < 0) continue;
            v[3 * i] = (float)d.GetProperty("ux").GetDouble();
            v[3 * i + 1] = (float)d.GetProperty("uy").GetDouble();
            v[3 * i + 2] = (float)d.GetProperty("uz").GetDouble();
        }
        return new NodalField(v);
    }
}

/// <summary>One mode from a <c>modal3d</c> result.</summary>
public sealed record ModeShape(int Number, double Period, double Frequency, NodalField Shape);

/// <summary>Reads engine results that the display draws.</summary>
public static class EngineResults
{
    /// <summary>The modes of a <c>modal3d</c> result, in the engine's order (mode 1 first).</summary>
    public static IReadOnlyList<ModeShape> Modes(JsonElement modalResult, DisplayMesh mesh)
    {
        var list = new List<ModeShape>();
        var n = 1;
        foreach (var m in modalResult.GetProperty("modes").EnumerateArray())
            list.Add(new ModeShape(n++, m.GetProperty("period").GetDouble(), m.GetProperty("frequency").GetDouble(),
                NodalField.FromDisplacements(m.GetProperty("displacements"), mesh)));
        return list;
    }
}
