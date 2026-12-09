namespace EnterpriseSupportAssistant.Api.Settings;

/// <summary>Settings for the OpenAI Chat Completions API (section "OpenAI").</summary>
public sealed class OpenAIOptions
{
    public const string SectionName = "OpenAI";

    /// <summary>Leave empty to run in mock mode (no external calls, no cost).</summary>
    public string? ApiKey { get; set; }

    /// <summary>Must end with a slash so relative paths resolve correctly.</summary>
    public string BaseUrl { get; set; } = "https://api.openai.com/v1/";

    public string Model { get; set; } = "gpt-4o-mini";

    public double Temperature { get; set; } = 0.3;

    public int MaxTokens { get; set; } = 800;

    public int TimeoutSeconds { get; set; } = 60;
}
