using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Konstrui.Display;

namespace Konstrui.Scene;

/// <summary>What Revit's side tells the 3D window, which is a program of its own.</summary>
public enum ToViewer : byte
{
    /// <summary>Sit inside a window of Revit's (its handle).</summary>
    Inside = 1,
    /// <summary>Be a separate window.</summary>
    Separate,
    /// <summary>The window it sits in changed size (width, height).</summary>
    Fill,
    /// <summary>Another tab covers it (true), or no longer does.</summary>
    Hidden,
    /// <summary>Come to the front (separate window).</summary>
    Front,
    /// <summary>A line of text to show.</summary>
    Message,
    /// <summary>The model could not be read, and why.</summary>
    Failed,
    /// <summary>A model to show (<see cref="ViewerModel"/>).</summary>
    Model,
    /// <summary>Are you still answering? (a number to send back)</summary>
    Ping,
    /// <summary>The structure as it is in Revit now, to work out (<see cref="FrameInput"/>).</summary>
    Frame,
    Close,
    /// <summary>The Revit file changed since the frame was read.</summary>
    Stale,
    /// <summary>Tests only (<see cref="ViewerWire.TestHooksVariable"/>): a command, answered with <see cref="FromViewer.TestReply"/>.</summary>
    Test = 200,
}

/// <summary>What the 3D window tells Revit's side.</summary>
public enum FromViewer : byte
{
    /// <summary>Started (the version of this protocol).</summary>
    Ready = 1,
    /// <summary>The graphics card it draws with.</summary>
    Card,
    /// <summary>It has left the window of Revit's it sat in.</summary>
    Left,
    /// <summary>It could not sit inside Revit's window, and why.</summary>
    NotInside,
    /// <summary>The user wants it as a tab instead of a window, or the other way round.</summary>
    SwitchPlace,
    /// <summary>The user wants the model read again.</summary>
    Reload,
    /// <summary>The user wants the guide.</summary>
    Help,
    /// <summary>Doing something long (true): do not take silence for a freeze. False when done.</summary>
    Busy,
    /// <summary>The answer to <see cref="ToViewer.Ping"/>, from the thread that draws.</summary>
    Pong,
    /// <summary>A key pressed in it, named as Revit names keys ("W", "Ctrl+Shift+Tab"): it may be part of a shortcut.</summary>
    Key,
    /// <summary>The user wants the frame worked out: send it as it is now (<see cref="ToViewer.Frame"/>).</summary>
    Analyse,
    /// <summary>Draw these loads and combinations in the Revit file (<see cref="FrameLoadings"/>), then send the frame again.</summary>
    DrawLoads,
    /// <summary>Elements the user picked, to select in Revit too: their numbers, with commas between.</summary>
    Select,
    /// <summary>Open one of Revit's own dialogs or tools: "Loads", "LoadCombinations" or "BoundaryConditions".</summary>
    Open,
    TestReply = 200,
}

/// <summary>
/// How Revit's own view looks at the model, so the window can open looking the same way. Angles in
/// radians: yaw 0 looks to project north and grows clockwise, pitch is how far down it looks, and true
/// north lies this far clockwise from project north.
/// </summary>
public sealed record ViewerView(double Yaw, double Pitch, bool Parallel, double TrueNorth);

/// <summary>A view of the Revit file that the window can be turned to, listed under its kind ("Elevations").</summary>
public readonly record struct NamedView(string Group, string Name, double Yaw, double Pitch);

/// <summary>What one read of the Revit model gave.</summary>
public sealed record ViewerModel(string Title, TimeSpan Took, string Notes, SceneModel Scene, DisplayMesh Analytical, ViewerView? View = null)
{
    /// <summary>The Revit file's name.</summary>
    public string File { get; init; } = "";

    public IReadOnlyList<NamedView> Views { get; init; } = Array.Empty<NamedView>();

    /// <summary>
    /// How far the levels and grids that show in Revit's view reach, in metres from the scene's origin. They
    /// are not drawn, but Revit counts them when it centres a view and shows all of it.
    /// </summary>
    public SceneBounds Around { get; init; } = SceneBounds.Empty;
}

