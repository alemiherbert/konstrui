using System.IO.Pipes;
using System.Windows.Forms;
using Konstrui.Scene;

namespace Konstrui.Viewer;

/// <summary>The window's end of the link to Revit. When the link breaks, Revit is gone, and so is the window's reason to be.</summary>
internal sealed class RevitLink : IDisposable
{
    private readonly NamedPipeClientStream _pipe;
    private readonly object _writing = new();

    private RevitLink(NamedPipeClientStream pipe) => _pipe = pipe;

    public static RevitLink Connect(string name)
    {
        var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try { pipe.Connect(10_000); }
        catch { pipe.Dispose(); throw; }
        return new RevitLink(pipe);
    }

    public void Card(string name) => Send(FromViewer.Card, s => ViewerWire.WriteText(s, name));
    public void Left() => Send(FromViewer.Left);
    public void NotInside(string why) => Send(FromViewer.NotInside, s => ViewerWire.WriteText(s, why));
    public void SwitchPlace() => Send(FromViewer.SwitchPlace);
    public void Help() => Send(FromViewer.Help);
    public void Reload() => Send(FromViewer.Reload);
    public void Key(string name) => Send(FromViewer.Key, s => ViewerWire.WriteText(s, name));
    public void Analyse() => Send(FromViewer.Analyse);
    public void DrawLoads(FrameLoadings loads) => Send(FromViewer.DrawLoads, s => ViewerWire.WriteLoading(s, loads));
    public void Select(long element) => Send(FromViewer.Select, s => ViewerWire.WriteText(s, element.ToString(System.Globalization.CultureInfo.InvariantCulture)));
    public void Open(string command) => Send(FromViewer.Open, s => ViewerWire.WriteText(s, command));
    public void Busy(bool on) => Send(FromViewer.Busy, s => ViewerWire.WriteLong(s, on ? 1 : 0));

    /// <summary>Starts taking Revit's messages; each is carried out on the window's thread, in order.</summary>
    public void Listen(ViewerForm form)
    {
        Send(FromViewer.Ready, s => ViewerWire.WriteLong(s, ViewerWire.Version));
        new Thread(() => Run(form)) { IsBackground = true, Name = "From Revit" }.Start();
    }

    private void Run(ViewerForm form)
    {
        void Post(Action a)
        {
            try { form.BeginInvoke(() => { if (!form.IsDisposed) a(); }); }
            catch (InvalidOperationException) { /* closing */ }
        }

        try
        {
            while (true)
            {
                var kind = _pipe.ReadByte();
                if (kind < 0) break;
                switch ((ToViewer)kind)
                {
                    case ToViewer.Inside: { var box = (IntPtr)ViewerWire.ReadLong(_pipe); Post(() => form.ShowInside(box)); break; }
                    case ToViewer.Separate: Post(form.ShowSeparately); break;
                    case ToViewer.Fill: { int w = (int)ViewerWire.ReadLong(_pipe), h = (int)ViewerWire.ReadLong(_pipe); Post(() => form.FillBox(w, h)); break; }
                    case ToViewer.Hidden: { var on = ViewerWire.ReadLong(_pipe) != 0; Post(() => form.SetHidden(on)); break; }
                    case ToViewer.Front: Post(form.ShowOnTop); break;
                    case ToViewer.Message: { var t = ViewerWire.ReadText(_pipe); Post(() => form.SetMessage(t)); break; }
                    case ToViewer.Failed: { var t = ViewerWire.ReadText(_pipe); Post(() => form.ReadFailed(t)); break; }
                    case ToViewer.Model:
                    {
                        Busy(true);
                        var m = ViewerWire.ReadModel(_pipe);
                        Post(() => { try { form.ShowModel(m); } finally { Busy(false); } });
                        break;
                    }
                    // Answered by the window's own thread: silence means that thread is stuck.
                    case ToViewer.Ping: { var n = ViewerWire.ReadLong(_pipe); Post(() => { if (!TestHooks.Silent) Send(FromViewer.Pong, s => ViewerWire.WriteLong(s, n)); }); break; }
                    case ToViewer.Frame: { var f = ViewerWire.ReadFrame(_pipe); Post(() => form.Analyse(f)); break; }
                    case ToViewer.Close: Post(form.Close); EndSoon(); return;
                    case ToViewer.Stale: Post(form.FrameChanged); break;
                    case ToViewer.Test when TestHooks.On:
                    {
                        var t = ViewerWire.ReadText(_pipe);
                        Post(() => { var r = TestHooks.Run(form, t); Send(FromViewer.TestReply, s => ViewerWire.WriteText(s, r)); });
                        break;
                    }
                    default: throw new InvalidDataException($"Message {kind} is not known.");
                }
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ObjectDisposedException or OutOfMemoryException or OverflowException)
        {
            ViewerLog.Write("link to Revit ended: " + ex.Message);
        }
        Post(form.Close);
        EndSoon();
    }

    /// <summary>The window's thread may be stuck: do not outlive Revit because of it.</summary>
    private static void EndSoon()
    {
        Thread.Sleep(3000); // a normal close ends the program well before this
        Environment.Exit(6);
    }

    internal void Send(FromViewer kind, Action<Stream>? body = null)
    {
        // Put together first, so a message goes out whole.
        using var m = new MemoryStream();
        m.WriteByte((byte)kind);
        body?.Invoke(m);
        try { lock (_writing) _pipe.Write(m.GetBuffer(), 0, (int)m.Length); }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { /* Revit has gone; the reading side notices and closes */ }
    }

    public void Dispose() => _pipe.Dispose();
}
