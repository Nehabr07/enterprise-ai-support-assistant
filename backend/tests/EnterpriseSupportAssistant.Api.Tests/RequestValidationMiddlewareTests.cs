using System.Text;
using EnterpriseSupportAssistant.Api.Middleware;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace EnterpriseSupportAssistant.Api.Tests;

public class RequestValidationMiddlewareTests
{
    private const string ValidPath = "/api/chat/sessions/3f2504e0-4f89-11d3-9a0c-0305e82c3301/messages";

    private readonly ValidationMetrics _metrics = new();

    [Fact]
    public async Task ValidRequest_IsPassedOn_WithBodyRestored()
    {
        string? bodySeenDownstream = null;
        var context = CreateContext(ValidPath, "application/json", "{\"message\":\"My VPN is down\"}");

        await CreateMiddleware(async ctx =>
        {
            using var reader = new StreamReader(ctx.Request.Body);
            bodySeenDownstream = await reader.ReadToEndAsync();
        }).InvokeAsync(context);

        Assert.Equal("{\"message\":\"My VPN is down\"}", bodySeenDownstream);
        Assert.Equal(1, _metrics.Snapshot().Accepted);
    }

    [Theory]
    [InlineData("/api/chat/sessions/not-a-guid/messages", "application/json", "{\"message\":\"hi\"}", 400, "invalid_session_id")]
    [InlineData(ValidPath, "text/plain", "{\"message\":\"hi\"}", 415, "unsupported_media_type")]
    [InlineData(ValidPath, "application/json", "", 400, "empty_body")]
    [InlineData(ValidPath, "application/json", "{not json", 400, "invalid_json")]
    [InlineData(ValidPath, "application/json", "[1,2]", 400, "invalid_json")]
    [InlineData(ValidPath, "application/json", "{\"text\":\"hi\"}", 400, "missing_message")]
    [InlineData(ValidPath, "application/json", "{\"message\":42}", 400, "missing_message")]
    [InlineData(ValidPath, "application/json", "{\"message\":\"   \"}", 400, "empty_message")]
    [InlineData(ValidPath, "application/json", "{\"message\":\"bad\\u0000char\"}", 400, "invalid_characters")]
    public async Task InvalidRequest_IsRejected_BeforeReachingController(
        string path, string contentType, string body, int expectedStatus, string expectedReason)
    {
        var nextCalled = false;
        var context = CreateContext(path, contentType, body);

        await CreateMiddleware(_ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        }).InvokeAsync(context);

        Assert.False(nextCalled);
        Assert.Equal(expectedStatus, context.Response.StatusCode);
        Assert.Equal(1, _metrics.Snapshot().RejectedByReason[expectedReason]);
    }

    [Fact]
    public async Task TooLongMessage_IsRejected()
    {
        var context = CreateContext(ValidPath, "application/json", $"{{\"message\":\"{new string('a', 101)}\"}}");

        await CreateMiddleware(_ => Task.CompletedTask).InvokeAsync(context);

        Assert.Equal(400, context.Response.StatusCode);
        Assert.Contains("message_too_long", _metrics.Snapshot().RejectedByReason.Keys);
    }

    [Fact]
    public async Task OversizedBody_IsRejectedWith413()
    {
        var context = CreateContext(ValidPath, "application/json", $"{{\"message\":\"{new string('a', 2000)}\"}}");

        await CreateMiddleware(_ => Task.CompletedTask).InvokeAsync(context);

        Assert.Equal(413, context.Response.StatusCode);
    }

    [Theory]
    [InlineData("GET", ValidPath)]
    [InlineData("POST", "/api/chat/sessions")]
    [InlineData("POST", "/health")]
    public async Task OtherRequests_AreNotValidated(string method, string path)
    {
        var nextCalled = false;
        var context = CreateContext(path, null, "");
        context.Request.Method = method;

        await CreateMiddleware(_ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        }).InvokeAsync(context);

        Assert.True(nextCalled);
        Assert.Equal(0, _metrics.Snapshot().TotalRequests);
    }

    private RequestValidationMiddleware CreateMiddleware(RequestDelegate next) => new(
        next,
        _metrics,
        Options.Create(TestOptions.Chat()),
        NullLogger<RequestValidationMiddleware>.Instance);

    private static DefaultHttpContext CreateContext(string path, string? contentType, string body)
    {
        var bytes = Encoding.UTF8.GetBytes(body);
        var context = new DefaultHttpContext();
        context.Request.Method = "POST";
        context.Request.Path = path;
        context.Request.ContentType = contentType;
        context.Request.Body = new MemoryStream(bytes);
        context.Request.ContentLength = bytes.Length;
        context.Response.Body = new MemoryStream();
        return context;
    }
}