/// <summary>How the window should look to match Revit: the views' background and the light or dark theme.</summary>
public sealed record ViewerLook(byte R, byte G, byte B, bool Dark)
{
    public static readonly ViewerLook Default = new(255, 255, 255, false);

    /// <summary>As one word for a command line; <see cref="Parse"/> reads it back.</summary>
    public string ToArgument() => string.Create(CultureInfo.InvariantCulture, $"{R},{G},{B},{(Dark ? "dark" : "light")}");

    public static ViewerLook Parse(string? text)
    {
        var p = (text ?? "").Split(',');
        return p.Length == 4 && byte.TryParse(p[0], out var r) && byte.TryParse(p[1], out var g) && byte.TryParse(p[2], out var b)
            ? new ViewerLook(r, g, b, p[3] == "dark") : Default;
    }
}

/// <summary>
/// The bytes between Revit's side and the 3D window. Both ends come from the same build, so the
/// format is plain: a byte for the kind of message, then its fields; models as raw arrays, which
/// go straight between the pipe and memory (a 5-million-triangle building takes about 0.1 s).
/// Bad lengths are refused, so a broken stream ends in an exception and not in a huge allocation.
/// </summary>
public static class ViewerWire
{
    public const int Version = 3;

    /// <summary>With this set to 1, tests can make the window crash, freeze and report on itself.</summary>
    public const string TestHooksVariable = "KONSTRUI_VIEWER_TEST_HOOKS";

    private const int Chunk = 1 << 20; // elements per write, so no single write is over 2 GB
    private const int MaxText = 1 << 20;

    public static void WriteModel(Stream s, ViewerModel m)
    {
        WriteText(s, m.Title);
        WriteLong(s, m.Took.Ticks);
        WriteText(s, m.Notes);
        WriteArray(s, m.View is { } v ? new[] { v.Yaw, v.Pitch, v.Parallel ? 1 : 0, v.TrueNorth } : Array.Empty<double>());
        WriteText(s, m.File);
        WriteLong(s, m.Views.Count);
        foreach (var n in m.Views)
        {
            WriteText(s, n.Group);
            WriteText(s, n.Name);
            WriteArray(s, new[] { n.Yaw, n.Pitch });
        }
        var (min, max) = m.Around;
        WriteArray(s, m.Around.IsEmpty ? Array.Empty<float>() : new[] { min.X, min.Y, min.Z, max.X, max.Y, max.Z });

        var scene = m.Scene;
        WriteArray(s, new[] { scene.Origin.X, scene.Origin.Y, scene.Origin.Z });
        var st = scene.Stats;
        WriteArray(s, new[] { st.Elements, st.TrianglesIn, st.TrianglesKept, st.TrianglesDropped, st.InstancesSkipped, st.DefinitionsBaked, st.Truncated ? 1L : 0L, st.BuildTime.Ticks });
        WriteBatch(s, scene.Static);
        WriteLong(s, scene.Definitions.Count);
        foreach (var d in scene.Definitions)
        {
            WriteText(s, d.Key);
            WriteBatch(s, d.Batch);
            WriteArray(s, d.Instances);
        }

        var a = m.Analytical;
        WriteArray(s, a.NodeIds);
        WriteArray(s, a.Positions);
        WriteArray(s, a.Triangles);
        WriteArray(s, a.Edges);
        WriteArray(s, a.Members);
        WriteArray(s, a.TriangleElement);
        WriteLong(s, a.NotDrawn.Count);
        foreach (var n in a.NotDrawn) WriteText(s, n);
    }

