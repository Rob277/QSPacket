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
    private void HandleAsk(StationContext context, string line)
    {
        if (Llm is null)
        {
            Send(context, "The LLM assistant is not configured or enabled.");
            SendPrompt(context);
            return;
        }

        string request = line.AsSpan(3).Trim().ToString();
        if (request.Length == 0)
        {
            Send(context, "What would you like to ask? Example: ASK show me the ports");
            SendPrompt(context);
            return;
        }

        if (request.Equals("help", StringComparison.OrdinalIgnoreCase))
        {
            Send(context, "I am the plain-English assistant. Say things like:");
            Send(context, "  ASK show me the ports");
            Send(context, "  ASK who is connected?");
            Send(context, "  ASK look up W4RSW");
            Send(context, "  ASK what can you do");
            Send(context, "Or use the node commands directly (I, N, R, P, MH, L, U, S, C, B, BYE).");
            SendPrompt(context);
            return;
        }

        if (request.Equals("clear", StringComparison.OrdinalIgnoreCase) ||
            request.Equals("reset", StringComparison.OrdinalIgnoreCase) ||
            request.Equals("new", StringComparison.OrdinalIgnoreCase))
        {
            Llm.ClearHistory(context.Callsign);
            Send(context, "Assistant conversation and pending confirmation cleared.");
            SendPrompt(context);
            return;
        }

        // Acknowledge immediately so the station knows we heard.
        Send(context, "Thinking...");
        SendPrompt(context);

        // Run the LLM request in the background and deliver the result
        // asynchronously.
        _ = AskAndDeliverAsync(context, request);
    }

    private async Task AskAndDeliverAsync(StationContext context, string request)
    {
        if (Llm is null) return;

        try
        {
            var result = await Llm
                .ProcessAsync(request, stationId: context.Callsign)
                .ConfigureAwait(false);

            if (context.Mode != StationMode.Node) return;

            if (result.RequiresConfirmation)
            {
                // Pending is stored in LlmCommandService per station.
                Send(context, result.Explanation);
                Send(context, $"Command to execute: {result.Command}");
                Send(context, "Type CONFIRM to proceed.");
                SendPrompt(context);
                return;
            }

            if (result.IsDirectAnswer)
            {
                Send(context, result.Explanation);
                SendProminentHint(context);
                SendPrompt(context);
                return;
            }

            Send(context, result.Explanation);
            if (result.CommandResult is not null)
            {
                foreach (var l in result.CommandResult.TrimEnd().Split('\n'))
                    Send(context, l.TrimEnd('\r'));
            }
            SendProminentHint(context);
            SendPrompt(context);
        }
        catch (Exception ex)
        {
            if (context.Mode != StationMode.Node) return;
            Send(context, $"Assistant error: {ex.Message}");
            SendPrompt(context);
        }
    }

    private void SendProminentHint(StationContext context)
    {
        int userCount = _runtime.Users.Count;
        if (userCount == 0)
        {
            Send(context, "Tip: ASK show me the ports to see what radio ports are up.");
        }
        else
        {
            Send(context, "Tip: ASK who is connected to see the stations on this node.");
        }
    }

    private void HandleConfirm(StationContext context)
    {
        if (Llm is null)
        {
            Send(context, "Assistant is not available.");
            SendPrompt(context);
            return;
        }

        var pending = Llm.ConsumePending(context.Callsign);
        if (pending is null)
        {
            Send(context, "Nothing to confirm.");
            SendPrompt(context);
            return;
        }

        try
        {
            // Execute in the originating RF session, through the same handlers
            // and privilege checks as a directly entered node command. Never
            // interpret multiple lines or recursively invoke the assistant.
            string command = pending.Command.Trim();
            if (command.Length == 0 || command.Any(char.IsControl) || command.Contains(';'))
            {
                Send(context, "Invalid assistant command; nothing was executed.");
                SendPrompt(context);
                return;
            }

            var parts = command.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            string verb = parts[0].ToUpperInvariant();
            if (verb is "ASK" or "CONFIRM")
            {
                Send(context, "Assistant commands cannot invoke ASK or CONFIRM.");
                SendPrompt(context);
                return;
            }
            if (verb is "PASSWORD" or "PASS" && parts.Length != 1)
            {
                // An LLM must never supply credentials or grant privileges.
                Send(context, "Enter PASSWORD directly, then enter the password at the prompt.");
                SendPrompt(context);
                return;
            }

            HandleLine(context, command);
        }
        catch (Exception ex)
        {
            Send(context, $"Command failed: {ex.Message}");
            SendPrompt(context);
        }
    }
}
