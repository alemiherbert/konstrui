using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Konstrui.Engine.Model;

// Units throughout: metres, kN, seconds, radians; Young's modulus in MPa.
// Field names match the engine's JSON exactly. Anything the engine accepts that these types leave
// out (plates, shells, constraints, solver options...) can go in ExtensionData, or be sent as raw
// JSON through EngineClient.CallAsync.

/// <summary>A 3D frame model: nodes, materials, sections, frame elements, supports and loads.</summary>
public sealed class FrameModel3D
{
    public Dictionary<string, Node3D> Nodes { get; set; } = new();
    public Dictionary<string, Material> Materials { get; set; } = new();
    public Dictionary<string, Section3D> Sections { get; set; } = new();
    public Dictionary<string, FrameElement3D> Elements { get; set; } = new();
    public Dictionary<string, Support3D> Supports { get; set; } = new();
    public List<Load3D> Loads { get; set; } = new();
    /// <summary>Floors that are rigid in plan. Null when there are none.</summary>
    public List<FloorConstraint>? Constraints { get; set; }
    /// <summary>Mass beyond the members' own, for dynamic analyses.</summary>
    public AddedMass3D? Masses { get; set; }

    /// <summary>Other top-level fields the engine accepts, sent as they are.</summary>
    [JsonExtensionData] public Dictionary<string, JsonElement>? ExtensionData { get; set; }

    private static string Key(int id) => id.ToString(CultureInfo.InvariantCulture);

    public Node3D AddNode(int id, double x, double y, double z) => Nodes[Key(id)] = new Node3D { Id = id, X = x, Y = y, Z = z };

    /// <param name="eMPa">Young's modulus in MPa (200000 for steel).</param>
    public Material AddMaterial(int id, double eMPa, double nu) => Materials[Key(id)] = new Material { Id = id, E = eMPa, Nu = nu };

    /// <param name="a">Area, m².</param>
    /// <param name="iy">Second moment about the local y axis, m⁴.</param>
    /// <param name="iz">Second moment about the local z axis, m⁴.</param>
    /// <param name="j">Torsion constant, m⁴.</param>
    public Section3D AddSection(int id, double a, double iy, double iz, double j) => Sections[Key(id)] = new Section3D { Id = id, A = a, Iy = iy, Iz = iz, J = j };

    public FrameElement3D AddFrame(int id, int nodeI, int nodeJ, int materialId, int sectionId) =>
        Elements[Key(id)] = new FrameElement3D { Id = id, NodeI = nodeI, NodeJ = nodeJ, MaterialId = materialId, SectionId = sectionId };

    /// <summary>Fixes all six degrees of freedom at a node.</summary>
    public Support3D AddFixedSupport(int nodeId) => Supports[Key(nodeId)] = new Support3D { NodeId = nodeId, Rx = true, Ry = true, Rz = true, Rrx = true, Rry = true, Rrz = true };

    /// <summary>Fixes translations only.</summary>
    public Support3D AddPinnedSupport(int nodeId) => Supports[Key(nodeId)] = new Support3D { NodeId = nodeId, Rx = true, Ry = true, Rz = true };

    public Support3D AddSupport(Support3D support) => Supports[Key(support.NodeId)] = support;

    /// <summary>A force (kN) and moment (kN·m) at a node, in global axes.</summary>
    public void AddNodalLoad(int nodeId, double fx = 0, double fy = 0, double fz = 0, double mx = 0, double my = 0, double mz = 0) =>
        Loads.Add(new NodalLoad3D { NodeId = nodeId, Fx = fx, Fy = fy, Fz = fz, Mx = mx, My = my, Mz = mz });

    /// <summary>A uniform line load (kN/m) along an element, in its local axes.</summary>
    public void AddUniformLoad(int elementId, double qy = 0, double qz = 0, double qx = 0) =>
        Loads.Add(new DistributedLoad3D { ElementId = elementId, QXI = qx, QXJ = qx, QYI = qy, QYJ = qy, QZI = qz, QZJ = qz });

