using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using Konstrui.Analysis;
using Konstrui.Scene;

namespace Konstrui.Revit.Window;

/// <summary>
/// The sections a member could have: the types of beams or columns that are loaded in the file, and every size in the
/// catalogues of their families in Revit's library, each with the utilisation it would give by the forces of the last
/// analysis. And giving a member one of them, as a change of type like any other in Revit.
/// </summary>
internal sealed class Sections
{
    /// <summary>The families of Revit's library that have a catalogue, by name. Looked for once, in the background.</summary>
    private static Task<IReadOnlyDictionary<string, string>>? _library;

    // Reading a family's sizes takes a moment: once for each type, until the file changes.
    private readonly Dictionary<ElementId, FrameSection> _known = new();
    /// <summary>Sizes that are not loaded, by the number they are offered under: below zero, as no type of Revit's is.</summary>
    private readonly Dictionary<long, (string Family, string Name)> _toLoad = new();
    private readonly Dictionary<(string, string), long> _numbers = new();

    /// <summary>A type may have been changed or loaded.</summary>
    public void Forget() => _known.Clear();

    /// <summary>The type a member has: the analytical one's, which is what is analysed, else the real one's.</summary>
    private static ElementId TypeOf(Document doc, FrameMember m)
    {
        if (doc.GetElement(new ElementId(m.Element)) is AnalyticalMember { SectionTypeId: { } id } && id != ElementId.InvalidElementId) return id;
        return m.Physical != 0 && doc.GetElement(new ElementId(m.Physical)) is { } real ? real.GetTypeId() : ElementId.InvalidElementId;
    }

