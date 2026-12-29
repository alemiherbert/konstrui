using Autodesk.Revit.DB;
using Autodesk.Revit.DB.ExtensibleStorage;
using Konstrui.Scene;

namespace Konstrui.Revit.Window;

/// <summary>Keeps Analysis Settings in the Revit file, so they go with the project, are shared with whoever works on it, and Undo takes a change back.</summary>
internal static class SettingsStore
{
    private static readonly Guid Id = new("9B0E2C54-7F0B-4E0C-8B5E-2A1D6C3F7E10");
    private const string Name = "Konstrui analysis settings", Field = "Settings";

    /// <summary>What the file has, or the usual when it has none.</summary>
    public static AnalysisSettings Read(Document doc)
    {
        if (Schema.Lookup(Id) is not { } schema || Holder(doc, schema) is not { } holder) return new();
        return AnalysisSettings.Read(holder.GetEntity(schema).Get<string>(Field) ?? "");
    }

    /// <summary>Inside a transaction.</summary>
    public static void Write(Document doc, AnalysisSettings settings)
    {
        var schema = Schema.Lookup(Id) ?? Make();
        var holder = Holder(doc, schema);
        if (holder == null) { holder = DataStorage.Create(doc); holder.Name = Name; }
        var entity = new Entity(schema);
        entity.Set(Field, settings.Write());
        holder.SetEntity(entity);
    }

    private static DataStorage? Holder(Document doc, Schema schema) => new FilteredElementCollector(doc).OfClass(typeof(DataStorage)).Cast<DataStorage>().FirstOrDefault(s => s.GetEntity(schema).IsValid());

    private static Schema Make()
    {
        var b = new SchemaBuilder(Id);
        b.SetSchemaName("KonstruiAnalysisSettings");
        b.SetDocumentation("What was set in Konstrui's Analysis Settings, as JSON.");
        b.SetReadAccessLevel(AccessLevel.Public);
        b.SetWriteAccessLevel(AccessLevel.Public);
        b.AddSimpleField(Field, typeof(string));
        return b.Finish();
    }
}
