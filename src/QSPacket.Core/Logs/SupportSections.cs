using System.Text;
using QSPacket.Core.Node;

namespace QSPacket.Core.Logs;

/// <summary>
/// The two parts a support request kept asking for: what every port is doing,
/// and the frames around the fault.
/// <para>
/// Both are written from the same records the windows show, so a support file
/// cannot disagree with the screen the sysop was looking at. The trace is
/// bounded: a support file that has to be mailed must stay small enough to mail.
/// </para>
/// </summary>
public static class SupportSections
{
    public const int DefaultTraceFrames = 200;

    /// <summary>"---- Ports ----" and one line per port, in the order given.</summary>
    public static string Ports(IEnumerable<PortDiagnostics> ports)
    {
        ArgumentNullException.ThrowIfNull(ports);

        var text = new StringBuilder();

        text.AppendLine("---- Ports ----");

        int count = 0;

        foreach (var port in ports)
        {
            count++;
            text.AppendLine(Port(port));
        }

        if (count == 0) text.AppendLine("The node has no ports.");

        return text.ToString();
    }

    /// <summary>
    /// "---- Traffic trace ----" and the last frames in the text format the
    /// traffic monitor saves, or a sentence when there is nothing to show.
    /// </summary>
    public static string Trace(IReadOnlyList<MonitorFrame> frames, int max = DefaultTraceFrames)
    {
        ArgumentNullException.ThrowIfNull(frames);

        if (max <= 0) max = DefaultTraceFrames;

        var head = new StringBuilder();
        head.AppendLine("---- Traffic trace ----");

        if (frames.Count == 0)
        {
            head.AppendLine("The traffic trace is empty: no frame crossed a port since the monitor attached.");
            return head.ToString();
        }

        int shown = Math.Min(max, frames.Count);

        head.AppendLine($"The last {shown} frame(s) of {frames.Count} in the trace, oldest first.");

        var tail = frames.Skip(frames.Count - shown).ToList();

        head.Append(MonitorExport.ToText(tail, DateTimeOffset.Now));

        return head.ToString();
    }

    /// <summary>One port as one line, for a file that is read in a text editor.</summary>
    public static string Port(PortDiagnostics port)
    {
        ArgumentNullException.ThrowIfNull(port);

        return $"PORT {port.PortNum,-3} {port.Id,-12} {port.State,-5} " +
               $"TX {port.TxRate,-9} RX {port.RxRate,-9} " +
               $"last TX {port.LastTx,-8} last RX {port.LastRx,-8} " +
               $"link {port.Transport} | {port.BadFrames} | last error {port.LastError}" +
               (port.DownReason.Length > 0 ? $" | why {port.DownReason}" : "");
    }
}
