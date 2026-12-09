using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text.Json;
using EnterpriseSupportAssistant.Api.Models;
using EnterpriseSupportAssistant.Api.Settings;
using Microsoft.Extensions.Options;

namespace EnterpriseSupportAssistant.Api.Services;

/// <summary>
/// Calls the OpenAI Chat Completions REST API directly with HttpClient
/// (no SDK dependency), with both a buffered and a streaming (SSE) mode.
/// </summary>
public sealed class OpenAIChatCompletionService : IChatCompletionService
{
    private const string DataPrefix = "data:";
    private readonly HttpClient _http;
    private readonly OpenAIOptions _options;
    private readonly ILogger<OpenAIChatCompletionService> _logger;

    public OpenAIChatCompletionService(
        HttpClient http,
        IOptions<OpenAIOptions> options,
        ILogger<OpenAIChatCompletionService> logger)
    {
        _http = http;
        _options = options.Value;
        _logger = logger;
    }

    /// <summary>Applies base address, auth header and timeout to the typed HttpClient.</summary>
    public static void Configure(HttpClient client, OpenAIOptions options)
    {
        var baseUrl = options.BaseUrl.EndsWith('/') ? options.BaseUrl : options.BaseUrl + "/";
        client.BaseAddress = new Uri(baseUrl);
        client.Timeout = TimeSpan.FromSeconds(options.TimeoutSeconds);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", options.ApiKey);
    }

    public async Task<CompletionResult> CompleteAsync(IReadOnlyList<ChatMessage> messages, CancellationToken cancellationToken)
    {
        using var request = BuildRequest(messages, stream: false);
        using var response = await _http.SendAsync(request, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);

        await using var body = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var document = await JsonDocument.ParseAsync(body, cancellationToken: cancellationToken);
        var root = document.RootElement;

        var content = root.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString()
                      ?? string.Empty;
        var model = root.TryGetProperty("model", out var modelElement)
            ? modelElement.GetString() ?? _options.Model
            : _options.Model;
        int? totalTokens = root.TryGetProperty("usage", out var usage)
                           && usage.TryGetProperty("total_tokens", out var tokens)
            ? tokens.GetInt32()
            : null;

        return new CompletionResult(content, model, totalTokens);
    }

    public async IAsyncEnumerable<string> StreamAsync(
        IReadOnlyList<ChatMessage> messages,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        using var request = BuildRequest(messages, stream: true);
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);

        await using var body = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var reader = new StreamReader(body);

        while (true)
        {
            var line = await reader.ReadLineAsync(cancellationToken);
            if (line is null)
            {
                yield break;
            }

            if (!line.StartsWith(DataPrefix, StringComparison.Ordinal))
            {
                continue;
            }

            var payload = line[DataPrefix.Length..].Trim();
            if (payload == "[DONE]")
            {
                yield break;
            }

            var delta = ExtractDelta(payload);
            if (!string.IsNullOrEmpty(delta))
            {
                yield return delta;
            }
        }
    }

    private HttpRequestMessage BuildRequest(IReadOnlyList<ChatMessage> messages, bool stream)
    {
        var body = new
        {
            model = _options.Model,
            messages = messages.Select(m => new
            {
                role = m.Role.ToString().ToLowerInvariant(),
                content = m.Content
            }),
            temperature = _options.Temperature,
            max_tokens = _options.MaxTokens,
            stream
        };

        return new HttpRequestMessage(HttpMethod.Post, "chat/completions")
        {
            Content = JsonContent.Create(body)
        };
    }

    private async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        var error = await response.Content.ReadAsStringAsync(cancellationToken);
        if (error.Length > 500)
        {
            error = error[..500];
        }

        _logger.LogWarning("OpenAI returned {StatusCode}: {Error}", (int)response.StatusCode, error);
        throw new UpstreamServiceException((int)response.StatusCode, $"OpenAI request failed with status {(int)response.StatusCode}.");
    }

    private static string? ExtractDelta(string payload)
    {
        try
        {
            using var document = JsonDocument.Parse(payload);
            if (!document.RootElement.TryGetProperty("choices", out var choices) || choices.GetArrayLength() == 0)
            {
                return null;
            }

            return choices[0].TryGetProperty("delta", out var delta)
                   && delta.TryGetProperty("content", out var content)
                   && content.ValueKind == JsonValueKind.String
                ? content.GetString()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
