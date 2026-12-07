using System.Text;
using LLama;
using LLama.Common;
using LLama.Exceptions;
using LLama.Sampling;

namespace QSPacket.Core.Services;

/// <summary>
/// Runs a local GGUF model in-process via LLamaSharp. Model weights are shared,
/// but each request has its own context and uses the model's chat template.
/// <para>
/// A local model answers in plain text. The tool definitions the assistant
/// passes are left to the remote provider, because a model this size fills a
/// function-calling schema more reliably in words than in the schema's JSON.
/// </para>
/// </summary>
public sealed class LocalLlmProvider : ILlmProvider
{
    private readonly LLamaWeights _weights;
    private readonly string _modelPath;
    private readonly object _gate = new();
    private bool _disposed;
    private int _activeRequests;

    /// <summary>Maximum tokens to generate per response.</summary>
    public int MaxTokens { get; set; } = 128;

    /// <summary>Context size in tokens. Larger = more memory.</summary>
    public int ContextSize { get; set; } = 2048;

    /// <summary>Threads for inference. 0 = auto.</summary>
    public int Threads { get; set; } = Math.Clamp(Environment.ProcessorCount / 2, 1, 6);

    public bool IsAvailable { get { lock (_gate) return !_disposed; } }

    /// <param name="modelPath">Path to a GGUF model file on disk.</param>
    /// <exception cref="FileNotFoundException">The model file does not exist.</exception>
    /// <exception cref="InvalidOperationException">The model could not be loaded.</exception>
    public LocalLlmProvider(string modelPath)
    {
        if (!File.Exists(modelPath))
            throw new FileNotFoundException("The GGUF model file was not found.", modelPath);

        _modelPath = modelPath;
        var modelParams = new ModelParams(modelPath) { GpuLayerCount = 0 };
        try
        {
            _weights = LLamaWeights.LoadFromFile(modelParams);
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException(
                $"Could not load the GGUF model from '{modelPath}': {ex.Message}", ex);
        }
    }

    public async Task<LlmResponse> AskAsync(
        IReadOnlyList<LlmMessage> messages,
        IReadOnlyList<LlmToolDef>? tools = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _activeRequests++;
        }

