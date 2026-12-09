using System.IO;
using System.Text;
using Packet.Ax25;
using Packet.Ax25.Session;
using Packet.NetRom.Transport;
using QSPacket.Core.Bbs;
using QSPacket.Core.Chat;
using QSPacket.Core.Config;
using QSPacket.Core.Licensing;
using QSPacket.Core.Node;
using QSPacket.Core.Rms;
using QSPacket.Core.Services;
using QSPacket.Core.Sessions;
using static QSPacket.Core.Services.LlmCommandService;

namespace QSPacket.Core.Services;

public sealed partial class NodeCommandServer
{
    private void HandleChat(StationContext context)
    {
        var application = _config().Applications.FirstOrDefault(a => IsChat(a));

        if (application is null)
        {
            Send(context, "No chat room is configured on this node.");
            SendPrompt(context);
            return;
        }

        if (Chat is null)
        {
            Send(context,
                $"{application.Alias} ({application.Callsign}) is configured, but nothing is running " +
                "behind it yet.");
            SendPrompt(context);
            return;
        }

        HandleChat(context, application);
    }

    private void HandleChat(StationContext context, ApplicationConfig application)
    {
        if (Chat is null)
        {
            Send(context,
                $"{application.Alias} ({application.Callsign}) is configured, but nothing is running " +
                "behind it yet.");
            SendPrompt(context);
            return;
        }

        EnterChat(context, application);
    }

    private void EnterChat(StationContext context, ApplicationConfig application)
    {
        var join = Chat!.Join(context.Callsign, context.PortNum, context.PortId, context.IsSysop);

        if (!join.Entered)
        {
            Send(context, join.Refusal);
            SendPrompt(context);
            return;
        }

        context.Mode = StationMode.Chat;

        foreach (var line in join.Lines) Send(context, line);
        FlushChat(context);

        // The room is told who arrived, from which port, so a station joined
        // over a backbone link is visible as such rather than as a mystery call.
        foreach (var other in join.Others)
            SendToChatter(other, $"*** {context.Callsign} joined from {context.PortId}");

        Logged?.Invoke(this, new ServerLogEventArgs
        {
            Callsign = context.Callsign,
            PortNum = context.PortNum,
            Message = $"entered the chat room ({application.Callsign})",
        });
    }

    private void HandleChatCommand(StationContext context, string line)
    {
        if (Chat is null)
        {
            context.Mode = StationMode.Node;
            Send(context, "The chat room has stopped.");
            SendPrompt(context);
            return;
        }

        string trimmed = line.Trim();
        var parts = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return;

        string command = parts[0].ToUpperInvariant();
        string rest = trimmed.Length > parts[0].Length
            ? trimmed[parts[0].Length..].Trim()
            : "";

        switch (command)
        {
            case "B" or "BYE" or "Q" or "QUIT" or "EXIT":
                LeaveChat(context);
                return;

            case "N" or "NAMES" or "U" or "USERS" or "WHO":
                Send(context, $"Chat room {Chat.Callsign} ({Chat.Alias})");
                if (Chat.Topic.Length > 0) Send(context, $"Topic: {Chat.Topic}");
                foreach (var member in Chat.Members)
                    Send(context, $"  {member.Callsign,-12} {member.PortId}" +
                                  (member.IsSysop ? "  (sysop)" : ""));

                FlushChat(context);
                return;

            case "T" or "TOPIC":
                if (rest.Length == 0)
                {
                    Send(context, Chat.Topic.Length > 0 ? $"Topic: {Chat.Topic}" : "No topic is set.");
                    FlushChat(context);
                    return;
                }

                if (!context.IsSysop)
                {
                    Send(context, "Only the sysop can set the topic.");
                    FlushChat(context);
                    return;
                }

                Chat.SetTopic(rest);
                BroadcastToChatters($"*** {context.Callsign} set the topic: {rest}");
                return;

            case "M" or "MSG" or "PRIV":
            {
                if (parts.Length < 3)
                {
                    Send(context, "Usage: M <callsign> <text>");
                    FlushChat(context);
                    return;
                }

                string to = parts[1].ToUpperInvariant();
                string body = rest.Length > parts[1].Length
                    ? rest[parts[1].Length..].Trim()
                    : "";

                var said = Chat.Private(context.Callsign, to, body);

                if (!said.Said)
                {
                    Send(context, said.Refusal);
                    FlushChat(context);
                    return;
                }

                foreach (var member in said.Recipients)
                    SendToChatter(member, said.Line!.Format());

                return;
            }

            case "L" or "LAST":
                foreach (var recent in Chat.Recent(10)) Send(context, recent.Format());
                Send(context, "(end of the last lines)");
                FlushChat(context);
                return;

            case "H" or "?" or "HELP":
                foreach (var helpLine in ChatHelp()) Send(context, helpLine);
                FlushChat(context);
                return;

            default:
            {
                var said = Chat.Say(context.Callsign, trimmed);

                if (!said.Said)
                {
                    if (said.Refusal.Length > 0)
                    {
                        Send(context, said.Refusal);
                        FlushChat(context);
                    }

                    return;
                }

                foreach (var member in said.Recipients)
                    SendToChatter(member, said.Line!.Format());

                return;
            }
        }
    }

    private void LeaveChat(StationContext context)
    {
        context.Mode = StationMode.Node;
        AnnounceChatLeft(context.Callsign);

        Send(context, $"{_runtime.Identity.NodeCall} chat out.");
        SendPrompt(context);
    }

    private void AnnounceChatLeft(string callsign)
    {
        var left = Chat?.Leave(callsign);
        if (left?.Notice is null) return;

        foreach (var other in left.Others)
            SendToChatter(other, left.Notice.Format());
    }

    private void BroadcastToChatters(string line)
    {
        if (Chat is null) return;

        foreach (var member in Chat.Members) SendToChatter(member, line);
    }

    private void SendToChatter(ChatService.Member member, string line)
    {
        // An inbound circuit has no AX.25 session of its own, so the station's
        // context decides how the line leaves.
        var context = FindContext(member.Callsign);

        if (context is not null)
        {
            WriteTo(context, line + "\r");
            return;
        }

        _sessions.SendRaw(member.PortNum, member.Callsign, line + "\r");
    }

    private List<StationContext> ConsoleStations()
    {
        lock (_gate) return _stations.Values.Where(station => station.TextSink is not null).ToList();
    }

    private StationContext? FindContext(string callsign)
    {
        lock (_gate)
        {
            return _stations.Values.FirstOrDefault(context =>
                context.Callsign.Equals(callsign, StringComparison.OrdinalIgnoreCase));
        }
    }

    private void FlushChat(StationContext context)
    {
        string payload;

        lock (_gate)
        {
            payload = _pending.TryGetValue(context.Callsign, out var buffer)
                ? buffer.ToString()
                : "";

            buffer?.Clear();
        }

        if (payload.Length > 0) WriteTo(context, payload);
    }

    private static IEnumerable<string> ChatHelp()
    {
        yield return "Type a line to send it to everyone in the room.";
        yield return "  N              who is here";
        yield return "  L              the last ten lines";
        yield return "  T              the topic (sysop: T <text> sets it)";
        yield return "  M <call> <text>  private message";
        yield return "  B              leave the room";
    }
}