    public static void WriteFrame(Stream s, FrameInput f)
    {
        WriteLong(s, f.Sections.Count);
        foreach (var x in f.Sections)
        {
            WriteText(s, x.Name);
            WriteArray(s, new[] { (double)x.Shape, x.Depth, x.Width, x.Web, x.Flange, x.Radius, x.Area, x.Strong, x.Weak, x.Torsion });
        }
        WriteLong(s, f.Materials.Count);
        foreach (var x in f.Materials)
        {
            WriteText(s, x.Name);
            WriteArray(s, new[] { x.Steel ? 1.0 : 0, x.E, x.Poisson, x.Density, x.Yield, x.Concrete ? 1 : 0, x.Cylinder });
        }
        WriteLong(s, f.Members.Count);
        foreach (var x in f.Members)
        {
            WriteText(s, x.Name);
            WriteArray(s, new[] { x.Element, (long)x.Role, x.Section, x.Material, (long)x.StartFree, (long)x.EndFree, x.Physical });
            WriteArray(s, new[] { x.Start, x.End, x.Web });
        }
        WriteLong(s, f.Floors.Count);
        foreach (var x in f.Floors)
        {
            WriteText(s, x.Name);
            WriteLong(s, x.Element);
            WriteArray(s, new[] { x.Weight, x.Span.X, x.Span.Y, x.Span.Z, x.TwoWay ? 1 : 0, x.Stiffens ? 1 : 0 });
            WriteLong(s, x.Loops.Count);
            foreach (var l in x.Loops) WriteArray(s, l);
        }
        WriteLong(s, f.Supports.Count);
        foreach (var x in f.Supports)
        {
            WriteArray(s, new[] { x.At });
            WriteLong(s, (long)x.Held);
        }
        WriteLong(s, f.Notes.Count);
        foreach (var x in f.Notes) WriteText(s, x);
        WriteLong(s, f.Problems.Count);
        foreach (var x in f.Problems) WriteText(s, x);
        WriteLoading(s, new FrameLoadings(f.Cases, f.Loads, f.Combinations));
        var set = f.Settings;
        WriteArray(s, new[] { set.JoinWithin, set.RigidFloors ? 1 : 0, set.SecondOrder ? 1 : 0, set.Imperfection, set.Iterations, set.Tolerance, set.Modes, set.LiveInMass, set.LiveDeflection, set.TotalDeflection, set.DriftLimit, set.SlabRestrains ? 1 : 0, set.ConcreteStiffness });
    }

    /// <summary>Load cases, loads and combinations: part of a frame, and what the window asks Revit to draw.</summary>
    public static void WriteLoading(Stream s, FrameLoadings l)
    {
        WriteLong(s, l.Cases.Count);
        foreach (var x in l.Cases)
        {
            WriteText(s, x.Name);
            WriteArray(s, new[] { x.Element, (long)x.Nature });
        }
        WriteLong(s, l.Loads.Count);
        foreach (var x in l.Loads)
        {
            WriteArray(s, new[] { x.Element, x.Case, (long)x.Kind, x.Projected ? 1 : 0, x.Host });
            WriteLong(s, x.Where.Count);
            foreach (var w in x.Where) WriteArray(s, w);
            WriteArray(s, x.Force);
            WriteArray(s, x.Moment);
        }
        WriteLong(s, l.Combinations.Count);
        foreach (var x in l.Combinations)
        {
            WriteText(s, x.Name);
            WriteArray(s, new[] { x.Element, (long)x.State });
            WriteArray(s, x.Parts.Select(p => (long)p.Case).ToArray());
            WriteArray(s, x.Parts.Select(p => p.Factor).ToArray());
        }
    }

    public static FrameLoadings ReadLoading(Stream s)
    {
        var cases = Many(s, () => { var name = ReadText(s); var v = ReadArray<long>(s, exactly: 2); return new FrameCase(v[0], name, Known<LoadNature>(v[1])); });
        int Case(long v) => v >= 0 && v < cases.Count ? (int)v : throw new InvalidDataException("A load of no known case.");
        var loads = Many(s, () =>
        {
            var v = ReadArray<long>(s, exactly: 5);
            var (kind, where) = (Known<LoadKind>(v[2]), Many(s, () => Points(s)));
            var (force, moment) = (Points(s), Points(s));
            var whole = kind switch
            {
                LoadKind.Point => where.Count == 1 && where[0].Length == 1 && force.Length == 1 && moment.Length <= 1,
                LoadKind.Line => where.Count == 1 && where[0].Length == 2 && force.Length == 2 && moment.Length is 0 or 2,
                _ => where.Count > 0 && where.All(w => w.Length > 2) && force.Length == 1 && moment.Length == 0,
            };
            return whole ? new FrameLoad(v[0], Case(v[1]), kind, where, force, moment, v[3] != 0, v[4]) : throw new InvalidDataException("A load that is not whole.");
        });
        var combinations = Many(s, () =>
        {
            var name = ReadText(s);
            var v = ReadArray<long>(s, exactly: 2);
            var of = ReadArray<long>(s);
            var factors = Numbers(s, of.Length);
            return new FrameCombination(v[0], name, Known<LimitState>(v[1]), of.Select((c, i) => new CasePart(Case(c), factors[i])).ToArray());
        });
        return new FrameLoadings(cases, loads, combinations);
    }