        try
        {
            if (ContextSize <= 0) throw new ArgumentOutOfRangeException(nameof(ContextSize));
            if (Threads < 0) throw new ArgumentOutOfRangeException(nameof(Threads));
            if (MaxTokens <= 0) throw new ArgumentOutOfRangeException(nameof(MaxTokens));

            // llama.cpp can silently fall back to ChatML when metadata is absent;
            // do not guess a format for a model that did not declare one.
            if (!_weights.Metadata.TryGetValue("tokenizer.chat_template", out var modelTemplate) ||
                string.IsNullOrWhiteSpace(modelTemplate))
                throw new InvalidOperationException(
                    "The GGUF model has no chat template. Use an instruction-tuned GGUF with a supported chat template.");

            // Qwen3 reads "/no_think" in the prompt and skips its reasoning
            // block. Measured with the 1.7B: thinking spent the whole reply
            // budgeting (empty answers at 128 tokens, and at 384 either empty
            // again or cut off mid-sentence), while the same questions with the
            // switch answered in about four seconds. The switch is only added
            // for templates that declare it, so other families are untouched.
            bool disableThinking = modelTemplate.Contains("enable_thinking", StringComparison.Ordinal);

            string prompt;
            try
            {
                prompt = BuildPrompt(new LLamaTemplate(_weights), messages, disableThinking);
            }
            catch (MissingTemplateException ex)
            {
                throw new InvalidOperationException(
                    "The GGUF model has no supported chat template. Use an instruction-tuned GGUF with a chat template supported by this LLamaSharp version.", ex);
            }

            cancellationToken.ThrowIfCancellationRequested();
            var contextParams = new ModelParams(_modelPath)
            {
                ContextSize = (uint)ContextSize,
                GpuLayerCount = 0,
            };
            if (Threads > 0)
            {
                contextParams.Threads = Threads;
                contextParams.BatchThreads = Threads;
            }

            using var context = _weights.CreateContext(contextParams);
            var executor = new InteractiveExecutor(context);
            // Every value that shapes a reply is pinned here. LLamaSharp 0.30
            // changed the defaults underneath this call (temperature 0.75, and
            // a repeat penalty of 1.0 where 0.20 supplied 1.1), so a backend
            // bump must not silently retune the answers. Seeded reruns of the
            // 1.5B and Gemma 3 1B at 1.0 and at 1.1 both produced clean,
            // non-repeating answers, so 1.1 — the value the answers were tuned
            // against — costs nothing measurable.
            //
            // The stop is two blank lines, which this runtime hands back as
            // "ĊĊ" when the model emits its newline tokens. Both spellings were
            // measured on the 1.5B: "\n\n" matches the newlines inside the list
            // separators and cuts the answer off after its first line, while
            // "ĊĊ" only matches the pair that ends a reply, so a list survives.
            // Without a stop the models do not emit their end token and ramble
            // to MaxTokens, so the stop is not optional.
            var inferenceParams = new InferenceParams
            {
                MaxTokens = MaxTokens,
                AntiPrompts = ["ĊĊ"],
                SamplingPipeline = new DefaultSamplingPipeline
                {
                    Temperature = 0.1f,
                    RepeatPenalty = 1.1f,
                    PenaltyCount = 64,
                    TopK = 40,
                    TopP = 0.9f,
                    MinP = 0.1f,
                    PenalizeNewline = false,
                },
            };

            var response = new StringBuilder();
            await foreach (var text in executor.InferAsync(prompt, inferenceParams, cancellationToken).ConfigureAwait(false))
                // The matched stop arrives in the stream as "ĊĊ" as well.
                response.Append(text.Replace('Ċ', '\n'));

            cancellationToken.ThrowIfCancellationRequested();
            var answer = StripReasoning(response.ToString());
            if (answer.Length == 0)
                throw new InvalidOperationException("The local model returned an empty response.");
            return new LlmResponse { Text = answer };
        }
        finally
        {
            lock (_gate)
            {
                _activeRequests--;
                if (_disposed && _activeRequests == 0)
                    _weights.Dispose();
            }
        }
    }

    // Safety net for a model that writes its reasoning into a think block
    // despite the switch above. That block is not the answer: drop it, and drop
    // an unterminated one entirely, because the token budget ran out inside the
    // reasoning and there is nothing left to show.
    private static string StripReasoning(string text)
    {
        const string open = "<think";
        const string close = "</think";

        int start = text.IndexOf(open, StringComparison.Ordinal);
        if (start < 0) return text.Trim();

        int end = text.IndexOf(close, start + open.Length, StringComparison.Ordinal);
        if (end < 0) return string.Empty;

        // Both tags end with '>'; skip past it.
        int afterTag = text.IndexOf('>', end);
        return afterTag < 0 ? string.Empty : text[(afterTag + 1)..].Trim();
    }

    // Keep the supplied roles and all history intact; the model template adds
    // the correct assistant generation marker for this particular model.
    private static string BuildPrompt(
        LLamaTemplate template,
        IReadOnlyList<LlmMessage> messages,
        bool disableThinking = false)
    {
        ArgumentNullException.ThrowIfNull(messages);
        for (int i = 0; i < messages.Count; i++)
        {
            var message = messages[i];
            if (message.Role is not ("system" or "user" or "assistant"))
                throw new ArgumentException($"Unsupported local chat role: '{message.Role}'.", nameof(messages));

            // The switch belongs in the turn being answered, so it rides on the
            // last user message rather than on every message in the history.
            string content = disableThinking && i == messages.Count - 1 && message.Role == "user"
                ? message.Content + "\n/no_think"
                : message.Content;
            template.Add(message.Role, content);
        }
        template.AddAssistant = true;
        return Encoding.UTF8.GetString(template.Apply());
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            if (_activeRequests == 0)
                _weights.Dispose();
        }
    }
}
