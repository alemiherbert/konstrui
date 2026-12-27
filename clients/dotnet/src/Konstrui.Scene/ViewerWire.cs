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
    Close,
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
    public const int Version = 2;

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
