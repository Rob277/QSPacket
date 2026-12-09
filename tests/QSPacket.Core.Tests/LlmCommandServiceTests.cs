using QSPacket.Core.Config;
using QSPacket.Core.Node;
using QSPacket.Core.Services;
using Xunit;

namespace QSPacket.Core.Tests;

public sealed class LlmCommandServiceTests
{
    private readonly NodeRuntime _runtime = new();
    private readonly QspacketConfig _config = new()
    {
        NodeCall = "GB7TST",
        NodeAlias = "TSTNOD",
    };

    private sealed class StubLlm : ILlmProvider
    {
        public bool IsAvailable => true;
        public LlmResponse? NextResponse { get; set; }
        public Exception? ThrowOnCall { private get; set; }
        public Func<IReadOnlyList<LlmMessage>, IReadOnlyList<LlmToolDef>?, CancellationToken, Task<LlmResponse>>? AskCallback { private get; set; }

        public void Dispose() { }

        Task<LlmResponse> ILlmProvider.AskAsync(
            IReadOnlyList<LlmMessage> messages,
            IReadOnlyList<LlmToolDef>? tools,
            CancellationToken cancellationToken)
        {
            if (ThrowOnCall is not null) throw ThrowOnCall;
            if (AskCallback is not null) return AskCallback(messages, tools, cancellationToken);
            return Task.FromResult(NextResponse ?? new LlmResponse { Text = "" });
        }
    }

    private static LlmResponse Answer(string text) => new() { Text = text };
    private static LlmResponse ToolCall(string name, string args) => new()
    {
        ToolCalls = [new LlmToolCall { Name = name, Arguments = args }],
    };
    private static LlmResponse AnswerTool(string explanation) =>
        ToolCall("answer", $$"""{"explanation":"{{explanation}}"}""");
    private static LlmResponse CommandTool(string command, string explanation) =>
        ToolCall("run_command", $$"""{"command":"{{command}}","explanation":"{{explanation}}"}""");
    private static LlmResponse CommandWithConfirmTool(string command, string explanation) =>
        ToolCall("run_command_with_confirmation", $$"""{"command":"{{command}}","explanation":"{{explanation}}"}""");

    [Fact]
    public async Task AnswerTool_ReturnsExplanationAsDirectAnswer()
    {
        var llm = new StubLlm { NextResponse = AnswerTool("There are no ports configured on this node yet.") };
        var service = new LlmCommandService(llm, () => _config, _runtime, _ => null);
        var result = await service.ProcessAsync("show me the ports");

        Assert.False(result.RequiresConfirmation);
        Assert.True(result.IsDirectAnswer);
        Assert.Contains("no ports configured", result.Explanation);
        Assert.Null(result.Command);
    }

    [Fact]
    public async Task CommandTool_ExecutesImmediately()
    {
        var llm = new StubLlm { NextResponse = CommandTool("PORTS", "Showing the ports.") };
        var service = new LlmCommandService(llm, () => _config, _runtime, cmd =>
            cmd == "PORTS" ? "Port 1 (2m)  UP" : null);

        var result = await service.ProcessAsync("show ports");

        Assert.False(result.RequiresConfirmation);
        Assert.Equal("PORTS", result.Command);
        Assert.NotNull(result.CommandResult);
    }

    [Fact]
    public async Task CommandWithConfirmationTool_RequiresConfirmation()
    {
        var llm = new StubLlm { NextResponse = CommandWithConfirmTool("C GB7AAA", "Connecting to GB7AAA.") };
        var service = new LlmCommandService(llm, () => _config, _runtime, _ => null);
        var result = await service.ProcessAsync("connect to GB7AAA");

        Assert.True(result.RequiresConfirmation);
        Assert.Equal("C GB7AAA", result.Command);
        Assert.Null(result.CommandResult);
    }