    /// <summary>A point force (kN) on an element at distance <paramref name="a"/> (m) from node I, in local axes.</summary>
    public void AddPointLoad(int elementId, double a, double px = 0, double py = 0, double pz = 0) =>
        Loads.Add(new PointLoad3D { ElementId = elementId, A = a, Px = px, Py = py, Pz = pz });
}

public sealed class Node3D
{
    public int Id { get; set; }
    public double X { get; set; }
    public double Y { get; set; }
    public double Z { get; set; }
}

public sealed class Material
{
    public int Id { get; set; }
    /// <summary>Young's modulus, MPa.</summary>
    public double E { get; set; }
    public double Nu { get; set; }
}

public sealed class Section3D
{
    public int Id { get; set; }
    public string? Name { get; set; }
    public double A { get; set; }
    public double Iy { get; set; }
    public double Iz { get; set; }
    public double J { get; set; }
    public double? Cw { get; set; }
    public double? AsY { get; set; }
    public double? AsZ { get; set; }
}

public sealed class FrameElement3D
{
    public int Id { get; set; }
    /// <summary>"frame" (bending) or "truss" (axial only).</summary>
    public string Type { get; set; } = "frame";
    public int NodeI { get; set; }
    public int NodeJ { get; set; }
    public int MaterialId { get; set; }
    public int SectionId { get; set; }
    public bool ReleaseMyStart { get; set; }
    public bool ReleaseMyEnd { get; set; }
    public bool ReleaseMzStart { get; set; }
    public bool ReleaseMzEnd { get; set; }
    public bool ReleaseTStart { get; set; }
    public bool ReleaseTEnd { get; set; }
    /// <summary>Roll of the local axes about the element, degrees.</summary>
    public double? RollAngle { get; set; }
    /// <summary>The direction of the local y axis (all three, or none for the engine's own choice). Iy resists bending about it.</summary>
    public double? LocalYx { get; set; }
    public double? LocalYy { get; set; }
    public double? LocalYz { get; set; }
}

/// <summary>Nodes that move together in a horizontal plane, as if joined by a stiff slab. They can still move up and down on their own.</summary>
public sealed class FloorConstraint
{
    public string Type => "diaphragm";
    public int MasterNode { get; set; }
    public List<int> SlaveNodes { get; set; } = new();
    public string Plane => "XY";
}

public sealed class AddedMass3D
{
    public List<NodalMass3D> Nodal { get; set; } = new();
}

/// <summary>Mass at a node, tonnes, by the direction it moves in.</summary>
public sealed class NodalMass3D
{
    public int NodeId { get; set; }
    public double MassX { get; set; }
    public double MassY { get; set; }
    public double MassZ { get; set; }
}

public sealed class Support3D
{
    public int NodeId { get; set; }
    public bool Rx { get; set; }
    public bool Ry { get; set; }
    public bool Rz { get; set; }
    public bool Rrx { get; set; }
    public bool Rry { get; set; }
    public bool Rrz { get; set; }
    /// <summary>Spring stiffnesses: kN/m for translations, kN·m/rad for rotations.</summary>
    public double? Kx { get; set; }
    public double? Ky { get; set; }
    public double? Kz { get; set; }
    public double? Krx { get; set; }
    public double? Kry { get; set; }
    public double? Krz { get; set; }
}

/// <summary>A load. The engine's JSON wraps each one as <c>{"type": ..., "data": {...}}</c>.</summary>
[JsonConverter(typeof(Load3DConverter))]
public abstract class Load3D
{
    [JsonIgnore] public abstract string Type { get; }
}

public sealed class NodalLoad3D : Load3D
{
    public override string Type => "nodal";
    public int NodeId { get; set; }
    public double Fx { get; set; }
    public double Fy { get; set; }
    public double Fz { get; set; }
    public double Mx { get; set; }
    public double My { get; set; }
    public double Mz { get; set; }
}

