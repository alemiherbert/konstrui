using Konstrui.Analysis.Tests;
using Konstrui.Revit.Window;
using Konstrui.Scene;

namespace Konstrui.Viewer.Tests;

/// <summary>The type catalogues that lie beside Revit's families.</summary>
public class CatalogueTests
{
    private const string Columns = ",Nominal h##other##,Ix##other##,A##area##centimeters,h##length##millimeters,b##length##millimeters,s##length##millimeters,t##length##millimeters,r##length##millimeters\r\n"
        + "254x254x132UC,254,22530,168,276.3,261.3,15.3,25.3,12.7\r\n254x254x107UC,254,17510,136,266.7,258.8,12.8,20.5,12.7\r\n\"254x254x89UC, special\",254,14270,113,260.3,256.3,10.3,17.3,12.7\r\nbroken,1,2\r\n";

    [Fact]
    public void What_each_column_is_shows_from_a_type_that_is_loaded()
    {
        var all = Catalogue.Read(Columns, new[] { Buildings.Secondary, Buildings.Lower with { Name = "254x254x107UC" } });
        Assert.Equal(new[] { "254x254x132UC", "254x254x107UC", "254x254x89UC, special" }, all.Select(s => s.Name));
        var heavy = all[0];
        Assert.Equal(SectionShape.I, heavy.Shape);
        foreach (var (expected, actual) in new[] { (0.2763, heavy.Depth), (0.2613, heavy.Width), (0.0153, heavy.Web), (0.0253, heavy.Flange), (0.0127, heavy.Radius) }) Assert.Equal(expected, actual, 1e-9);
    }

    [Fact]
    public void A_pipe_and_other_units_are_read_as_well()
    {
        var pipes = Catalogue.Read(",D##length##centimeters,t##length##centimeters,W##other##\n193.7x10,19.37,1.0,45\n193.7x12.5,19.37,1.25,56\n", new[] { Buildings.Brace with { Name = "193.7x12.5" } });
        Assert.Equal((0.1937, 0.01), (pipes[0].Depth, pipes[0].Web));
        Assert.Equal((0.1937, 0.01), (pipes[0].Width, pipes[0].Flange));
    }

    [Fact]
    public void Without_a_type_to_learn_from_or_with_nonsense_there_is_nothing()
    {
        Assert.Empty(Catalogue.Read(Columns, new[] { Buildings.Secondary })); // none of its types is loaded
        Assert.Empty(Catalogue.Read(Columns, new[] { Buildings.Lower with { Name = "254x254x107UC", Depth = 0.5 } })); // loaded, but changed since: its sizes are not the catalogue's
        foreach (var text in new[] { "", ",\n", "nonsense", ",h##length##furlongs\n254x254x107UC,266.7" }) Assert.Empty(Catalogue.Read(text, new[] { Buildings.Lower with { Name = "254x254x107UC" } }));
    }

    [Fact]
    public void Families_are_found_by_name_where_the_catalogue_lies_beside_them()
    {
        var root = Directory.CreateTempSubdirectory("konstrui-library");
        try
        {
            foreach (var f in new[] { "Detail Items/UC.txt", "Detail Items/UC.rfa", "Structural Columns/Steel/UC.txt", "Structural Columns/Steel/UC.rfa", "Structural Columns/Steel/alone.txt" })
            {
                var path = Path.Combine(root.FullName, f);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, "");
            }
            var found = Catalogue.Find(new[] { root.FullName, Path.Combine(root.FullName, "not there") });
            Assert.EndsWith(Path.Combine("Structural Columns", "Steel", "UC.rfa"), found["uc"]);
            Assert.Single(found);
        }
        finally { root.Delete(true); }
    }
}
