using System.Windows.Forms;

namespace Konstrui.Revit.Window;

/// <summary>
/// Runs the 3D window on a thread of its own, so orbiting and animating never wait for Revit and
/// Revit never waits for the window. Only <see cref="Deliver"/> and <see cref="Close"/> cross over.
/// </summary>
internal sealed class ViewerHost
{
    private readonly Thread _thread;
    private readonly ManualResetEventSlim _ready = new();
    private ViewerForm? _form;
    private CancellationTokenSource _cancel = new();

    public static ViewerHost? Current { get; private set; }

    private ViewerHost()
    {
        _thread = new Thread(Run) { IsBackground = true, Name = "Konstrui 3D window" };
        _thread.SetApartmentState(ApartmentState.STA);
    }

    /// <summary>Opens the window, or brings the open one forward. Returns whether it was newly opened.</summary>
    public static bool OpenOrShow()
    {
        var host = Current;
        if (host != null && host._thread.IsAlive)
        {
            host.Post(f => f.ShowOnTop());
            return false;
        }
        host = new ViewerHost();
        Current = host;
        host._thread.Start();
        host._ready.Wait(TimeSpan.FromSeconds(10));
        return true;
    }

    /// <summary>A fresh token for the next read; the last read, if still running, is cancelled, and closing the window cancels it.</summary>
    public CancellationToken NewRead()
    {
        var old = Interlocked.Exchange(ref _cancel, new CancellationTokenSource());
        old.Cancel();
        old.Dispose();
        return _cancel.Token;
    }

    public void Deliver(Snapshot snapshot) => Post(f => f.ShowModel(snapshot));
    public void Status(string message) => Post(f => f.SetMessage(message));
    public void Failed(string message) => Post(f => f.ReadFailed(message));

    public void Close()
    {
        Post(f => f.Close());
        _thread.Join(TimeSpan.FromSeconds(5));
    }

    private void Post(Action<ViewerForm> action)
    {
        var f = _form;
        if (f == null || f.IsDisposed || !f.IsHandleCreated) return;
        try { f.BeginInvoke(() => { if (!f.IsDisposed) action(f); }); }
        catch (InvalidOperationException) { /* closing */ }
    }

    private void Run()
    {
        // An exception on this thread must never reach Revit: it would take Revit down with it.
        Application.ThreadException += (_, e) => _form?.SetMessage("Something went wrong in the 3D window: " + e.Exception.Message);
        try
        {
            using var form = new ViewerForm();
            _form = form;
            form.HandleCreated += (_, _) => _ready.Set();
            form.FormClosed += (_, _) => _cancel.Cancel();
            Application.Run(form);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.WriteLine("Konstrui 3D window stopped: " + ex);
        }
        finally
        {
            _ready.Set();
            _form = null;
            if (Current == this) Current = null;
        }
    }
}
