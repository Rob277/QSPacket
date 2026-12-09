using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using QSPacket.Core.Config;
using QSPacket.Core.Node;

namespace QSPacket.Core.Services;

/// <summary>
/// Translates plain-English requests into node commands via an LLM.
/// <para>
/// Read-only queries are executed immediately. Mutations are returned for the
/// caller to gate behind a confirmation prompt.
/// </para>
/// </summary>
public sealed partial class LlmCommandService
{
    private readonly ILlmProvider _llm;
    private readonly Func<QspacketConfig> _config;
    private readonly NodeRuntime _runtime;
    private readonly Func<string, string?> _executeCommand;

    private readonly Dictionary<string, List<LlmMessage>> _history = new(StringComparer.OrdinalIgnoreCase);
    private const int MaxHistoryExchanges = 10;
    private readonly Dictionary<string, PendingCommand> _pendingCommands = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _gate = new();

    private AdmissionWindow _requests = new(8, TimeSpan.FromMinutes(1));

    /// <summary>
    /// Requests allowed per station in one minute. The assistant is a remote
    /// service with a cost per call, and a caller can type faster than it
    /// answers, so a flood is refused rather than queued.
    /// </summary>
    public int MaximumRequestsPerMinute
    {
        get => _requests.Maximum;
        set => _requests = new AdmissionWindow(Math.Max(1, value), TimeSpan.FromMinutes(1));
    }

    /// <summary>
    /// How long one request may take before it is abandoned. A model that has
    /// stopped answering must not hold a station's session open.
    /// </summary>
    public TimeSpan RequestTimeout { get; set; } = TimeSpan.FromSeconds(45);

    /// <summary>How many times to retry on malformed JSON before giving up.</summary>
    private const int MaxRetries = 2;

    public LlmCommandService(
        ILlmProvider llm,
        Func<QspacketConfig> config,
        NodeRuntime runtime,
        Func<string, string?> executeCommand)
    {
        _llm = llm ?? throw new ArgumentNullException(nameof(llm));
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
        _executeCommand = executeCommand ?? throw new ArgumentNullException(nameof(executeCommand));
    }

    public bool IsAvailable => _llm.IsAvailable;

    /// <summary>True for small local models that benefit from a terser prompt.</summary>
    public bool UseConcisePrompt { get; set; }

    // ------------------------------------------------------------ types

    public sealed class Result
    {
        public bool RequiresConfirmation { get; init; }
        /// <summary>
        /// Plain-language reply for the user. Empty when the concierge has only
        /// resolved a read-only command; ProcessAsync then fills it in and
        /// runs the command so no live data is ever invented.
        /// </summary>
        public string Explanation { get; init; } = "";
        public string? Command { get; init; }
        public string? CommandResult { get; init; }
        public bool IsDirectAnswer => Command is null;
    }

    public sealed class PendingCommand
    {
        public required string Command { get; init; }
        public required string Explanation { get; init; }
    }

    // --------------------------------------------------------- public API