public sealed class DistributedLoad3D : Load3D
{
    public override string Type => "distributed";
    public int ElementId { get; set; }
    [JsonPropertyName("qXI")] public double QXI { get; set; }
    [JsonPropertyName("qXJ")] public double QXJ { get; set; }
    [JsonPropertyName("qYI")] public double QYI { get; set; }
    [JsonPropertyName("qYJ")] public double QYJ { get; set; }
    [JsonPropertyName("qZI")] public double QZI { get; set; }
    [JsonPropertyName("qZJ")] public double QZJ { get; set; }
    /// <summary>Start and end of a partial load, m from node I. Null means the whole element.</summary>
    public double? A { get; set; }
    public double? B { get; set; }
}

public sealed class PointLoad3D : Load3D
{
    public override string Type => "pointOnElement";
    public int ElementId { get; set; }
    public double A { get; set; }
    public double Px { get; set; }
    public double Py { get; set; }
    public double Pz { get; set; }
}

/// <summary>Writes and reads the <c>{"type", "data"}</c> wrapper around each load.</summary>
public sealed class Load3DConverter : JsonConverter<Load3D>
{
    public override void Write(Utf8JsonWriter writer, Load3D value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        writer.WriteString("type", value.Type);
        writer.WritePropertyName("data");
        switch (value)
        {
            case NodalLoad3D n:
                writer.WriteStartObject();
                writer.WriteNumber("nodeId", n.NodeId);
                writer.WriteNumber("fx", n.Fx); writer.WriteNumber("fy", n.Fy); writer.WriteNumber("fz", n.Fz);
                writer.WriteNumber("mx", n.Mx); writer.WriteNumber("my", n.My); writer.WriteNumber("mz", n.Mz);
                writer.WriteEndObject();
                break;
            case DistributedLoad3D d:
                writer.WriteStartObject();
                writer.WriteNumber("elementId", d.ElementId);
                writer.WriteNumber("qXI", d.QXI); writer.WriteNumber("qXJ", d.QXJ);
                writer.WriteNumber("qYI", d.QYI); writer.WriteNumber("qYJ", d.QYJ);
                writer.WriteNumber("qZI", d.QZI); writer.WriteNumber("qZJ", d.QZJ);
                if (d.A is double a) writer.WriteNumber("a", a);
                if (d.B is double b) writer.WriteNumber("b", b);
                writer.WriteEndObject();
                break;
            case PointLoad3D p:
                writer.WriteStartObject();
                writer.WriteNumber("elementId", p.ElementId);
                writer.WriteNumber("a", p.A);
                writer.WriteNumber("px", p.Px); writer.WriteNumber("py", p.Py); writer.WriteNumber("pz", p.Pz);
                writer.WriteEndObject();
                break;
            default:
                throw new JsonException($"Unknown load type {value.GetType().Name}.");
        }
        writer.WriteEndObject();
    }

    public override Load3D Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var doc = JsonDocument.ParseValue(ref reader);
        var root = doc.RootElement;
        var type = root.GetProperty("type").GetString();
        var d = root.GetProperty("data");
        double N(string name) => d.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;
        double? O(string name) => d.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;
        return type switch
        {
            "nodal" => new NodalLoad3D { NodeId = d.GetProperty("nodeId").GetInt32(), Fx = N("fx"), Fy = N("fy"), Fz = N("fz"), Mx = N("mx"), My = N("my"), Mz = N("mz") },
            "distributed" => new DistributedLoad3D { ElementId = d.GetProperty("elementId").GetInt32(), QXI = N("qXI"), QXJ = N("qXJ"), QYI = N("qYI"), QYJ = N("qYJ"), QZI = N("qZI"), QZJ = N("qZJ"), A = O("a"), B = O("b") },
            "pointOnElement" => new PointLoad3D { ElementId = d.GetProperty("elementId").GetInt32(), A = N("a"), Px = N("px"), Py = N("py"), Pz = N("pz") },
            _ => throw new JsonException($"Load type '{type}' has no C# type yet; send the model as raw JSON."),
        };
    }
}

/// <summary>Input to a modal analysis: the model and a density (kg/m³) per material id.</summary>
public sealed class ModalInput3D
{
    public required FrameModel3D Solver { get; set; }
    public Dictionary<string, double> Densities { get; set; } = new();
}