    [Fact]
    public async Task ConfirmedMutation_ExecutesAndReturnsResult()
    {
        var llm = new StubLlm { NextResponse = Answer("") };
        bool executed = false;

        var service = new LlmCommandService(llm, () => _config, _runtime, cmd =>
        {
            executed = true;
            Assert.Equal("PASSWORD secret", cmd);
            return "You are now sysop.";
        });

        string result = service.ExecuteConfirmed("PASSWORD secret");
        Assert.True(executed);
        Assert.Equal("You are now sysop.", result);
    }

    [Fact]
    public async Task MalformedJson_ExtractsFromCodeFence()
    {
        var llm = new StubLlm
        {
            NextResponse = Answer("Here is the info:\n```json\n{\"action\":\"answer\",\"explanation\":\"Ports are fine.\"}\n```"),
        };
        var service = new LlmCommandService(llm, () => _config, _runtime, _ => null);
        var result = await service.ProcessAsync("how are the ports?");

        Assert.False(result.RequiresConfirmation);
        Assert.True(result.IsDirectAnswer);
        Assert.Contains("Ports are fine", result.Explanation);
    }

    [Fact]
    public async Task MalformedJson_FallsBackToRawResponse()
    {
        var llm = new StubLlm { NextResponse = Answer("I don't understand the question.") };
        var service = new LlmCommandService(llm, () => _config, _runtime, _ => null);
        var result = await service.ProcessAsync("what?");

        Assert.False(result.RequiresConfirmation);
        Assert.True(result.IsDirectAnswer);
        Assert.Equal("I don't understand the question.", result.Explanation);
    }

    [Fact]
    public async Task ProviderError_ReturnsErrorMessage()
    {
        var llm = new StubLlm { ThrowOnCall = new InvalidOperationException("connection refused") };
        var service = new LlmCommandService(llm, () => _config, _runtime, _ => null);
        var result = await service.ProcessAsync("help me please");

        Assert.False(result.RequiresConfirmation);
        Assert.Contains("could not process", result.Explanation);
        Assert.Contains("connection refused", result.Explanation);
    }

    [Fact]
    public async Task SystemPromptContainsNodeState()
    {
        string? captured = null;
        var llm = new StubLlm
        {
            AskCallback = (msgs, _, _) =>
            {
                captured = string.Join("\n", msgs.Select(m => $"{m.Role}: {m.Content}"));
                return Task.FromResult(AnswerTool("ok"));
            },
        };

        var service = new LlmCommandService(llm, () => _config, _runtime, _ => null);
        await service.ProcessAsync("status");

        Assert.NotNull(captured);
        Assert.Contains("GB7TST", captured);
        Assert.Contains("TSTNOD", captured);
    }

    [Fact]
    public async Task ConversationHistory_IsIncluded()
    {
        var prompts = new List<string>();
        var llm = new StubLlm
        {
            AskCallback = (msgs, _, _) =>
            {
                prompts.Add(string.Join("\n", msgs.Select(m => $"{m.Role}: {m.Content}")));
                return Task.FromResult(AnswerTool("done"));
            },
        };

        var service = new LlmCommandService(llm, () => _config, _runtime, _ => null);
        await service.ProcessAsync("aardvark", stationId: "GB7AAA");
        await service.ProcessAsync("second", stationId: "GB7AAA");

        Assert.Equal(2, prompts.Count);
        Assert.Contains("first", prompts[1]);
        Assert.Contains("done", prompts[1]);
    }

    [Fact]
    public async Task PerStationHistory_IsSeparate()
    {
        var prompts = new List<string>();
        var llm = new StubLlm
        {
            AskCallback = (msgs, _, _) =>
            {
                prompts.Add(string.Join("\n", msgs.Select(m => $"{m.Role}: {m.Content}")));
                return Task.FromResult(AnswerTool("ok"));
            },
        };

        var service = new LlmCommandService(llm, () => _config, _runtime, _ => null);
        await service.ProcessAsync("question for A", stationId: "GB7AAA");
        await service.ProcessAsync("question for B", stationId: "GB7BBB");

        Assert.DoesNotContain("question for A", prompts[1]);
    }