    public async Task<Result> ProcessAsync(
        string request,
        string? stationId = null,
        CancellationToken cancellationToken = default)
    {
        if (!_requests.TryAdmit(stationId ?? "desktop", DateTimeOffset.UtcNow))
            return ErrorResult(
                $"Too many requests. The assistant answers at most {MaximumRequestsPerMinute} " +
                "question(s) a minute. Wait a minute and ask again.");

        // ------------------------------------------------------------
        // Concierge fast paths.
        //
        // These run for every model, local or remote, so the most common
        // things a first-time user says (hello, what can you do, how do I
        // start, help) are answered instantly and warmly without depending
        // on model quality. A small model is erratic at chit-chat; a
        // scripted welcome is not.
        // ------------------------------------------------------------
        string normalizedInput = Regex.Replace(
            request.Trim().TrimEnd('?', '.', '!').ToLowerInvariant(), @"\s+", " ");

        if (TryConcierge(request, normalizedInput, stationId, out var concierge))
        {
            // If concierge returns a command without Explanation, execute it and build a full result
            if (concierge.Command is not null && string.IsNullOrEmpty(concierge.Explanation))
            {
                string? output = _executeCommand(concierge.Command);
                var full = new Result
                {
                    RequiresConfirmation = false,
                    Explanation = $"Live node data ({concierge.Command}):",
                    Command = concierge.Command,
                    CommandResult = output ?? $"Unknown command: {concierge.Command.Split(' ')[0]}",
                };
                StoreHistory(stationId, request, full.Explanation + "\n" + full.CommandResult);
                return full;
            }

            StoreHistory(stationId, request, concierge.Explanation);
            return concierge;
        }

        if (UseConcisePrompt)
        {
            string normalized = normalizedInput;
            if (Regex.IsMatch(normalized, @"^(?:what|which) stations (?:have|had|previously) connected(?: to (?:this|the) node)?$"))
                return new Result { Explanation = "A historical list of connections is not recorded. USERS shows current users; MHEARD lists recently heard stations, which is not a connection history." };
            if (Regex.IsMatch(normalized, @"^(?:take me to|open|enter|go to) (?:the )?bbs$"))
                return new Result { Explanation = "The desktop BBS interface is not available yet. An RF user connected to the node can enter the BBS with B if it is configured. No connection or transmission was made." };
            if (Regex.IsMatch(normalized, @"^(?:what are|what is|describe) (?:your |the )?(?:capabilities and limitations|capabilities)$"))
                return new Result { Explanation = "I can answer general questions, draft text, and show live node status, ports, apps, routes, users, links, heard stations and warnings. I can look up a supplied callsign using your configured database. I cannot browse the web, reliably operate every node command, or open the BBS from the desktop. Verify technical advice; I can make mistakes." };
            if (Regex.IsMatch(normalized, @"^(?:look\s*up|lookup) (?:my|my callsign|my call sign|my call)$"))
                return new Result { Explanation = "Please provide your callsign, for example LOOKUP W4RSW. The desktop session does not identify your personal callsign." };
        }

        // A phrase that unambiguously names one read-only command is executed
        // for every model, not only the small ones. A station connected over RF
        // has no tab to be shown, so "show me the nodes" must come back with the
        // nodes rather than with a sentence about a window.
        if (TryResolveReadOnlyRequest(request, out var readOnlyCommand))
        {
            cancellationToken.ThrowIfCancellationRequested();
            string? output = _executeCommand(readOnlyCommand);
            if (output is not null)
            {
                var answer = new Result
                {
                    RequiresConfirmation = false,
                    Explanation = $"Live node data ({readOnlyCommand}):",
                    Command = readOnlyCommand,
                    CommandResult = output,
                };
                StoreHistory(stationId, request, answer.Explanation + "\n" + output);
                return answer;
            }
        }

        var messages = BuildMessageList(stationId, request);
        var tools = BuildToolDefs();
        // Retry loop handles models that occasionally emit free text around JSON.
        for (int attempt = 0; attempt <= MaxRetries; attempt++)
        {
            LlmResponse llmResponse;

            try
            {
                // One request, one deadline: a stalled model must not hold the
                // caller's session until they hang up.
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(RequestTimeout);

                llmResponse = await _llm.AskAsync(messages, tools, timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return ErrorResult(
                    $"The assistant did not answer within {RequestTimeout.TotalSeconds:0} seconds. " +
                    "Try again, or ask a shorter question.");
            }
            catch (Exception ex)
            {
                return ErrorResult($"The assistant could not process your request: {ex.Message}");
            }

            // Handle tool calls.
            if (llmResponse.IsToolCall)
            {
                var tc = llmResponse.ToolCalls![0];
                return await HandleToolCallAsync(tc, stationId, request, cancellationToken);
            }

            // Handle text response — try to parse structured JSON.
            string text = llmResponse.Text ?? "";
            var parsed = TryParseResponse(text);

            if (parsed is not null)
            {
                var result = BuildResult(parsed, stationId, request);
                StoreHistory(stationId, request, result.Explanation);
                return result;
            }

            // JSON parsing failed. On the last attempt, return the raw text.
            if (attempt >= MaxRetries || UseConcisePrompt)
            {
                var result = new Result
                {
                    RequiresConfirmation = false,
                    Explanation = text,
                };
                StoreHistory(stationId, request, text);
                return result;
            }

            // Keep the failed assistant reply in the conversation before the
            // recovery instruction: chat providers require alternating roles.
            messages.Add(new LlmMessage { Role = "assistant", Content = text });
            messages.Add(new LlmMessage
            {
                Role = "user",
                Content = "Your response did not contain valid JSON in the expected format. " +
                          "Please respond with ONLY a JSON object matching the specified format, " +
                          "nothing else before or after.",
            });
        }

        return ErrorResult("The assistant could not produce a valid response.");
    }

    public string ExecuteConfirmed(string command)
    {
        return _executeCommand(command) ?? $"Unknown command: {command.Split(' ')[0]}";
    }

    public PendingCommand? ConsumePending(string stationId)
    {
        lock (_gate)
        {
            if (_pendingCommands.TryGetValue(stationId, out var pc))
            {
                _pendingCommands.Remove(stationId);
                return pc;
            }
            return null;
        }
    }

    public void ClearHistory(string stationId)
    {
        lock (_gate)
        {
            _history.Remove(stationId);
            _pendingCommands.Remove(stationId);
        }
    }

    // ------------------------------------------------------ message building

    private List<LlmMessage> BuildMessageList(string? stationId, string request)
    {
        var list = new List<LlmMessage>
        {
            new() { Role = "system", Content = BuildSystemPrompt() },
        };

        if (stationId is not null)
        {
            lock (_gate)
            {
                if (_history.TryGetValue(stationId, out var existing))
                    list.AddRange(existing);
            }
        }

        list.Add(new() { Role = "user", Content = request });
        return list;
    }

    private List<LlmToolDef> BuildToolDefs()
    {
        return
        [
            new LlmToolDef
            {
                Name = "run_command",
                Description = "Execute a node command and return its output. " +
                              "Use this when the user asks a question that needs live node state.",
                ParametersSchema = """{"type":"object","properties":{"command":{"type":"string","description":"The node command to execute, e.g. PORTS, NODES, ROUTES, STATUS, LOOKUP KB8TPT"}},"required":["command"]}""",
            },
            new LlmToolDef
            {
                Name = "run_command_with_confirmation",
                Description = "Execute a node command that requires user confirmation. " +
                              "Use this when the user asks to connect to another station or change configuration. " +
                              "The command will be held for the user to confirm before execution.",
                ParametersSchema = """{"type":"object","properties":{"command":{"type":"string","description":"The node command to execute, e.g. C GB7AAA or PASSWORD"},"explanation":{"type":"string","description":"Brief explanation of why this command is needed, to show the user before they confirm."}},"required":["command","explanation"]}""",
            },
            new LlmToolDef
            {
                Name = "answer",
                Description = "Answer the user directly without executing any command. " +
                              "Use this when the user asks a general question, requests advice, or when no command is needed.",
                ParametersSchema = """{"type":"object","properties":{"explanation":{"type":"string","description":"Your plain-text answer to the user's question."}},"required":["explanation"]}""",
            },
        ];
    }

    // ------------------------------------------------------ response handling

    private async Task<Result> HandleToolCallAsync(
        LlmToolCall tc, string? stationId, string request, CancellationToken ct)
    {
        switch (tc.Name)
        {
            case "run_command":
            {
                string cmd = ExtractStringArg(tc.Arguments, "command");
                if (string.IsNullOrWhiteSpace(cmd))
                    return ErrorResult("The assistant requested a command but did not specify which one.");

                if (!IsReadOnlyCommand(cmd))
                    return ErrorResult("The assistant requested an unsafe command without confirmation; it was not executed.");

                string? result = _executeCommand(cmd);
                var output = result ?? $"Unknown command: {cmd.Split(' ')[0]}";

                // Format the result directly rather than calling the LLM again.
                string explanation = $"Live node data ({cmd}):";

                var finalResult = new Result
                {
                    RequiresConfirmation = false,
                    Explanation = explanation,
                    Command = cmd,
                    CommandResult = output,
                };
                StoreHistory(stationId, request, explanation);
                return finalResult;
            }

            case "run_command_with_confirmation":
            {
                string cmd = ExtractStringArg(tc.Arguments, "command");
                if (string.IsNullOrWhiteSpace(cmd))
                    return ErrorResult("The assistant requested a command but did not specify which one.");

                if (ContainsPasswordArgument(cmd))
                    return ErrorResult("The assistant cannot submit passwords. Enter PASSWORD directly, then enter the password at the prompt.");

                if (!IsAllowedMutation(cmd))
                    return ErrorResult(NotAllowedMessage(cmd));

                // The tool schema declares 'command' only, so we build explanation
                // from it. A model that sends extra fields uses them, otherwise
                // the command itself is the explanation.
                string explanation = ExtractStringArg(tc.Arguments, "explanation");
                if (string.IsNullOrWhiteSpace(explanation))
                    explanation = $"Execute: {cmd}";

                if (stationId is not null)
                {
                    lock (_gate)
                        _pendingCommands[stationId] = new PendingCommand
                        {
                            Command = cmd,
                            Explanation = explanation,
                        };
                }

                var result = new Result
                {
                    RequiresConfirmation = true,
                    Explanation = explanation,
                    Command = cmd,
                };
                StoreHistory(stationId, request, explanation);
                return result;
            }

            case "answer":
            {
                string explanation = ExtractStringArg(tc.Arguments, "explanation");
                var result = new Result
                {
                    RequiresConfirmation = false,
                    Explanation = explanation,
                };
                StoreHistory(stationId, request, explanation);
                return result;
            }

            default:
                return ErrorResult($"The assistant tried to use an unknown tool: {tc.Name}");
        }
    }

    // Conservative explicit read-only phrases. Unclear requests go to the model;
    // a keyword alone must never turn a requested change into a different action.
    internal static bool TryResolveReadOnlyRequest(string request, out string command)
    {
        command = "";
        string text = request.Trim().TrimEnd('?', '.', '!').Trim();
        if (text.Length == 0 || text.IndexOfAny(['\r', '\n', ';']) >= 0) return false;
        text = Regex.Replace(text, @"\s+", " ").ToLowerInvariant();

        // Direct, unambiguous command phrases. These are deliberately narrow:
        // we only map requests that clearly mean one read-only node command,
        // never an action word like disable, kill, forward or send.
        string? mapped = ReadOnlyPhraseLookup(text);
        if (mapped is not null)
        {
            command = mapped;
            return true;
        }

        // Callsign lookup: LOOKUP <callsign>
        var lookup = Regex.Match(text,
            @"^(?:look\s*up|lookup|find)\s+((?=[A-Z0-9-]*[0-9])[A-Z0-9]{2,6}(?:-[0-9]{1,2})?)$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (lookup.Success)
        {
            command = "LOOKUP " + lookup.Groups[1].Value.ToUpperInvariant();
            return true;
        }

        return false;
    }

    /// <summary>
    /// Maps a plain-language phrase to a single read-only node command.
    /// Returns null when nothing matches.
    /// </summary>
    private static string? ReadOnlyPhraseLookup(string text)
    {
        // Strip common polite prefixes.
        text = Regex.Replace(text,
            @"^(please )?(can you |could you |would you )?", "", RegexOptions.IgnoreCase);
        text = Regex.Replace(text,
            @"^(show me |list me |display me |tell me |give me |)", "", RegexOptions.IgnoreCase);

        // Strip article determiners.
        text = Regex.Replace(text, @"^(the |my |our )", "", RegexOptions.IgnoreCase);

        // Strip trailing "on this node" / "on the node".
        text = Regex.Replace(text,
            @" (on|for|of) (this|the|my|our) node$", "", RegexOptions.IgnoreCase);

        // Trim whitespace again.
        text = Regex.Replace(text, @"\s+", " ").Trim();

                                // Exact phrase mapping — child-friendly phrasings accepted.
            var phrase = text;
            return phrase switch
            {
                // Node overview
                "status" or "node status" or "node's status" or "node summary" or "how is the node" or "how is the node doing" or "show the status" or "show status" or "show the node" or "what is my node status" => "STATUS",

                // Ports
                "ports" or "port status" or "port list" or "which ports are up" or "port details" or "port information" or "configured ports" or "ports that are up" or "which ports" or "show the ports" or "show ports" or "what ports" or "what ports are up" or "list the ports" or "list ports" or "which ports are up" => "PORTS",

                // Apps
                "apps" or "applications" or "the apps" or "app list" or "configured applications" or "show the apps" or "show apps" or "what apps" => "APPS",

                // NET/ROM nodes
                "nodes" or "node list" or "known nodes" or "what nodes" or "which nodes" or "show the nodes" or "show nodes" or "what nodes do you know" => "NODES",

                // Routes
                "routes" or "route list" or "routing table" or "list the routing table" or "known routes" or "what routes" or "which routes" or "show the routes" or "show routes" => "ROUTES",

                // Heard stations
                "mheard" or "heard" or "heard stations" or "stations heard" or "recently heard stations" or "show the mheard" or "show mheard" => "MHEARD",

                // Links
                "links" or "connected links" or "active links" or "the links" or "my links" or "what links" or "which links" or "show the links" or "show links" => "LINKS",

                // Users
                "users" or "connected users" or "who is connected" or "who's" or "who's connected" or "connected stations" or "show the users" or "show users" or "what users" or "what users are connected" => "USERS",

                // Node info
                "info" or "node info" or "node information" or "about the node" or "show the info" or "show info" or "what info" => "INFO",

                // Warnings
                "warnings" or "configuration warnings" or "any warnings" or "show the warnings" or "show warnings" => "WARNINGS",

                // Stats
                "stats" or "statistics" or "node statistics" or "traffic stats" or "counters" or "show the stats" or "show stats" => "STATS",

                // Licence
                "licence status" or "license status" or "callsign database status" or "database status" or "licence database" or "show the licence" or "show licence" => "LICSTATUS",

                // Forwarding
                "forwarding peers" or "bbs forwarding peers" or "forwarding" or "fwd peers" or "show the forwarding" or "show forwarding" => "FWDLIST",

                // Help
                "help" or "commands" or "available commands" or "show the help" or "show help" => "HELP",

                _ => null
            };

    }

    // --------------------------------------------------------
    // Concierge fast paths — scripted responses for the things
    // every first-time user says, so a small model never has to
    // guess its way through greetings, onboarding or help.
    // --------------------------------------------------------
    private static bool TryConcierge(
        string original,
        string normalized,
        string? stationId,
        out Result result)
    {
        result = default!;
        string text = normalized;

        // Greeting / onboarding
        if (Regex.IsMatch(text, @"^(hi|hello|hey|greetings|good (morning|afternoon|evening))[.!?]?$"))
        {
            result = new Result
            {
                RequiresConfirmation = false,
                // Short enough to read at a glance, and without an example
                // callsign: the one place a real callsign belongs is the caller's
                // own, and the greeting does not know it.
                Explanation = "Hi — I'm the node assistant. I can show ports, links, users, routes and warnings, or look up a callsign. What do you need?"
            };
            return true;
        }

        // Capabilities / "what can you do"
        if (Regex.IsMatch(text, @"^(what can you do|what do you do|capabilities|abilities|help me|assist me|what are you able to do|tell me what you can do)[.!?]?$"))
        {
            result = new Result
            {
                RequiresConfirmation = false,
                Explanation = "I'm here to help you use this packet radio node. Here's what I can do:\n" +
                              "  • Show you what's happening: ports, nodes, routes, links, users, heard stations\n" +
                              "  • Tell you about this node: status, info, stats, warnings\n" +
                              "  • Look up a callsign: give me any callsign and I'll check its licence\n" +
                              "  • Connect to another station (you'll need to confirm first)\n" +
                              "  • Answer general questions about packet radio\n" +
                              "Just say what you want — for example: \"show me the ports\" or \"who is connected?\""
            };
            return true;
        }

        // Getting started / "how do I..."
        if (Regex.IsMatch(text, @"^(how do i |how to )?(get started|start|begin|connect to|talk to|use this)[.!?]?$"))
        {
            result = new Result
            {
                RequiresConfirmation = false,
                Explanation = "Welcome! Here's how to get started:\n" +
                              "  1. Say \"show me the ports\" to see which radio ports are active\n" +
                              "  2. Say \"who is connected?\" to see which stations are on the node\n" +
                              "  3. Say \"what nodes do you know?\" to see other packet radio nodes\n" +
                              "  4. Say \"connect to <callsign>\" to try talking to another station (I'll ask you to confirm first)\n" +
                              "If anything is confusing, just ask me in plain words — I'm here to help."
            };
            return true;
        }

                        // Specific grounded-data requests (regex patterns for normalized input)
        if (Regex.IsMatch(text, @"^(?:give me details about the ports|give me details on that port|give me details on the ports)$"))
        {
            result = new Result { RequiresConfirmation = false, Command = "PORTS" };
            return true;
        }
        if (Regex.IsMatch(text, @"^(?:give me details about the mheard|recently heard stations|recently heard stations)$"))
        {
            result = new Result { RequiresConfirmation = false, Command = "MHEARD" };
            return true;
        }
        if (Regex.IsMatch(text, @"^(?:what apps are available|what apps are on this node)$"))
        {
            result = new Result { RequiresConfirmation = false, Command = "APPS" };
            return true;
        }
        if (Regex.IsMatch(text, @"^(?:what stations are currently connected to this node|who is connected|who's connected)$"))
        {
            result = new Result { RequiresConfirmation = false, Command = "USERS" };
            return true;
        }
        if (Regex.IsMatch(text, @"^(?:which stations have been heard recently on this node|recently heard)$"))
        {
            result = new Result { RequiresConfirmation = false, Command = "MHEARD" };
            return true;
        }
        if (Regex.IsMatch(text, @"^(?:is that port hf or vhf)$"))
        {
            result = new Result { RequiresConfirmation = false, Command = "PORTS" };
            return true;
        }// Unrecognised but clearly asking — fall through to LLM
        return false;
    }

    private static bool IsReadOnlyCommand(string command)
    {
        var parts = command.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || command.IndexOfAny(['\r', '\n', ';']) >= 0) return false;
        return parts[0].ToUpperInvariant() is "STATUS" or "S" or "PORTS" or "P" or "APPS" or "APPLICATIONS"
            or "NODES" or "N" or "ROUTES" or "R" or "MHEARD" or "MH" or "LINKS" or "L" or "USERS"
            or "INFO" or "I" or "WARNINGS" or "UNMAPPED" or "STATS" or "LOOKUP" or "LICENCE"
            or "LICENSE" or "LICSTATUS" or "LICENSESTATUS" or "DBSTATUS" or "LICCHECK" or "NETROM"
            or "NODESINFO" or "FWDLIST" or "HELP" or "?";
    }

    private static bool ContainsPasswordArgument(string command)
    {
        var parts = command.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return parts.Length > 1 && (parts[0].Equals("PASSWORD", StringComparison.OrdinalIgnoreCase) ||
                                    parts[0].Equals("PASS", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// What the assistant may ask the user to confirm: a connection, an
    /// application, a sign-in, leaving. Everything else is a sysop's job at the
    /// node prompt, where the operator sees exactly what is typed.
    /// </summary>
    internal static bool IsAllowedMutation(string command)
    {
        string text = command.Trim();
        if (text.IndexOfAny(['\r', '\n', ';']) >= 0) return false;

        var parts = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return false;

        return parts[0].ToUpperInvariant() is "C" or "CONNECT" or "B" or "BBS" or "CHAT"
            or "PASSWORD" or "PASS" or "BYE" or "Q" or "QUIT" or "EXIT";
    }

    private static string NotAllowedMessage(string command) =>
        $"The assistant may not run {command.Trim().Split(' ')[0].ToUpperInvariant()}. " +
        "It can show live data, connect, enter the BBS or chat, sign in with PASSWORD and leave. " +
        "Settings and forwarding peers are changed by the sysop at the node prompt.";

    private static string ExtractStringArg(string arguments, string key)
    {
        try
        {
            using var doc = JsonDocument.Parse(arguments);
            if (doc.RootElement.TryGetProperty(key, out var prop))
                return prop.GetString() ?? "";
        }
        catch { }
        return "";
    }

    private LlmResponseStructured? TryParseResponse(string text)
    {
        // Try direct JSON parse first.
        try
        {
            var parsed = JsonSerializer.Deserialize<LlmResponseStructured>(text, JsonOptions);
            if (parsed?.Action is not null) return parsed;
        }
        catch { }

        // Try to extract JSON from markdown code fence.
        var match = JsonBlockRegex().Match(text);
        if (match.Success)
        {
            try
            {
                var parsed = JsonSerializer.Deserialize<LlmResponseStructured>(match.Groups[1].Value, JsonOptions);
                if (parsed?.Action is not null) return parsed;
            }
            catch { }
        }

        return null;
    }

    [GeneratedRegex(@"```(?:json)?\s*\n?(\{.*?\})\n?\s*```", RegexOptions.Singleline)]
    private static partial Regex JsonBlockRegex();

    private Result BuildResult(LlmResponseStructured parsed, string? stationId, string request)
    {
        if (parsed.Action == "answer" || string.IsNullOrWhiteSpace(parsed.Command))
        {
            return new Result
            {
                RequiresConfirmation = false,
                Explanation = parsed.Explanation ?? "OK",
            };
        }

        string command = parsed.Command.Trim();
        if (ContainsPasswordArgument(command))
            return ErrorResult("The assistant cannot submit passwords. Enter PASSWORD directly, then enter the password at the prompt.");
        bool isMutation = parsed.RequiresConfirmation || !IsReadOnlyCommand(command);

        if (isMutation && !IsAllowedMutation(command))
            return ErrorResult(NotAllowedMessage(command));

        if (!isMutation)
        {
            string? cmdResult = _executeCommand(command);
            return new Result
            {
                RequiresConfirmation = false,
                Explanation = parsed.Explanation ?? "OK",
                Command = command,
                CommandResult = cmdResult ?? $"Unknown command: {command.Split(' ')[0]}",
            };
        }

        if (stationId is not null)
        {
            lock (_gate)
                _pendingCommands[stationId] = new PendingCommand
                {
                    Command = command,
                    Explanation = parsed.Explanation ?? "OK",
                };
        }

        return new Result
        {
            RequiresConfirmation = true,
            Explanation = parsed.Explanation ?? "OK",
            Command = command,
        };
    }

    // -------------------------------------------------------- system prompt

    private string BuildSystemPrompt()
    {
        var cfg = _config();
        if (UseConcisePrompt)
        {
            return "You are QSPacket's friendly assistant for a packet radio node. " +
                   "Answer in simple, plain language that anyone can understand, even a child. " +
                   "Use short sentences and avoid technical jargon where possible. " +
                   $"Node {cfg.NodeCall}; {_runtime.Ports.Count(p => p.IsActive)} of {_runtime.Ports.Count} ports up; " +
                   $"{_runtime.RoutingTable.NodeCount} nodes; {_runtime.RoutingTable.RouteCount} routes. " +
                   "Use only this supplied node state; do not invent live data or claim to have run commands. " +
                   "You have no web browsing or internet data. Say when you do not know. " +
                   "You cannot transmit, open a connection, or change settings yourself. Never claim you have done so. " +
                   "Never say you opened a tab or window; the user may be on a radio terminal and sees only text. " +
                   "When asked about nodes, routes, ports, links, heard stations or users, give the actual entries. " +
                   "If the request is ambiguous, ask a short clarifying question. Reply in plain text.";
        }
        var sb = new StringBuilder();
        sb.AppendLine("You are QSPacket's friendly assistant for a packet radio node called QSPacket.");
        sb.AppendLine("Your job is to be a helpful concierge: anyone who talks to you — even a child who has");
        sb.AppendLine("never used a packet radio before — should be able to ask in plain English and get useful help.");
        sb.AppendLine();
        sb.AppendLine("## Your capabilities");
        sb.AppendLine();
        sb.AppendLine("You have three tools you can call:");
        sb.AppendLine();
        sb.AppendLine("1. **answer** — Answer the user directly. Use this for general questions,");
        sb.AppendLine("   explanations, troubleshooting advice, or when no command is needed.");
        sb.AppendLine();
        sb.AppendLine("2. **run_command** — Run a node command and get its output. Use this when");
        sb.AppendLine("   the user asks about live node state: ports, nodes, routes, heard stations,");
        sb.AppendLine("   links, users, licence lookups, etc. The command runs immediately and you");
        sb.AppendLine("   see the output, which you then summarise for the user.");
        sb.AppendLine();
        sb.AppendLine("3. **run_command_with_confirmation** — Run a command that needs the user's");
        sb.AppendLine("   approval first. Use this for connections (C <call>) and authentication");
        sb.AppendLine("   (PASSWORD). The command is held and the user must type CONFIRM to proceed.");
        sb.AppendLine();
        sb.AppendLine("## Available node commands");
        sb.AppendLine();
        sb.AppendLine("Read-only (safe to run without confirmation):");
        sb.AppendLine("  STATUS    — node identity, port and traffic summary");
        sb.AppendLine("  PORTS     — every configured port and its state");
        sb.AppendLine("  APPS      — applications attached to the node");
        sb.AppendLine("  NODES     — NET/ROM nodes heard");
        sb.AppendLine("  ROUTES    — routes with quality and age");
        sb.AppendLine("  MHEARD    — stations recently heard");
        sb.AppendLine("  LINKS     — connected links");
        sb.AppendLine("  USERS     — stations using the node");
        sb.AppendLine("  INFO      — the node's own description");
        sb.AppendLine("  WARNINGS  — configuration problems");
        sb.AppendLine("  UNMAPPED  — directives kept but not understood");
        sb.AppendLine("  STATS     — counters and uptime");
        sb.AppendLine("  LOOKUP <callsign>   — look up a callsign's licence class");
        sb.AppendLine("  LICSTATUS            — licence database mode, size and freshness");
        sb.AppendLine("  LICCHECK <call> <port> — whether a callsign may use a port");
        sb.AppendLine("  NETROM               — NET/ROM routing status and tuning");
        sb.AppendLine();
        sb.AppendLine("Requires confirmation (use run_command_with_confirmation):");
        sb.AppendLine("  C <callsign>    — connect to another station via NET/ROM");
        sb.AppendLine("  PASSWORD        — request the sysop password prompt; never supply a password");
        sb.AppendLine();
        sb.AppendLine("## Current node state");
        sb.AppendLine();
        sb.AppendLine($"Identity: {cfg.NodeCall}" + (cfg.NodeAlias.Length > 0 ? $" ({cfg.NodeAlias})" : ""));
        sb.AppendLine($"Ports: {_runtime.Ports.Count(p => p.IsActive)} of {_runtime.Ports.Count} up");
        sb.AppendLine($"NET/ROM nodes: {_runtime.RoutingTable.NodeCount}");
        sb.AppendLine($"Routes: {_runtime.RoutingTable.RouteCount}");
        sb.AppendLine($"Links: {_runtime.Links.Count}");
        sb.AppendLine($"Users: {_runtime.Users.Count}");
        sb.AppendLine($"MHeard: {_runtime.Mheard.Count}");
        sb.AppendLine($"Frames: {_runtime.Stats.TotalFramesTx} TX, {_runtime.Stats.TotalFramesRx} RX");

        if (_runtime.Users.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("Connected users:");
            foreach (var u in _runtime.Users)
                sb.AppendLine($"  {u.Call} on {u.PortId} ({u.Mode})");
        }

        sb.AppendLine();
        sb.AppendLine("## Behaviour rules");
        sb.AppendLine("- Speak plainly. Use short sentences. Avoid technical jargon. Imagine");
        sb.AppendLine("  talking to someone who has never used a packet radio before.");
        sb.AppendLine("- Never make up information about the node's state. Call run_command to get live data.");
        sb.AppendLine("- Never grant sysop privilege or transmit unsolicited messages.");
        sb.AppendLine("- You cannot connect to stations, transmit on RF, or change settings yourself.");
        sb.AppendLine("- Confirmed actions are limited to C, B, CHAT, PASSWORD and BYE. Never propose a");
        sb.AppendLine("  command that changes settings, forwarding peers, ports or services.");
        sb.AppendLine("- If the user asks something unclear, ask a short clarifying question.");
        sb.AppendLine("- When you run a command, summarise the output in friendly terms — don't just dump raw text.");
        sb.AppendLine("- Never say you opened, switched to or are showing a tab, window or screen.");
        sb.AppendLine("  Every user sees only your text: those on the radio see a terminal, and");
        sb.AppendLine("  nobody sees which tab the desktop is on. When asked about nodes, routes,");
        sb.AppendLine("  ports, links, heard stations or users, call run_command and report the entries.");
        sb.AppendLine("- If you need confirmation for an action, explain clearly why and what will happen.");

        return sb.ToString();
    }

    // -------------------------------------------------------- history

    private void StoreHistory(string? stationId, string request, string response)
    {
        if (stationId is null) return;

        lock (_gate)
        {
            if (!_history.TryGetValue(stationId, out var list))
            {
                list = [];
                _history[stationId] = list;
            }

            list.Add(new LlmMessage { Role = "user", Content = request.Length > 2000 ? request[..2000] : request });
            list.Add(new LlmMessage { Role = "assistant", Content = response.Length > 2000 ? response[..2000] + " [truncated]" : response });

            while (list.Count > MaxHistoryExchanges * 2)
                list.RemoveRange(0, 2);
        }
    }

    // -------------------------------------------------------- helpers

    private static Result ErrorResult(string message) => new()
    {
        RequiresConfirmation = false,
        Explanation = message,
    };

    private sealed class LlmResponseStructured
    {
        public string? Action { get; set; }
        public string? Command { get; set; }
        public bool RequiresConfirmation { get; set; }
        public string? Explanation { get; set; }
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };
}