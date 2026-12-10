using Avalonia.Threading;

namespace QSPacket.App.Services;

/// <summary>
/// Runs an update on the window's thread when there is one.
/// <para>
/// The node reports from its own threads — a telnet caller arriving, a port
/// faulting, a session closing. Anything bound to a control has to be changed on
/// the thread that owns the control, or the change throws and the throw lands in
/// the node's own code, which is how a telnet caller used to be dropped at the
/// callsign prompt and how a failed start used to kill the whole process.
/// </para>
/// <para>
/// A test has no window and no dispatcher loop, so the work is done where it was
/// asked for. <see cref="WindowExists"/> is set once the window is up, which is
/// the only moment the difference matters.
/// </para>
/// </summary>
public static class UiDispatch
{
    /// <summary>True once the application has a window to post work to.</summary>
    public static bool WindowExists { get; set; }

    /// <summary>Runs <paramref name="action"/> on the window's thread.</summary>
    public static void Run(Action action)
    {
        if (!WindowExists || Dispatcher.UIThread.CheckAccess())
            action();
        else
            Dispatcher.UIThread.Post(action);
    }
}
