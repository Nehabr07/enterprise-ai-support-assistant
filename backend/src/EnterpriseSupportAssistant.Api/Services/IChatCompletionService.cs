using EnterpriseSupportAssistant.Api.Models;

namespace EnterpriseSupportAssistant.Api.Services;

/// <summary>Abstraction over the language model, so the provider can be swapped or mocked.</summary>
public interface IChatCompletionService
{
    Task<CompletionResult> CompleteAsync(IReadOnlyList<ChatMessage> messages, CancellationToken cancellationToken);

    IAsyncEnumerable<string> StreamAsync(IReadOnlyList<ChatMessage> messages, CancellationToken cancellationToken = default);
}

/// <summary>Raised when the AI provider returns an error response.</summary>
public sealed class UpstreamServiceException : Exception
{
    public UpstreamServiceException(int statusCode, string message)
        : base(message)
    {
        StatusCode = statusCode;
    }

    public int StatusCode { get; }
}
