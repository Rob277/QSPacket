namespace QSPacket.Core.Services;

/// <summary>
/// A message in a chat conversation.
/// </summary>
public sealed class LlmMessage
{
    public required string Role { get; init; }
    public required string Content { get; init; }
}

/// <summary>
/// A tool the LLM can call, matching the OpenAI function-calling format.
/// </summary>
public sealed class LlmToolDef
{
    public required string Name { get; init; }
    public required string Description { get; init; }
    public string? ParametersSchema { get; init; }
}

/// <summary>
/// A tool-call the LLM requested.
/// </summary>
public sealed class LlmToolCall
{
    public required string Name { get; init; }
    public required string Arguments { get; init; }
}

/// <summary>
/// Result from the LLM provider: either a text response, or a tool call request.
/// </summary>
public sealed class LlmResponse
{
    /// <summary>Text response from the model (when no tool was called).</summary>
    public string? Text { get; init; }

    /// <summary>Tool calls the model requested (when it wants to run a command).</summary>
    public IReadOnlyList<LlmToolCall>? ToolCalls { get; init; }

    public bool IsToolCall => ToolCalls?.Count > 0;
}

/// <summary>
/// A natural-language interface: takes messages and returns a structured response
/// from the model.
/// <para>
/// The provider handles the model interaction (local GGUF via LLamaSharp, or
/// a remote OpenAI-compatible API). The consumer decides what to do with the
/// result — execute it immediately if it is a read-only query, or gate it
/// behind confirmation if it mutates state.
/// </para>
/// </summary>
public interface ILlmProvider : IDisposable
{
    /// <summary>True when the provider is ready to accept requests.</summary>
    bool IsAvailable { get; }

    /// <summary>
    /// Sends a list of messages and optional tool definitions, returns the
    /// model's response.
    /// </summary>
    Task<LlmResponse> AskAsync(
        IReadOnlyList<LlmMessage> messages,
        IReadOnlyList<LlmToolDef>? tools = null,
        CancellationToken cancellationToken = default);
}