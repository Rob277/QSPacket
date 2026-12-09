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
    private void HandleBbs(StationContext context)
    {
        var bbs = _config().Applications.FirstOrDefault(a =>
            a.Alias.Equals("BBS", StringComparison.OrdinalIgnoreCase));

        if (bbs is null)
        {
            Send(context, "No BBS is configured on this node.");
            SendPrompt(context);
            return;
        }

        if (Bbs is null)
        {
            Send(context, $"The BBS ({bbs.Callsign}) is configured but is not running.");
            SendPrompt(context);
            return;
        }

        EnterBbs(context, bbs);
    }

    private void EnterBbs(StationContext context, ApplicationConfig bbs)
    {
        context.Mode = StationMode.Bbs;

        var user = new UserSession
        {
            Call = context.Callsign,
            Port = context.PortNum,
            PortId = context.PortId,
            Mode = "BBS",

            // The node password already decided whether this station is a sysop.
            // Without this the mailbox could never offer KH, KL or LL, however
            // many times the sysop signed in at the node prompt.
            Role = context.IsSysop ? UserRole.Sysop : UserRole.User,
        };

        foreach (var line in Bbs!.Enter(user))
            Send(context, line);

        SendPrompt(context);
    }

    private void HandleBbsCommand(StationContext context, string line)
    {
        if (Bbs is null)
        {
            context.Mode = StationMode.Node;
            Send(context, "The BBS has stopped.");
            SendPrompt(context);
            return;
        }

        var user = new UserSession
        {
            Call = context.Callsign,
            Port = context.PortNum,
            PortId = context.PortId,
            Mode = "BBS",

            // The node password already decided whether this station is a sysop.
            // Without this the mailbox could never offer KH, KL or LL, however
            // many times the sysop signed in at the node prompt.
            Role = context.IsSysop ? UserRole.Sysop : UserRole.User,
        };

        var reply = Bbs.Handle(line, user);

        foreach (var l in reply.Lines)
            Send(context, l);

        // A send command starts the composer: the next lines are the body.
        if (reply.Compose is not null)
        {
            context.Mode = StationMode.BbsComposing;
            context.Composer = reply.Compose;
            context.ComposerLines.Clear();

            if (reply.Compose.Subject.Length == 0)
            {
                Send(context, "Enter a subject line, then the message text.");
                Send(context, "End the message with a single dot on its own line.");
            }
            else
            {
                Send(context, $"Subject: {reply.Compose.Subject}");
                Send(context, "Enter the message text. End with a single dot on its own line.");
            }

            SendPrompt(context);
            return;
        }

        if (reply.Leave)
        {
            context.Mode = StationMode.Node;
            SendPrompt(context);
            return;
        }

        SendPrompt(context);
    }

    private void HandleComposing(StationContext context, string line)
    {
        if (context.Composer is null)
        {
            // Should not happen, but recovering is better than wedging the
            // station in a mode it cannot leave.
            context.Mode = StationMode.Bbs;
            Send(context, "No message was being composed.");
            SendPrompt(context);
            return;
        }

        // A single dot on its own line ends the message.
        if (line.Trim() == ".")
        {
            FinishComposing(context);
            return;
        }

        context.ComposerLines.Add(line);
        SendPrompt(context);
    }

    private void FinishComposing(StationContext context)
    {
        if (Bbs is null || context.Composer is null)
        {
            context.Mode = StationMode.Bbs;
            SendPrompt(context);
            return;
        }

        var composer = context.Composer;
        var lines = context.ComposerLines;
        context.Composer = null;
        context.ComposerLines = [];
        context.Mode = StationMode.Bbs;

        // When the send command carried no subject, the first body line is it.
        string subject = composer.Subject;
        string body;

        if (subject.Length == 0 && lines.Count > 0)
        {
            subject = lines[0];
            body = string.Join("\r", lines.Skip(1));
        }
        else
        {
            body = string.Join("\r", lines);
        }

        try
        {
            var (result, _) = Bbs
                .CompleteMessageAsync(composer, context.Callsign, subject, body)
                .GetAwaiter().GetResult();

            foreach (var l in result)
                Send(context, l);
        }
        catch (Exception ex)
        {
            Send(context, $"The message could not be stored: {ex.Message}");
        }

        SendPrompt(context);
    }
}
