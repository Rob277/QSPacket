using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;

namespace QSPacket.Services;

public class LlmCommandService
{
    public bool Enabled { get; set; } = false;
    public string Endpoint { get; set; } = "http://localhost:11434/v1/chat/completions";
    public string Model { get; set; } = "qwen2-0.5b";
    public string ApiKey { get; set; } = "";
    public bool RequireConfirmation { get; set; } = true;

    private readonly HttpClient _httpClient;

    public LlmCommandService()
    {
        _httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
    }

    public async Task<LlmCommandResult> TranslateAsync(string userInput)
    {
        if (!Enabled)
        {
            return new LlmCommandResult { Success = false, Error = "LLM service is disabled" };
        }

        try
        {
            var systemPrompt = @"You are a command translator for a packet radio node. 
Translate the user's plain English request into ONE of these exact commands:
- STATUS - show node status
- PORTS - list configured ports
- APPS - list applications
- NODES - show NODES table
- ROUTES - show ROUTES table
- WARNINGS - show parser warnings
- UNMAPPED - show unmapped directives
- CONNECT <call> [port] - connect to a station
- DISCONNECT - disconnect current session
- MHEARD - show heard stations
- INFO - show node info
- HELP - show help

Respond with ONLY the command, nothing else. If the request doesn't match any command, respond with ""UNKNOWN"". Examples:
User: ""show me the ports"" -> PORTS
User: ""what's the node status?"" -> STATUS
User: ""connect to W4RSW-1 on port 2"" -> CONNECT W4RSW-1 2
User: ""list the nodes"" -> NODES";

            var request = new
            {
                model = Model,
                messages = new[]
                {
                    new { role = "system", content = systemPrompt },
                    new { role = "user", content = userInput }
                },
                temperature = 0.1,
                max_tokens = 50
            };

            var json = JsonSerializer.Serialize(request);
            var content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");
            
            if (!string.IsNullOrEmpty(ApiKey))
            {
                _httpClient.DefaultRequestHeaders.Authorization = 
                    new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", ApiKey);
            }

            var response = await _httpClient.PostAsync(Endpoint, content);
            var responseJson = await response.Content.ReadAsStringAsync();
            
            var result = JsonSerializer.Deserialize<LlmResponse>(responseJson);
            var command = result?.Choices?[0]?.Message?.Content?.Trim().ToUpper() ?? "UNKNOWN";
            
            if (command == "UNKNOWN" || string.IsNullOrEmpty(command))
            {
                return new LlmCommandResult { Success = false, Error = "Could not understand command" };
            }

            return new LlmCommandResult { Success = true, Command = command };
        }
        catch (Exception ex)
        {
            return new LlmCommandResult { Success = false, Error = ex.Message };
        }
    }
}

public class LlmCommandResult
{
    public bool Success { get; set; }
    public string Command { get; set; } = "";
    public string Error { get; set; } = "";
    public bool RequiresConfirmation { get; set; } = true;
}

public class LlmResponse
{
    public List<LlmChoice> Choices { get; set; } = new();
}

public class LlmChoice
{
    public LlmMessage Message { get; set; } = new();
}

public class LlmMessage
{
    public string Role { get; set; } = "";
    public string Content { get; set; } = "";
}
