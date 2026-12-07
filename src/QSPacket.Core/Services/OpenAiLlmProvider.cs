using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace QSPacket.Core.Services;

/// <summary>
/// LLM provider that talks to any OpenAI-compatible HTTP endpoint.
/// <para>
/// Works with Ollama, llama.cpp server, vLLM, OpenAI API, or any other
/// provider that exposes the chat completions endpoint. Supports tool-use
/// / function-calling when the model and endpoint support it.
/// </para>
/// </summary>
public sealed class OpenAiLlmProvider : ILlmProvider
{
    private readonly HttpClient _http;
    private readonly string _endpoint;
    private readonly string _model;
    private readonly string? _apiKey;

    /// <param name="http">Shared HttpClient. The caller manages its lifetime.</param>
    /// <param name="endpoint">
    /// Full URL to the chat completions endpoint, e.g.
    /// <c>http://localhost:11434/v1/chat/completions</c> for Ollama.
    /// </param>
    /// <param name="model">Model name, e.g. <c>qwen2.5:0.5b</c> or <c>gpt-4o</c>.</param>
    /// <param name="apiKey">
    /// Optional API key for endpoints that require one. Null for local endpoints
    /// that do not authenticate.
    /// </param>
    public OpenAiLlmProvider(HttpClient http, string endpoint, string model, string? apiKey = null)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _endpoint = endpoint ?? throw new ArgumentNullException(nameof(endpoint));
        _model = model ?? throw new ArgumentNullException(nameof(model));
        _apiKey = apiKey;
    }

    public bool IsAvailable => true;

    public async Task<LlmResponse> AskAsync(
        IReadOnlyList<LlmMessage> messages,
        IReadOnlyList<LlmToolDef>? tools = null,
        CancellationToken cancellationToken = default)
    {
        var request = new ChatCompletionRequest
        {
            Model = _model,
            Messages = messages.Select(m => new Message
            {
                Role = m.Role,
                Content = m.Content,
            }).ToList(),
            Temperature = 0.1f,
            MaxTokens = 2048,
        };

        // Add tool definitions if provided.
        if (tools?.Count > 0)
        {
            request.Tools = tools.Select(t => new ToolDef
            {
                Function = new ToolFunction
                {
                    Name = t.Name,
                    Description = t.Description,
                    Parameters = t.ParametersSchema is not null
                        ? JsonSerializer.Deserialize<JsonElement>(t.ParametersSchema)
                        : JsonSerializer.Deserialize<JsonElement>("{}"),
                },
            }).ToList();
        }

        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, _endpoint)
        {
            Content = JsonContent.Create(request, options: JsonOptions),
        };

        if (_apiKey is { Length: > 0 })
            httpRequest.Headers.Authorization =
                new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", _apiKey);

        using var response = await _http.SendAsync(httpRequest, cancellationToken)
            .ConfigureAwait(false);

        response.EnsureSuccessStatusCode();

        var body = await response.Content.ReadFromJsonAsync<ChatCompletionResponse>(JsonOptions, cancellationToken)
            .ConfigureAwait(false);

        if (body?.Choices?.FirstOrDefault() is not { } choice)
            return new LlmResponse { Text = "" };

        // Check for tool calls first.
        if (choice.Message?.ToolCalls?.Count > 0)
        {
            var toolCalls = choice.Message.ToolCalls
                .Where(tc => tc.Function?.Name is not null)
                .Select(tc => new LlmToolCall
                {
                    Name = tc.Function!.Name!,
                    Arguments = tc.Function.Arguments ?? "{}",
                })
                .ToList();

            if (toolCalls.Count > 0)
                return new LlmResponse { ToolCalls = toolCalls };
        }

        return new LlmResponse { Text = choice.Message?.Content ?? "" };
    }

    public void Dispose() { }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    // ----------------------------------------------------------- DTOs

    private sealed class ChatCompletionRequest
    {
        public string Model { get; set; } = "";
        public List<Message> Messages { get; set; } = [];
        public float Temperature { get; set; }
        public int MaxTokens { get; set; }
        public List<ToolDef>? Tools { get; set; }
    }

    private sealed class Message
    {
        public string Role { get; set; } = "";
        public string Content { get; set; } = "";
        public List<ToolCall>? ToolCalls { get; set; }
    }

    private sealed class ToolDef
    {
        public ToolFunction Function { get; set; } = new();
    }

    private sealed class ToolFunction
    {
        public string Name { get; set; } = "";
        public string Description { get; set; } = "";
        public JsonElement Parameters { get; set; }
    }

    private sealed class ToolCall
    {
        public string? Id { get; set; }
        public string? Type { get; set; }
        public ToolCallFunction? Function { get; set; }
    }

    private sealed class ToolCallFunction
    {
        public string? Name { get; set; }
        public string? Arguments { get; set; }
    }

    private sealed class ChatCompletionResponse
    {
        public List<Choice>? Choices { get; set; }
    }

    private sealed class Choice
    {
        public ResponseMessage? Message { get; set; }
    }

    private sealed class ResponseMessage
    {
        public string? Content { get; set; }
        public List<ToolCall>? ToolCalls { get; set; }
    }
}