    // Lists grow as their items arrive, so a wrong count cannot claim memory for what never comes.
    private static List<T> Many<T>(Stream s, Func<T> one)
    {
        var list = new List<T>();
        for (var left = ReadCount(s); left > 0; left--) list.Add(one());
        return list;
    }

    private static T Known<T>(double v) where T : struct, Enum =>
        v is >= 0 and < 256 && Enum.IsDefined((T)Enum.ToObject(typeof(T), (byte)v)) ? (T)Enum.ToObject(typeof(T), (byte)v) : throw new InvalidDataException($"{v} is no {typeof(T).Name}.");

    private static double[] Numbers(Stream s, int n) => ReadArray<double>(s, exactly: n) is var a && a.All(double.IsFinite) ? a : throw new InvalidDataException("A size that is no number.");

    private static Point3[] Points(Stream s, int exactly = -1) => ReadArray<Point3>(s, exactly) is var a && a.All(p => p.IsFinite) ? a : throw new InvalidDataException("A point that is nowhere.");

    public static FrameInput ReadFrame(Stream s)
    {
        List<T> Many<T>(Func<T> one) => ViewerWire.Many(s, one);
        double[] Numbers(int n) => ViewerWire.Numbers(s, n);
        Point3[] Points(int exactly = -1) => ViewerWire.Points(s, exactly);
        static Directions Free(long v) => v is >= 0 and <= (long)Directions.All ? (Directions)v : throw new InvalidDataException($"{v} are no directions.");

        var sections = Many(() => { var name = ReadText(s); var v = Numbers(10); return new FrameSection(name, Known<SectionShape>(v[0]), v[1], v[2], v[3], v[4], v[5], v[6], v[7], v[8], v[9]); });
        var materials = Many(() => { var name = ReadText(s); var v = Numbers(7); return new FrameMaterial(name, v[0] != 0, v[1], v[2], v[3], v[4]) { Concrete = v[5] != 0, Cylinder = v[6] }; });
        var members = Many(() =>
        {
            var name = ReadText(s);
            var v = ReadArray<long>(s, exactly: 7);
            var p = Points(3);
            if (v[2] < 0 || v[2] >= sections.Count || v[3] < 0 || v[3] >= materials.Count) throw new InvalidDataException("A member of no known section or material.");
            return new FrameMember(v[0], name, Known<MemberRole>(v[1]), (int)v[2], (int)v[3], p[0], p[1], p[2], Free(v[4]), Free(v[5]), v[6]);
        });
        var floors = Many(() => { var name = ReadText(s); var id = ReadLong(s); var v = Numbers(6); return new FrameFloor(id, name, Many(() => Points()), v[0], new(v[1], v[2], v[3])) { TwoWay = v[4] != 0, Stiffens = v[5] != 0 }; });
        var supports = Many(() => { var at = Points(1)[0]; return new FrameSupport(at, Free(ReadLong(s))); });
        List<string> notes = Many(() => ReadText(s)), problems = Many(() => ReadText(s));
        var loading = ReadLoading(s);
        var set = Numbers(13);
        var settings = new AnalysisSettings { JoinWithin = set[0], RigidFloors = set[1] != 0, SecondOrder = set[2] != 0, Imperfection = set[3], Iterations = (int)Math.Clamp(set[4], 0, 1e6), Tolerance = set[5], Modes = (int)Math.Clamp(set[6], 0, 1e6), LiveInMass = set[7], LiveDeflection = set[8], TotalDeflection = set[9], DriftLimit = set[10], SlabRestrains = set[11] != 0, ConcreteStiffness = set[12] };
        if (!settings.IsSound) throw new InvalidDataException("Settings that make no sense.");
        return new FrameInput(members, sections, materials, floors, supports, notes)
        {
            Cases = loading.Cases, Loads = loading.Loads, Combinations = loading.Combinations, Problems = problems,
            Settings = settings,
        };
    }

