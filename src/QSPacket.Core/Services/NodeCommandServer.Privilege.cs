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
    private void BeginPassword(StationContext context)
    {
        if (_passwords.IsLocked(context.Callsign, DateTimeOffset.UtcNow, out TimeSpan lockedFor))
        {
            Send(context, LockedMessage(lockedFor));
            SendPrompt(context);
            return;
        }

        if (_config().SysopPassword.Length == 0)
        {
            Send(context, "No sysop password is set on this node.");
            SendPrompt(context);
            return;
        }

        context.Mode = StationMode.AwaitingPassword;

        // The prompt is sent here too, because the station needs to know the
        // node has finished speaking and is waiting for input. Without it a
        // client has no signal that it may send the password.
        Send(context, "Password:");
        SendPrompt(context);
    }

    private void HandlePassword(StationContext context, string supplied)
    {
        context.Mode = StationMode.Node;

        // The lock is checked before the secret is compared: while a callsign is
        // locked, even the right password must not open the door.
        if (_passwords.IsLocked(context.Callsign, DateTimeOffset.UtcNow, out TimeSpan lockedFor))
        {
            Send(context, LockedMessage(lockedFor));
            SendPrompt(context);
            return;
        }

        string expected = _config().SysopPassword;

        if (expected.Length > 0 && supplied == expected)
        {
            context.IsSysop = true;
            _passwords.RecordSuccess(context.Callsign);
            _runtime.GrantSysop(context.PortNum, context.Callsign);

            Send(context, "You are now recognised as sysop.");
            Logged?.Invoke(this, new ServerLogEventArgs
            {
                Callsign = context.Callsign,
                PortNum = context.PortNum,
                Message = "authenticated as sysop",
            });
        }
        else
        {
            context.IsSysop = false;

            _passwords.RecordFailure(context.Callsign, DateTimeOffset.UtcNow);

            Send(context, "Incorrect password.");

            if (_passwords.IsLocked(context.Callsign, DateTimeOffset.UtcNow, out TimeSpan justLockedFor))
                Send(context, LockedMessage(justLockedFor));

            Logged?.Invoke(this, new ServerLogEventArgs
            {
                Callsign = context.Callsign,
                PortNum = context.PortNum,
                Message = "failed sysop authentication",
            });
        }

        SendPrompt(context);
    }

    private static string LockedMessage(TimeSpan lockedFor) =>
        "Too many wrong passwords. Sysop sign-in is locked for this callsign. " +
        $"Try again in {Math.Max(1, Math.Ceiling(lockedFor.TotalMinutes)):0} minute(s).";

    private void SendSysopStatus(StationContext context)
    {
        Send(context, context.IsSysop
            ? "You are recognised as sysop."
            : "You are an ordinary user. Send PASSWORD to identify as sysop.");

        SendPrompt(context);
    }
}
