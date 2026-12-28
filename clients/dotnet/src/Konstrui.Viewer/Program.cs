using System.Runtime.InteropServices;
using System.Windows.Forms;
using Konstrui.Display;
using Konstrui.Scene;

namespace Konstrui.Viewer;

/// <summary>
/// Konstrui's 3D window as a program of its own. Revit's add-in starts it and it sits in a tab
/// inside Revit, but nothing that goes wrong here (a graphics driver fault, a freeze, running out
/// of memory) can take Revit down. Started by hand, it shows a generated building.
/// With --analyse it shows nothing: it analyses one frame for Revit and ends (<see cref="AnalysisHost"/>).
/// </summary>
internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        // No "has stopped working" box from Windows: Revit's side tells the user, in the tab.
        SetErrorMode(0x0001 | 0x0002);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => ViewerLog.Write("3D window stopped: " + e.ExceptionObject);
        string? Option(string name) { var i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }

        if (Option("--analyse") is { } pipe) return AnalysisHost.Run(pipe);

        // The same display scaling as Revit's window, or Windows would not let one sit in the other.
        Application.SetHighDpiMode(Option("--scaling") switch { "unaware" => HighDpiMode.DpiUnaware, "monitor" => HighDpiMode.PerMonitor, "monitor2" => HighDpiMode.PerMonitorV2, _ => HighDpiMode.SystemAware });
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        // One error in a click or a frame shows as a message and the window goes on.
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        TestHooks.Prepare();

        var name = Option("--link");
        RevitLink? link = null;
        try { if (name != null) link = RevitLink.Connect(name); }
        catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException)
        {
            ViewerLog.Write("3D window could not reach Revit: " + ex.Message);
            return 5;
        }

        var avoid = (Option("--avoid") ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries);
        using (link)
        using (var form = new ViewerForm(link, ViewerLook.Parse(Option("--look")), avoid))
        {
            Application.ThreadException += (_, e) =>
            {
                if (form.Going || !form.Stands) return; // a last paint message while it is closed or taken down: nobody is left to tell
                ViewerLog.Write("error in the 3D window: " + e.Exception);
                form.SetMessage("Something went wrong in the 3D window: " + e.Exception.Message);
            };
            form.FormClosed += (_, _) => Application.ExitThread();
            _ = form.Handle; // made but not shown: it appears inside the tab, or as a window, when told to
            if (link != null) link.Listen(form);
            else
            {
                form.ShowSeparately();
                form.ShowModel(Demo());
            }
            Application.Run();
        }
        return 0;
    }

    /// <summary>A generated building, to try the window without Revit.</summary>
    private static ViewerModel Demo()
    {
        var mesh = new SyntheticBuilding(4, 3, 6, 4).Mesh;
        var b = new SceneBuilder();
        b.BeginElement(1);
        b.AddPolymesh(Array.ConvertAll(mesh.Positions, x => (double)x), Array.Empty<double>(), NormalDistribution.AtEachPoint, mesh.Triangles);
        b.EndElement();
        return new ViewerModel("generated building", TimeSpan.Zero, "Opened without Revit: this is a generated building.", b.Build(), mesh);
    }

    [DllImport("kernel32.dll")]
    private static extern uint SetErrorMode(uint mode);
}