    [Fact]
    public async Task PendingCommand_IsStoredAndConsumedPerStation()
    {
        var llm = new StubLlm { NextResponse = CommandWithConfirmTool("C GB7AAA", "Connecting.") };
        var service = new LlmCommandService(llm, () => _config, _runtime, _ => null);

        var result = await service.ProcessAsync("connect to AAA", stationId: "GB7BBB");
        Assert.True(result.RequiresConfirmation);

        var pending = service.ConsumePending("GB7BBB");
        Assert.NotNull(pending);
        Assert.Equal("C GB7AAA", pending.Command);

        Assert.Null(service.ConsumePending("GB7AAA"));
        Assert.Null(service.ConsumePending("GB7BBB"));
    }

    [Fact]
    public async Task ClearHistory_RemovesPastConversation()
    {
        var prompts = new List<string>();
        var llm = new StubLlm
        {
            AskCallback = (msgs, _, _) =>
            {
                prompts.Add(string.Join("\n", msgs.Select(m => $"{m.Role}: {m.Content}")));
                return Task.FromResult(AnswerTool("ok"));
            },
        };

        var service = new LlmCommandService(llm, () => _config, _runtime, _ => null);
        await service.ProcessAsync("aardvark", stationId: "GB7AAA");
        service.ClearHistory("GB7AAA");
        await service.ProcessAsync("second", stationId: "GB7AAA");

        Assert.DoesNotContain("aardvark", prompts[1]);
    }

    [Fact]
    public async Task UnconfirmedToolCannotRunMutatingCommand()
    {
        bool executed = false;
        var llm = new StubLlm { NextResponse = CommandTool("FWDALL", "Forward") };
        var service = new LlmCommandService(llm, () => _config, _runtime, _ => { executed = true; return "ok"; });
        var result = await service.ProcessAsync("forward mail", "console");
        Assert.False(executed);
        Assert.Contains("not executed", result.Explanation);
    }

    [Theory]
    [InlineData("show me the ports", "PORTS")]
    [InlineData("what is my node status?", "STATUS")]
    [InlineData("list the routing table", "ROUTES")]
    [InlineData("show warnings", "WARNINGS")]
    [InlineData("look up W1ABC", "LOOKUP W1ABC")]
    public async Task LocalLiveNodeQueriesExecuteReadOnlyImmediately(string request, string expected)
    {
        var llm = new StubLlm { ThrowOnCall = new InvalidOperationException("model should not run") };
        var service = new LlmCommandService(llm, () => _config, _runtime, c => c == expected ? "LIVE DATA" : null) { UseConcisePrompt = true };
        var result = await service.ProcessAsync(request, "console");
        Assert.False(result.RequiresConfirmation);
        Assert.Equal(expected, result.Command);
        Assert.Equal("LIVE DATA", result.CommandResult);
    }

    [Theory]
    [InlineData("disable the ports")]
    [InlineData("show the ports and disable them")]
    [InlineData("how do ports work?")]
    [InlineData("look up W1ABC; FWDALL")]
    public async Task LocalAmbiguousAndMutatingRequestsNeverExecuteCommand(string request)
    {
        bool executed = false;
        var llm = new StubLlm { NextResponse = Answer("I cannot do that.") };
        var service = new LlmCommandService(llm, () => _config, _runtime, _ => { executed = true; return ""; }) { UseConcisePrompt = true };
        await service.ProcessAsync(request, "console");
        Assert.False(executed);
    }