    public static void WriteReport(Stream s, FrameReport r)
    {
        WriteText(s, r.Headline);
        WriteText(s, r.Acts);
        WriteLong(s, (long)r.State);
        WriteArray(s, new[] { r.Seconds });
        foreach (var list in new[] { r.Facts, r.Problems, r.Notes, r.Lacks })
        {
            WriteLong(s, list.Count);
            foreach (var x in list) WriteText(s, x);
        }
        WriteLong(s, r.Members.Count);
        foreach (var m in r.Members)
        {
            WriteArray(s, new[] { m.Use });
            foreach (var x in new[] { m.Check, m.Forces, m.Combination, m.NotChecked }) WriteText(s, x);
            WriteLong(s, m.Checks.Count);
            foreach (var c in m.Checks)
            {
                foreach (var x in new[] { c.Name, c.Clause, c.Unit, c.Combination }) WriteText(s, x);
                WriteArray(s, new[] { c.Demand, c.Capacity, c.Part, c.Of.Compression, c.Of.Tension, c.Of.Shear, c.Of.My, c.Of.Mz, c.Of.MyStart, c.Of.MyEnd, c.Of.Strong, c.Of.Weak });
            }
        }
        WriteLong(s, r.Forces.Count);
        foreach (var f in r.Forces)
        {
            WriteText(s, f.Name);
            WriteArray(s, new[] { f.Element, f.WithOwnWeight ? 1L : 0L, (long)f.Kind });
            WriteArray(s, f.Reactions);
            WriteArray(s, f.Drift);
            WriteArray(s, f.Along.Select(a => a.Length).ToArray());
            WriteArray(s, f.Along.SelectMany(a => a).ToArray());
        }
        WriteText(s, r.Engine);
        WriteLong(s, r.Supports.Count);
        foreach (var p in r.Supports) { WriteText(s, p.Name); WriteArray(s, new[] { p.At.X, p.At.Y, p.At.Z, p.Most, p.Least }); }
        WriteArray(s, r.Storeys.ToArray());
    }

    public static FrameReport ReadReport(Stream s)
    {
        string headline = ReadText(s), acts = ReadText(s);
        var state = Known<ReportState>(ReadLong(s));
        var seconds = Numbers(s, 1)[0];
        List<string> Words() => Many(s, () => ReadText(s));
        List<string> facts = Words(), problems = Words(), notes = Words(), lacks = Words();
        var members = Many(s, () => { var use = ReadArray<double>(s, exactly: 1)[0]; return new MemberReport(use, ReadText(s), ReadText(s), ReadText(s), ReadText(s)) { Checks = Many(s, Check) }; });
        CheckReport Check()
        {
            string name = ReadText(s), clause = ReadText(s), unit = ReadText(s), under = ReadText(s);
            var v = Numbers(s, 12);
            return new(name, clause, v[0], v[1], unit, v[2], under, new(v[3], v[4], v[5], v[6], v[7], v[8], v[9], v[10], v[11]));
        }
        var forces = Many(s, () =>
        {
            var name = ReadText(s);
            var v = ReadArray<long>(s, exactly: 3);
            float[] reactions = ReadArray<float>(s), drift = ReadArray<float>(s);
            if (reactions.Length % 6 != 0 || drift.Length % 2 != 0 || !reactions.All(float.IsFinite) || !drift.All(float.IsFinite)) throw new InvalidDataException("Reactions or drifts that are not whole.");
            var lengths = ReadArray<int>(s, exactly: members.Count);
            var all = ReadArray<float>(s);
            var along = new float[lengths.Length][];
            var at = 0;
            for (var i = 0; i < lengths.Length; i++)
            {
                var n = lengths[i];
                if (n < 0 || n % ForcesUnder.Numbers != 0 || n > all.Length - at) throw new InvalidDataException("Forces that are not whole.");
                along[i] = n == 0 ? Array.Empty<float>() : all[at..(at + n)];
                at += n;
            }
            return at == all.Length && all.All(float.IsFinite) ? new ForcesUnder(v[0], name, v[1] != 0, along) { Kind = Known<UnderKind>(v[2]), Reactions = reactions, Drift = drift } : throw new InvalidDataException("Forces that are not whole.");
        });
        var engine = ReadText(s);
        var supports = Many(s, () => { var name = ReadText(s); var v = Numbers(s, 5); return new SupportReport(new(v[0], v[1], v[2]), name, v[3], v[4]); });
        return new FrameReport(headline, state, seconds, acts, facts, problems, notes, lacks, members, forces) { Engine = engine, Supports = supports, Storeys = ReadArray<double>(s) };
    }