    /// <param name="again">Told, on some other thread, when there may be more to offer: Revit's library has been looked through.</param>
    public (long Now, SectionChoice[] Choices) For(Document doc, FrameInput frame, FrameReport report, int member, Action again)
    {
        var (m, checks) = (frame.Members[member], report.Members[member]);
        var now = TypeOf(doc, m);
        if (doc.GetElement(now) is not FamilySymbol type || type.Category == null) return (now.Value, Array.Empty<SectionChoice>());
        var (had, material) = (frame.Sections[m.Section], frame.Materials[m.Material]);
        var choices = new List<SectionChoice>();
        foreach (var t in new FilteredElementCollector(doc).OfCategoryId(type.Category.Id).OfClass(typeof(FamilySymbol)).Cast<FamilySymbol>())
        {
            if (!_known.TryGetValue(t.Id, out var s)) _known[t.Id] = s = FrameExport.Known(t) ?? new(t.Name, SectionShape.Other, 0, 0, 0, 0, 0);
            // The same shape: a tube in place of an I section is a change of the connections too, and is made in Revit.
            if (t.Id != now && (s.Shape != had.Shape || SectionValues.Of(s) is null)) continue;
            var use = t.Id == now ? new Use(checks.Use, checks.Check) : SectionTrial.Of(checks, had, s, material);
            choices.Add(new(t.Id.Value, t.Name, (SectionValues.Of(t.Id == now ? had : s)?.Area ?? 0) * material.Density, use?.Part, use?.Check ?? ""));
        }

        // The other sizes of the families that are loaded.
        if (_library is not { IsCompleted: true })
        {
            var app = doc.Application;
            var folders = app.GetLibraryPaths().Values.Append(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Autodesk", $"RVT {app.VersionNumber}", "Libraries")).ToArray();
            _library ??= Task.Run(() => Catalogue.Find(folders));
            _library.ContinueWith(_ => again(), TaskScheduler.Default);
        }
        else if (_library.IsCompletedSuccessfully)
            foreach (var family in new FilteredElementCollector(doc).OfCategoryId(type.Category.Id).OfClass(typeof(FamilySymbol)).Cast<FamilySymbol>().GroupBy(t => t.FamilyName))
            {
                var loaded = family.Select(t => _known[t.Id]).ToArray();
                if (!loaded.Any(s => s.Shape == had.Shape) || !_library.Result.TryGetValue(family.Key, out var file)) continue;
                foreach (var s in Catalogue.Read(ReadText(Path.ChangeExtension(file, ".txt")), loaded))
                {
                    if (s.Shape != had.Shape || SectionValues.Of(s) is not { } v || loaded.Any(l => string.Equals(l.Name, s.Name, StringComparison.OrdinalIgnoreCase) || Same(l, s))) continue;
                    if (!_numbers.TryGetValue((file, s.Name), out var number)) { _numbers[(file, s.Name)] = number = -1000 - _numbers.Count; _toLoad[number] = (file, s.Name); }
                    var use = SectionTrial.Of(checks, had, s, material);
                    choices.Add(new(number, s.Name, v.Area * material.Density, use?.Part, use?.Check ?? ""));
                }
            }
        return (now.Value, choices.OrderBy(c => c.KgPerM).ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToArray());
    }

    private static bool Same(FrameSection a, FrameSection b) => Math.Abs(a.Depth - b.Depth) + Math.Abs(a.Width - b.Width) + Math.Abs(a.Web - b.Web) + Math.Abs(a.Flange - b.Flange) < 0.0001;

    private static string ReadText(string file)
    {
        try { return File.ReadAllText(file); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ViewerLog.Write($"reading {file}: {ex.Message}"); return ""; }
    }

    /// <summary>What is in the file stays as it is: only the size that lacks is taken from the library.</summary>
    private sealed class KeepOurs : IFamilyLoadOptions
    {
        public bool OnFamilyFound(bool familyInUse, out bool overwriteParameterValues) { overwriteParameterValues = false; return true; }
        public bool OnSharedFamilyFound(Family sharedFamily, bool familyInUse, out FamilySource source, out bool overwriteParameterValues) { (source, overwriteParameterValues) = (FamilySource.Project, false); return true; }
    }

    /// <summary>A type of the file, or one loaded for it from the library. Inside a transaction.</summary>
    private FamilySymbol TypeFor(Document doc, long type)
    {
        if (!_toLoad.TryGetValue(type, out var size)) return doc.GetElement(new ElementId(type)) as FamilySymbol ?? throw new InvalidOperationException("That section is no longer in the project. Pick another.");
        FamilySymbol? There() => new FilteredElementCollector(doc).OfClass(typeof(FamilySymbol)).Cast<FamilySymbol>().FirstOrDefault(t => t.Name == size.Name && t.FamilyName == Path.GetFileNameWithoutExtension(size.Family));
        if (There() is { } already) return already;
        doc.LoadFamilySymbol(size.Family, size.Name, new KeepOurs(), out var made);
        return made ?? There() ?? throw new InvalidOperationException($"Revit could not load {size.Name} from its library.");
    }

    /// <summary>Gives a member another type, or it and every one of its kind that has its section, the real one and the analytical one, in one step to undo. Returns what to say.</summary>
    public string Apply(Document doc, FrameInput frame, int member, long type, bool all)
    {
        var m = frame.Members[member];
        var which = all ? Enumerable.Range(0, frame.Members.Count).Where(i => frame.Members[i].Section == m.Section && frame.Members[i].Role == m.Role) : new[] { member };
        using var t = new Transaction(doc, "Konstrui: change section");
        t.Start();
        var symbol = TypeFor(doc, type);
        if (!symbol.IsActive) symbol.Activate();
        var (changed, left) = (new HashSet<long>(), new List<string>());
        foreach (var one in which.Select(i => frame.Members[i]).DistinctBy(x => x.Element)) // a curved one is several in the frame
        {
            try
            {
                if (one.Physical != 0 && doc.GetElement(new ElementId(one.Physical)) is { } real && real.GetTypeId() != symbol.Id) real.ChangeTypeId(symbol.Id);
                if (doc.GetElement(new ElementId(one.Element)) is AnalyticalMember a && a.SectionTypeId != symbol.Id) a.SectionTypeId = symbol.Id;
                changed.Add(one.Element);
            }
            catch (Autodesk.Revit.Exceptions.ApplicationException ex) { left.Add(one.Name); ViewerLog.Write($"changing {one.Name} to {symbol.Name}: {ex.Message}"); }
        }
        if (changed.Count == 0) { t.RollBack(); throw new InvalidOperationException($"Revit did not let {m.Name} be changed, as when it is in a group or a colleague has it."); }
        if (t.Commit() != TransactionStatus.Committed) throw new InvalidOperationException("Revit did not take the change.");
        return $"{(changed.Count == 1 ? m.Name : $"{changed.Count} members")} changed to {symbol.Name}. Run the analysis again to confirm."
            + (left.Count > 0 ? $" Revit did not let {left.Count} be changed: {string.Join(", ", left.Take(5))}{(left.Count > 5 ? "\u2026" : "")}." : "");
    }
}
