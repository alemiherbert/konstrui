using System.Text.Json;
using System.Text.Json.Serialization;

namespace Konstrui.Engine.Model;

// Results in metres, kN, kN·m and radians. These types name the parts the add-in needs; anything
// else the engine sends (diagnostics, summaries, timings...) is skipped while reading, which keeps
// big results fast to read. EngineClient.CallAsync returns the full JSON when more is needed.
// (A catch-all [JsonExtensionData] dictionary here made System.Text.Json borrow buffers as large as
// the whole answer for every leftover field.)

public sealed class LinearResults3D
{
    public List<Displacement3D> Displacements { get; set; } = new();
    public List<Reaction3D> Reactions { get; set; } = new();
    public List<ElementForces3D> ElementForces { get; set; } = new();
    /// <summary>The engine's own equilibrium check of this solution.</summary>
    public Equilibrium3D? Equilibrium { get; set; }

    private Dictionary<int, Displacement3D>? _byNode;
    private Dictionary<int, Reaction3D>? _reactionByNode;
    private Dictionary<int, ElementForces3D>? _byElement;

    /// <summary>The displacement of a node (looked up through an index built on first use).</summary>
    public Displacement3D Displacement(int nodeId) => (_byNode ??= Displacements.ToDictionary(d => d.NodeId))[nodeId];
    /// <summary>The reaction at a supported node.</summary>
    public Reaction3D Reaction(int nodeId) => (_reactionByNode ??= Reactions.ToDictionary(r => r.NodeId))[nodeId];
    /// <summary>The end forces of an element.</summary>
    public ElementForces3D Forces(int elementId) => (_byElement ??= ElementForces.ToDictionary(f => f.ElementId))[elementId];
}

public sealed class Equilibrium3D
{
    /// <summary>Out-of-balance force relative to the applied load.</summary>
    public double RelativeResidual { get; set; }
    public bool ResidualOk { get; set; }
    /// <summary>Sum of applied loads: Fx, Fy, Fz, Mx, My, Mz.</summary>
    public double[] AppliedForceSum { get; set; } = Array.Empty<double>();
    /// <summary>Sum of reactions: Fx, Fy, Fz, Mx, My, Mz.</summary>
    public double[] ReactionForceSum { get; set; } = Array.Empty<double>();
}

public sealed class Displacement3D
{
    public int NodeId { get; set; }
    public double Ux { get; set; }
    public double Uy { get; set; }
    public double Uz { get; set; }
    public double Rx { get; set; }
    public double Ry { get; set; }
    public double Rz { get; set; }
}

public sealed class Reaction3D
{
    public int NodeId { get; set; }
    public double Fx { get; set; }
    public double Fy { get; set; }
    public double Fz { get; set; }
    public double Mx { get; set; }
    public double My { get; set; }
    public double Mz { get; set; }
}

/// <summary>End forces of a frame element in its local axes.</summary>
public sealed class ElementForces3D
{
    public int ElementId { get; set; }
    public double Length { get; set; }
    public double NStart { get; set; }
    public double NEnd { get; set; }
    public double VyStart { get; set; }
    public double VyEnd { get; set; }
    public double VzStart { get; set; }
    public double VzEnd { get; set; }
    public double MxStart { get; set; }
    public double MxEnd { get; set; }
    public double MyStart { get; set; }
    public double MyEnd { get; set; }
    public double MzStart { get; set; }
    public double MzEnd { get; set; }
    public bool ReleaseMyStart { get; set; }
    public bool ReleaseMyEnd { get; set; }
    public bool ReleaseMzStart { get; set; }
    public bool ReleaseMzEnd { get; set; }
    public bool ReleaseTStart { get; set; }
    public bool ReleaseTEnd { get; set; }
    /// <summary>Uniform or trapezoidal load intensity at each end, kN/m, local y and z.</summary>
    [JsonPropertyName("qYI")] public double QYI { get; set; }
    [JsonPropertyName("qYJ")] public double QYJ { get; set; }
    [JsonPropertyName("qZI")] public double QZI { get; set; }
    [JsonPropertyName("qZJ")] public double QZJ { get; set; }
    // The per-element load lists the engine also sends are skipped here (read the raw JSON for
    // them): one catch-all dictionary per element made large results several times slower to read.
}

public sealed class BucklingResults3D
{
    public List<BucklingMode3D> Modes { get; set; } = new();
    public int NDof { get; set; }
}

public sealed class BucklingMode3D
{
    /// <summary>Multiplier on the applied loads at which this mode buckles.</summary>
    public double LoadFactor { get; set; }
    public List<Displacement3D> Displacements { get; set; } = new();
}

public sealed class ModalResults3D
{
    public List<Mode3D> Modes { get; set; } = new();
    public int NDof { get; set; }
    /// <summary>Total mass, tonnes.</summary>
    public double TotalMass { get; set; }
    public double CumulativeMassRatioX { get; set; }
    public double CumulativeMassRatioY { get; set; }
    public double CumulativeMassRatioZ { get; set; }
}

public sealed class Mode3D
{
    /// <summary>Hz.</summary>
    public double Frequency { get; set; }
    /// <summary>s.</summary>
    public double Period { get; set; }
    /// <summary>rad/s.</summary>
    public double Omega { get; set; }
    public List<Displacement3D> Displacements { get; set; } = new();
    public double MassRatioX { get; set; }
    public double MassRatioY { get; set; }
    public double MassRatioZ { get; set; }
}

public sealed class PDeltaResults3D
{
    public LinearResults3D Results { get; set; } = new();
    public LinearResults3D LinearResults { get; set; } = new();
    public int Iterations { get; set; }
    public bool Converged { get; set; }
    public bool IsStable { get; set; }
    /// <summary>Amplification of the linear results; null when the engine reports it as unbounded.</summary>
    [JsonPropertyName("b2Factor")] public double? B2Factor { get; set; }
}
