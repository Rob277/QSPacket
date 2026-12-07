using System.Reflection;
using System.Runtime.CompilerServices;
using LLama;
using QSPacket.Core.Services;
using Xunit;

namespace QSPacket.Core.Tests;

public sealed class LocalLlmProviderTests
{
    // Exercise the same formatter used for real GGUF metadata without requiring
    // a large model file. LLamaSharp/llama.cpp recognizes these built-in templates.
    private static string Format(string templateName, params LlmMessage[] messages) =>
        Format(templateName, disableThinking: false, messages);

    private static string Format(string templateName, bool disableThinking, params LlmMessage[] messages)
    {
        var method = typeof(LocalLlmProvider).GetMethod("BuildPrompt", BindingFlags.NonPublic | BindingFlags.Static)!;
        return (string)method.Invoke(null, [new LLamaTemplate(templateName), messages, disableThinking])!;
    }

    [Fact]
    public void PromptUsesModelTemplateAndPreservesConversation()
    {
        LlmMessage[] messages =
        [
            new() { Role = "system", Content = "SYS" },
            new() { Role = "user", Content = "FIRST" },
            new() { Role = "assistant", Content = "ANSWER" },
            new() { Role = "user", Content = "SECOND" },
        ];
        var chatml = Format("chatml", messages);
        Assert.Equal("<|im_start|>system\nSYS<|im_end|>\n<|im_start|>user\nFIRST<|im_end|>\n<|im_start|>assistant\nANSWER<|im_end|>\n<|im_start|>user\nSECOND<|im_end|>\n<|im_start|>assistant\n", chatml);

        var llama2 = Format("llama2", messages);
        Assert.Contains("[INST]", llama2);
        Assert.Contains("SYS", llama2);
        Assert.Contains("FIRST", llama2);
        Assert.Contains("ANSWER", llama2);
        Assert.Contains("SECOND", llama2);
        Assert.DoesNotContain("<|im_start|>", llama2);
    }

    [Fact]
    public void ThinkingSwitchRidesOnTheTurnBeingAnswered()
    {
        // Qwen3's template declares enable_thinking, so the provider asks for a
        // direct answer instead of paying for a think block out of the budget.
        LlmMessage[] messages =
        [
            new() { Role = "system", Content = "SYS" },
            new() { Role = "user", Content = "FIRST" },
            new() { Role = "assistant", Content = "ANSWER" },
            new() { Role = "user", Content = "SECOND" },
        ];

        var withSwitch = Format("chatml", disableThinking: true, messages);
        Assert.Contains("SECOND\n/no_think<|im_end|>", withSwitch);
        Assert.DoesNotContain("FIRST\n/no_think", withSwitch);

        // Templates that do not declare the switch are left exactly as they were.
        Assert.DoesNotContain("/no_think", Format("chatml", messages));
    }

    [Fact]
    public void ReasoningBlockIsRemovedFromTheAnswer()
    {
        // Qwen3 wraps its reasoning in a think block; the answer is what follows.
        var strip = typeof(LocalLlmProvider)
            .GetMethod("StripReasoning", BindingFlags.NonPublic | BindingFlags.Static)!;

        Assert.Equal("Answer.", strip.Invoke(null, ["Answer."]));
        Assert.Equal("Answer.", strip.Invoke(null, ["<think\nweighing it up\n</think>\n\nAnswer."]));
        Assert.Equal("Answer.", strip.Invoke(null, ["  <think>hmm</think>Answer."]));

        // A budget that ran out inside the block leaves no answer at all.
        Assert.Equal("", strip.Invoke(null, ["<think>cut off mid-thought"]));
    }

    [Fact]
    public void UnknownRoleIsRejectedRatherThanSilentlyDropped()
    {
        var error = Assert.Throws<TargetInvocationException>(() => Format("chatml", new LlmMessage { Role = "tool", Content = "result" }));
        Assert.IsType<ArgumentException>(error.InnerException);
    }

    [Fact]
    public async Task AlreadyCancelledRequestPropagatesCancellation()
    {
        // A pre-cancelled request must be rejected before touching native model state.
        var provider = (LocalLlmProvider)RuntimeHelpers.GetUninitializedObject(typeof(LocalLlmProvider));
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => provider.AskAsync([], cancellationToken: cts.Token));
    }

    [Fact]
    public void MissingModelFileIsReported()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".gguf");
        Assert.Throws<FileNotFoundException>(() => new LocalLlmProvider(path));
    }
}