    public static ViewerModel ReadModel(Stream s)
    {
        var title = ReadText(s);
        var took = TimeSpan.FromTicks(ReadLong(s));
        var notes = ReadText(s);
        var look = ReadArray<double>(s, atMost: 4);
        var view = look.Length == 4 && look.All(double.IsFinite) ? new ViewerView(look[0], look[1], look[2] != 0, look[3]) : null;
        var file = ReadText(s);
        var views = new List<NamedView>();
        for (var left = ReadCount(s); left > 0; left--)
        {
            string group = ReadText(s), name = ReadText(s);
            var along = ReadArray<double>(s, exactly: 2);
            if (along.All(double.IsFinite)) views.Add(new NamedView(group, name, along[0], along[1]));
        }
        var reach = ReadArray<float>(s, atMost: 6);
        var around = reach.Length == 6 && reach.All(float.IsFinite) ? new SceneBounds(new(reach[0], reach[1], reach[2]), new(reach[3], reach[4], reach[5])) : SceneBounds.Empty;

        var o = ReadArray<double>(s, exactly: 3);
        var st = ReadArray<long>(s, exactly: 8);
        var stats = new SceneStats
        {
            Elements = (int)st[0], TrianglesIn = st[1], TrianglesKept = st[2], TrianglesDropped = st[3],
            InstancesSkipped = (int)st[4], DefinitionsBaked = (int)st[5], Truncated = st[6] != 0, BuildTime = TimeSpan.FromTicks(st[7]),
        };
        var statics = ReadBatch(s);
        var definitions = new SceneDefinition[ReadCount(s)];
        for (var i = 0; i < definitions.Length; i++) definitions[i] = new SceneDefinition(ReadText(s), ReadBatch(s), ReadArray<SceneInstance>(s));
        var scene = new SceneModel(new SceneOrigin(o[0], o[1], o[2]), statics, definitions, stats);

        var ids = ReadArray<int>(s);
        var positions = ReadArray<float>(s, exactly: checked(3 * ids.Length));
        var triangles = ReadArray<int>(s);
        var edges = ReadArray<int>(s);
        var members = ReadArray<int>(s);
        var elements = ReadArray<int>(s);
        var notDrawn = new string[ReadCount(s)];
        for (var i = 0; i < notDrawn.Length; i++) notDrawn[i] = ReadText(s);
        return new ViewerModel(title, took, notes, scene, new DisplayMesh(ids, positions, triangles, edges, members, elements, notDrawn), view) { File = file, Views = views, Around = around };
    }

    public static void WriteText(Stream s, string text)
    {
        var b = Encoding.UTF8.GetBytes(text.Length > MaxText / 4 ? text[..(MaxText / 4)] : text);
        WriteLong(s, b.Length);
        s.Write(b);
    }

