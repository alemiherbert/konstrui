using System.Globalization;
using System.Text;
using Konstrui.Scene;

namespace Konstrui.Revit.Window;

/// <summary>
/// The type catalogues that lie beside Revit's families in its library: a text file with a line for each size. With them
/// every size can be tried, not only the ones that are loaded. Knows nothing of Revit's own types.
/// </summary>
internal static class Catalogue
{
    private static readonly Dictionary<string, double> Units = new(StringComparer.OrdinalIgnoreCase) { ["millimeters"] = 0.001, ["centimeters"] = 0.01, ["meters"] = 1, ["inches"] = 0.0254, ["feet"] = 0.3048 };

    /// <summary>
    /// The sections in a catalogue. What each column holds differs from family to family and is not said, so it is found out from
    /// a section that is loaded: the column that has its depth for it has everybody's. Empty when none that is loaded is in it.
    /// </summary>
    public static IReadOnlyList<FrameSection> Read(string text, IEnumerable<FrameSection> loaded)
    {
        var lines = text.Split('\n').Select(l => Split(l.TrimEnd('\r'))).Where(l => l.Count > 1).ToArray();
        if (lines.Length < 2) return Array.Empty<FrameSection>();
        // name##kind##unit
        var units = lines[0].Select(h => h.Split("##") is [_, "length" or "LENGTH", var u] && Units.TryGetValue(u, out var by) ? by : 0).ToArray();
        double Size(List<string> line, int column) => column < line.Count && units[column] > 0 && double.TryParse(line[column], NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v * units[column] : 0;
        var rows = lines.Skip(1).Where(l => l[0].Length > 0 && l.Count >= units.Length).ToArray();
        var known = loaded.ToArray();
        foreach (var like in known)
        {
            if (rows.FirstOrDefault(r => string.Equals(r[0], like.Name, StringComparison.OrdinalIgnoreCase)) is not { } line) continue;
            int Of(double size) => size <= 0 ? -1 : Enumerable.Range(1, units.Length - 1).Where(c => Math.Abs(Size(line, c) - size) < 0.00006).Append(-2).First();
            int depth = Of(like.Depth), width = Of(like.Width), web = Of(like.Web), flange = Of(like.Flange), radius = Of(like.Radius);
            if (depth == -2 || width == -2 || web == -2 || flange == -2) continue;
            double Or(List<string> row, int column) => column < 0 ? 0 : Size(row, column);
            return rows.Select(r => new FrameSection(r[0], like.Shape, Or(r, depth), Or(r, width), Or(r, web), Or(r, flange), Or(r, radius))).Where(s => s.Depth > 0 && s.Width > 0).ToArray();
        }
        return Array.Empty<FrameSection>();
    }

    /// <summary>The families of a library that have a catalogue, by name, those for structure before others. Goes through thousands of files: not on Revit's thread.</summary>
    public static IReadOnlyDictionary<string, string> Find(IEnumerable<string> folders)
    {
        var all = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var how = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
        foreach (var folder in folders.Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase))
            foreach (var text in Directory.EnumerateFiles(folder, "*.txt", how))
            {
                var (family, name) = (Path.ChangeExtension(text, ".rfa"), Path.GetFileNameWithoutExtension(text));
                if (File.Exists(family) && (!all.TryGetValue(name, out var other) || !Structural(other) && Structural(family))) all[name] = family;
            }
        return all;

        static bool Structural(string path) => path.Contains("Structural Columns", StringComparison.OrdinalIgnoreCase) || path.Contains("Structural Framing", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A line of values with commas between, some in quotes.</summary>
    private static List<string> Split(string line)
    {
        var (all, one, quoted) = (new List<string>(), new StringBuilder(), false);
        for (var i = 0; i < line.Length; i++)
        {
            if (line[i] == '"') { if (quoted && i + 1 < line.Length && line[i + 1] == '"') { one.Append('"'); i++; } else quoted = !quoted; }
            else if (line[i] == ',' && !quoted) { all.Add(one.ToString().Trim()); one.Clear(); }
            else one.Append(line[i]);
        }
        all.Add(one.ToString().Trim());
        return all;
    }
}