    [Theory]
    [InlineData("show me ports on this node", "PORTS")]
    [InlineData("give me details on the ports", "PORTS")]
    [InlineData("give me details on that port", "PORTS")]
    [InlineData("is that port hf or vhf", "PORTS")]
    [InlineData("what stations are currently connected to this node", "USERS")]
    [InlineData("what apps are on this node", "APPS")]
    public async Task TranscriptQuestionsUseLiveData(string input, string command)
    {
        var service = new LlmCommandService(new StubLlm { ThrowOnCall = new Exception("model invoked") }, () => _config, _runtime,
            cmd => cmd == command ? "actual data" : null) { UseConcisePrompt = true };
        var result = await service.ProcessAsync(input, "console");
        Assert.Equal(command, result.Command);
        Assert.Equal("actual data", result.CommandResult);
        Assert.False(result.RequiresConfirmation);
    }

    [Theory]
    [InlineData("what stations have connected to this node", "not recorded")]
    [InlineData("take me to the bbs", "not available")]
    [InlineData("lookup my callsign", "provide your callsign")]
    public async Task MissingCapabilitiesAreNotInvented(string input, string expected)
    {
        var service = new LlmCommandService(new StubLlm { ThrowOnCall = new Exception("model invoked") }, () => _config, _runtime,
            _ => throw new Exception("command executed")) { UseConcisePrompt = true };
        var result = await service.ProcessAsync(input, "console");
        Assert.Contains(expected, result.Explanation, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("Could you show me the ports on this node?", "PORTS")]
    [InlineData("which stations have been heard recently on this node?", "MHEARD")]
    [InlineData("who is connected?", "USERS")]
    [InlineData("what apps are available?", "APPS")]
    [InlineData("tell me the routing table", "ROUTES")]
    [InlineData("give me details about the ports", "PORTS")]
    public async Task ConciergeNaturalRequestsUseGroundedData(string input, string command)
    {
        var service = new LlmCommandService(new StubLlm { ThrowOnCall = new Exception("model invoked") }, () => _config, _runtime,
            cmd => cmd == command ? "actual data" : null) { UseConcisePrompt = true };
        var result = await service.ProcessAsync(input, "console");
        Assert.Equal(command, result.Command);
        Assert.Equal("actual data", result.CommandResult);
        Assert.False(result.RequiresConfirmation);
    }

    [Theory]
    [InlineData("show me ports and disable port 1")]
    [InlineData("draft a BBS message about ports")]
    [InlineData("show users; forward all")]
    public async Task ConciergeDoesNotConvertComplexRequestsIntoCommands(string input)
    {
        bool executed = false;
        var service = new LlmCommandService(new StubLlm { NextResponse = Answer("ok") }, () => _config, _runtime,
            _ => { executed = true; return ""; }) { UseConcisePrompt = true };
        await service.ProcessAsync(input, "console");
        Assert.False(executed);
    }

    [Fact]
    public async Task ClearHistoryAlsoDiscardsPendingAction()
    {
        var service = new LlmCommandService(new StubLlm { NextResponse = CommandWithConfirmTool("C GB7AAA", "connect") }, () => _config, _runtime, _ => null);
        await service.ProcessAsync("connect", "GB7BBB");
        service.ClearHistory("GB7BBB");
        Assert.Null(service.ConsumePending("GB7BBB"));
    }

    [Fact]
    public async Task RetriesOnMalformedJson()
    {
        int callCount = 0;
        var llm = new StubLlm
        {
            AskCallback = (messages, _, _) =>
            {
                callCount++;
                // First call returns garbage, second returns valid JSON.
                if (callCount == 1)
                    return Task.FromResult(Answer("not json at all"));
                Assert.Equal(new[] { "system", "user", "assistant", "user" },
                    messages.Select(m => m.Role));
                Assert.Equal("not json at all", messages[^2].Content);
                return Task.FromResult(AnswerTool("got it on retry"));
            },
        };

        var service = new LlmCommandService(llm, () => _config, _runtime, _ => null);
        var result = await service.ProcessAsync("tell me about propagation on 20 metres");

        Assert.Equal(2, callCount);
        Assert.Contains("got it on retry", result.Explanation);
    }

    // ------------------------------------------------------------
    // Concierge behaviour. These must work identically for the local
    // model and a remote one, and must never touch the model at all.
    // ------------------------------------------------------------

    private LlmCommandService ConciergeService(bool concise = true) =>
        new(new StubLlm { ThrowOnCall = new InvalidOperationException("the model must not be called") },
            () => _config, _runtime, c => c == "PORTS" ? "Port 1 UP" : null)
        { UseConcisePrompt = concise };

    [Theory]
    [InlineData("hi")]
    [InlineData("Hello!")]
    [InlineData("hey")]
    [InlineData("greetings")]
    [InlineData("good morning")]
    public async Task Greeting_ReturnsFriendlyWelcomeWithoutTheModel(string input)
    {
        var result = await ConciergeService().ProcessAsync(input, "GB7AAA");

        Assert.False(result.RequiresConfirmation);
        Assert.True(result.IsDirectAnswer);
        Assert.Contains("assistant", result.Explanation, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ReadOnlyPhrase_FetchesLiveDataForRemoteModelToo()
    {
        // UseConcisePrompt == false is the remote-model path. The phrase still
        // has to fetch the list rather than let the model describe a window: a
        // station on RF sees text only, so a reply about a tab is useless.
        var llm = new StubLlm
        {
            AskCallback = (_, _, _) => throw new Exception("the model should not be asked"),
        };

        var service = new LlmCommandService(
            llm, () => _config, _runtime,
            cmd => cmd == "NODES" ? "NODE LIST" : null);

        var result = await service.ProcessAsync("show me the nodes");

        Assert.Equal("NODES", result.Command);
        Assert.Contains("NODE LIST", result.CommandResult);
    }

    [Theory]
    [InlineData("hello")]
    [InlineData("what can you do")]
    [InlineData("help")]
    public async Task Concierge_WorksWithRemoteModelToo(string input)
    {
        // UseConcisePrompt == false is the remote-model path; the fast
        // paths must still fire so a large model is not wasted on chit-chat.
        var result = await ConciergeService(concise: false).ProcessAsync(input, "GB7AAA");

        Assert.False(result.RequiresConfirmation);
        Assert.True(result.IsDirectAnswer);
        Assert.NotEmpty(result.Explanation);
    }

    [Theory]
    [InlineData("what can you do")]
    [InlineData("help me")]
    [InlineData("capabilities")]
    [InlineData("what do you do")]
    public async Task Capabilities_ListsWhatTheAssistantCanDo(string input)
    {
        var result = await ConciergeService().ProcessAsync(input, "GB7AAA");

        Assert.True(result.IsDirectAnswer);
        Assert.Contains("ports", result.Explanation, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("look up", result.Explanation, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("get started")]
    [InlineData("how do i start")]
    [InlineData("how to use this")]
    [InlineData("how to begin")]
    public async Task GettingStarted_GivesGuidedSteps(string input)
    {
        var result = await ConciergeService().ProcessAsync(input, "GB7AAA");

        Assert.True(result.IsDirectAnswer);
        Assert.Contains("show me the ports", result.Explanation, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Concierge_IsRecordedInHistorySoFollowUpsHaveContext()
    {
        var prompts = new List<string>();
        var llm = new StubLlm
        {
            AskCallback = (msgs, _, _) =>
            {
                prompts.Add(string.Join("\n", msgs.Select(m => $"{m.Role}: {m.Content}")));
                return Task.FromResult(AnswerTool("ok"));
            },
        };
        var service = new LlmCommandService(llm, () => _config, _runtime, _ => null);

        await service.ProcessAsync("hello", "GB7AAA");
        await service.ProcessAsync("and what nodes do you know?", "GB7AAA");

        Assert.Single(prompts);
        Assert.Contains("assistant", prompts[0], StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task OrdinaryQuestion_IsNotSwallowedByConcierge()
    {
        // Guards against the concierge becoming a catch-all: a real
        // question must reach the model.
        bool modelCalled = false;
        var llm = new StubLlm
        {
            AskCallback = (_, _, _) =>
            {
                modelCalled = true;
                return Task.FromResult(AnswerTool("Propagation is good today."));
            },
        };
        var service = new LlmCommandService(llm, () => _config, _runtime, _ => null);
        await service.ProcessAsync("why is my signal so weak on 2 metres?", "GB7AAA");

        Assert.True(modelCalled);
    }

    [Theory]
    [InlineData("show me the ports")]
    [InlineData("please list the ports")]
    [InlineData("what ports are up?")]
    [InlineData("which ports")]
    [InlineData("the ports")]
    public async Task ChildFriendlyPortPhrasings_ResolveToPortsCommand(string input)
    {
        var result = await ConciergeService().ProcessAsync(input, "console");

        Assert.Equal("PORTS", result.Command);
        Assert.Equal("Port 1 UP", result.CommandResult);
    }

    [Theory]
    [InlineData("show me the ports", "PORTS")]
    [InlineData("please list the ports", "PORTS")]
    [InlineData("what ports are up", "PORTS")]
    [InlineData("which ports are up", "PORTS")]
    [InlineData("who is connected", "USERS")]
    [InlineData("who's on the node", "USERS")]
    [InlineData("what nodes do you know", "NODES")]
    [InlineData("any warnings", "WARNINGS")]
    [InlineData("show the status", "STATUS")]
    public async Task PlainLanguageQueries_MapToRealCommands(string input, string expected)
    {
        var service = new LlmCommandService(
            new StubLlm { ThrowOnCall = new InvalidOperationException("model must not run") },
            () => _config, _runtime, cmd => expected) { UseConcisePrompt = true };

        var result = await service.ProcessAsync(input, "console");

        Assert.Equal(expected, result.Command);
    }   

    [Fact]
    public async Task TooManyRequests_AreRefusedBeforeTheModelRuns()
    {
        var llm = new StubLlm { NextResponse = AnswerTool("Fine.") };
        var service = new LlmCommandService(llm, () => _config, _runtime, _ => null)
        {
            MaximumRequestsPerMinute = 2,
        };

        await service.ProcessAsync("ask one", "console");
        await service.ProcessAsync("ask two", "console");
        var third = await service.ProcessAsync("ask three", "console");

        Assert.Contains("Too many requests", third.Explanation);
    }

    [Fact]
    public async Task ASlowModel_TimesOutWithAClearAnswer()
    {
        var llm = new StubLlm
        {
            AskCallback = async (_, _, ct) =>
            {
                await Task.Delay(TimeSpan.FromSeconds(10), ct);
                return AnswerTool("never");
            },
        };

        var service = new LlmCommandService(llm, () => _config, _runtime, _ => null)
        {
            RequestTimeout = TimeSpan.FromMilliseconds(100),
        };

        var result = await service.ProcessAsync("how are you");

        Assert.Contains("did not answer within", result.Explanation);
    }

    [Fact]
    public async Task ACommandOutsideTheAllowlist_IsRefusedAndNotQueued()
    {
        var llm = new StubLlm { NextResponse = CommandWithConfirmTool("FWDADD GB7XYZ", "Adding a peer.") };
        var service = new LlmCommandService(llm, () => _config, _runtime, _ => null);

        var result = await service.ProcessAsync("add a forwarding peer for GB7XYZ", "console");

        Assert.False(result.RequiresConfirmation);
        Assert.Contains("may not run", result.Explanation);
        Assert.Null(service.ConsumePending("console"));
    }

    [Fact]
    public void TheAllowlist_KeepsConnectsAndLeavesOutSettings()
    {
        Assert.True(LlmCommandService.IsAllowedMutation("C GB7AAA"));
        Assert.True(LlmCommandService.IsAllowedMutation("BBS"));
        Assert.True(LlmCommandService.IsAllowedMutation("PASSWORD"));
        Assert.False(LlmCommandService.IsAllowedMutation("FWDDROP GB7AAA"));
        Assert.False(LlmCommandService.IsAllowedMutation("CHAT BYE; FWDDROP"));
    }

}