    public static string ReadText(Stream s)
    {
        var n = ReadLong(s);
        if (n is < 0 or > MaxText) throw new InvalidDataException($"A text of {n} bytes.");
        var b = new byte[n];
        s.ReadExactly(b);
        return Encoding.UTF8.GetString(b);
    }

    public static void WriteLong(Stream s, long v)
    {
        Span<byte> b = stackalloc byte[8];
        BinaryPrimitives.WriteInt64LittleEndian(b, v);
        s.Write(b);
    }

    public static long ReadLong(Stream s)
    {
        Span<byte> b = stackalloc byte[8];
        s.ReadExactly(b);
        return BinaryPrimitives.ReadInt64LittleEndian(b);
    }

    private static int ReadCount(Stream s)
    {
        var n = ReadLong(s);
        return n is >= 0 and <= 10_000_000 ? (int)n : throw new InvalidDataException($"A list of {n}.");
    }

    private static void WriteBatch(Stream s, SceneBatch b)
    {
        WriteArray(s, b.Vertices);
        WriteArray(s, b.Opaque);
        WriteArray(s, b.Transparent);
        WriteArray(s, b.Elements);
    }

    private static SceneBatch ReadBatch(Stream s) => new(ReadArray<BuildingVertex>(s), ReadArray<uint>(s), ReadArray<uint>(s), ReadArray<ElementSpan>(s));

    private static void WriteArray<T>(Stream s, T[] a) where T : unmanaged
    {
        // The size of one element too: both ends must agree on it.
        WriteLong(s, ((long)Unsafe.SizeOf<T>() << 32) | (uint)a.Length);
        for (var at = 0; at < a.Length; at += Chunk) s.Write(MemoryMarshal.AsBytes(a.AsSpan(at, Math.Min(Chunk, a.Length - at))));
    }

    private static T[] ReadArray<T>(Stream s, int exactly = -1, long atMost = int.MaxValue) where T : unmanaged
    {
        var head = ReadLong(s);
        var n = head & 0xFFFFFFFF;
        if (head >> 32 != Unsafe.SizeOf<T>() || n > Math.Min(Array.MaxLength, atMost) || (exactly >= 0 && n != exactly))
            throw new InvalidDataException($"An array of {n} elements of {head >> 32} bytes where {(exactly >= 0 ? exactly + " " : "")}{typeof(T).Name} was expected.");
        if (n == 0) return Array.Empty<T>();
        // Grown as the data arrives, so a wrong length cannot claim gigabytes before any data comes.
        var a = GC.AllocateUninitializedArray<T>((int)Math.Min(n, (64 << 20) / Unsafe.SizeOf<T>()));
        for (var at = 0; at < n;)
        {
            if (at == a.Length) Array.Resize(ref a, (int)Math.Min(n, 2L * a.Length));
            var take = Math.Min(Chunk, a.Length - at);
            s.ReadExactly(MemoryMarshal.AsBytes(a.AsSpan(at, take)));
            at += take;
        }
        return a;
    }
}

/// <summary>A small log both sides write to, for finding out later why the window stopped: %LOCALAPPDATA%\Konstrui\3d-window.log.</summary>
public static class ViewerLog
{
    private const long StartOverAbove = 256 << 10;
    private static readonly object Gate = new();

    /// <summary>Konstrui's folder for small files: %LOCALAPPDATA%\Konstrui, or KONSTRUI_DATA when set (tests, so they leave the user's alone).</summary>
    public static string Folder => Environment.GetEnvironmentVariable("KONSTRUI_DATA") is { Length: > 0 } given
        ? given : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Konstrui");

    public static string FilePath => Path.Combine(Folder, "3d-window.log");

    /// <summary>Adds a line. Never throws: a log must not be what goes wrong.</summary>
    public static void Write(string text)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                var old = new FileInfo(FilePath);
                var mode = old.Exists && old.Length > StartOverAbove ? FileMode.Create : FileMode.Append;
                using var w = new StreamWriter(new FileStream(FilePath, mode, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete));
                w.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {Environment.ProcessId}  {text}"));
            }
        }
        catch (Exception) { /* a full disk or a locked file: go without */ }
    }
}
