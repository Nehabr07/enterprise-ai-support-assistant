using System.Net.Http.Headers;
using System.Text.Json;
using EnterpriseSupportAssistant.Api.Settings;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace EnterpriseSupportAssistant.Api.Middleware;

/// <summary>
/// Validates chat message requests before they reach the controller, so malformed,
/// oversized or empty requests are rejected cheaply and never cost an OpenAI call.
/// Applies to POST /api/chat/sessions/{id}/messages and POST /api/chat/sessions/{id}/stream.
/// </summary>
public sealed class RequestValidationMiddleware
{
    private static readonly string[] ValidatedSuffixes = ["/messages", "/stream"];
    private static readonly JsonSerializerOptions ProblemJson = new(JsonSerializerDefaults.Web);

    private readonly RequestDelegate _next;
    private readonly ValidationMetrics _metrics;
    private readonly ChatOptions _options;
    private readonly ILogger<RequestValidationMiddleware> _logger;

    public RequestValidationMiddleware(
        RequestDelegate next,
        ValidationMetrics metrics,
        IOptions<ChatOptions> options,
        ILogger<RequestValidationMiddleware> logger)
    {
        _next = next;
        _metrics = metrics;
        _options = options.Value;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        if (!IsChatMessageRequest(context.Request))
        {
            await _next(context);
            return;
        }

        var failure = await ValidateAsync(context);
        if (failure is not null)
        {
            _metrics.RecordRejected(failure.Reason);
            _logger.LogInformation(
                "Rejected chat request {Method} {Path}: {Reason}",
                context.Request.Method,
                context.Request.Path,
                failure.Reason);
            await WriteProblemAsync(context, failure);
            return;
        }

        _metrics.RecordAccepted();
        await _next(context);
    }

    public static bool IsChatMessageRequest(HttpRequest request)
    {
        var path = request.Path.Value;
        return HttpMethods.IsPost(request.Method)
               && path is not null
               && request.Path.StartsWithSegments("/api/chat/sessions", StringComparison.OrdinalIgnoreCase)
               && ValidatedSuffixes.Any(suffix => path.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));
    }

    private async Task<ValidationFailure?> ValidateAsync(HttpContext context)
    {
        var request = context.Request;

        // 1. Route shape: /api/chat/sessions/{guid}/{messages|stream}
        var segments = request.Path.Value!.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length != 5 || !Guid.TryParse(segments[3], out _))
        {
            return new(StatusCodes.Status400BadRequest, "invalid_session_id", "The session id must be a valid GUID.");
        }

        // 2. Content type
        if (!IsJson(request.ContentType))
        {
            return new(StatusCodes.Status415UnsupportedMediaType, "unsupported_media_type", "Content-Type must be application/json.");
        }

        // 3. Size, checked from the header first and again while reading
        if (request.ContentLength > _options.MaxRequestBodyBytes)
        {
            return TooLarge();
        }

        var body = await ReadBodyAsync(request, _options.MaxRequestBodyBytes, context.RequestAborted);
        if (body is null)
        {
            return TooLarge();
        }

        if (body.Length == 0)
        {
            return new(StatusCodes.Status400BadRequest, "empty_body", "The request body is empty.");
        }

        // 4. JSON shape: { "message": "<string>" }
        string? message;
        try
        {
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return new(StatusCodes.Status400BadRequest, "invalid_json", "The body must be a JSON object.");
            }

            if (!TryGetPropertyIgnoreCase(document.RootElement, "message", out var element)
                || element.ValueKind != JsonValueKind.String)
            {
                return new(StatusCodes.Status400BadRequest, "missing_message", "The body must contain a \"message\" string.");
            }

            message = element.GetString();
        }
        catch (JsonException)
        {
            return new(StatusCodes.Status400BadRequest, "invalid_json", "The body is not valid JSON.");
        }

        // 5. Message content
        if (string.IsNullOrWhiteSpace(message))
        {
            return new(StatusCodes.Status400BadRequest, "empty_message", "The message must not be empty.");
        }

        if (message.Length > _options.MaxMessageLength)
        {
            return new(
                StatusCodes.Status400BadRequest,
                "message_too_long",
                $"The message must be at most {_options.MaxMessageLength} characters.");
        }

        if (message.Any(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t')))
        {
            return new(StatusCodes.Status400BadRequest, "invalid_characters", "The message contains control characters.");
        }

        // Put the body back so model binding can read it.
        request.Body = new MemoryStream(body);
        request.ContentLength = body.Length;
        return null;
    }

    private ValidationFailure TooLarge() => new(
        StatusCodes.Status413PayloadTooLarge,
        "payload_too_large",
        $"The request body must be at most {_options.MaxRequestBodyBytes} bytes.");

    private static bool IsJson(string? contentType) =>
        MediaTypeHeaderValue.TryParse(contentType, out var mediaType)
        && mediaType.MediaType is not null
        && (mediaType.MediaType.Equals("application/json", StringComparison.OrdinalIgnoreCase)
            || mediaType.MediaType.EndsWith("+json", StringComparison.OrdinalIgnoreCase));

    private static bool TryGetPropertyIgnoreCase(JsonElement element, string name, out JsonElement value)
    {
        foreach (var property in element.EnumerateObject())
        {
            if (property.NameEquals(name) || property.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    private static async Task<byte[]?> ReadBodyAsync(HttpRequest request, int maxBytes, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        int read;

        while ((read = await request.Body.ReadAsync(chunk.AsMemory(), cancellationToken)) > 0)
        {
            if (buffer.Length + read > maxBytes)
            {
                return null;
            }

            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }

    private static Task WriteProblemAsync(HttpContext context, ValidationFailure failure)
    {
        var problem = new ProblemDetails
        {
            Status = failure.StatusCode,
            Title = "Request validation failed",
            Detail = failure.Detail,
            Instance = context.Request.Path
        };
        problem.Extensions["reason"] = failure.Reason;
        problem.Extensions["traceId"] = context.TraceIdentifier;

        context.Response.StatusCode = failure.StatusCode;
        return context.Response.WriteAsJsonAsync(problem, ProblemJson, "application/problem+json", context.RequestAborted);
    }

    private sealed record ValidationFailure(int StatusCode, string Reason, string Detail);
}
