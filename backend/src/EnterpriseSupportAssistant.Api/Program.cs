using System.Threading.RateLimiting;
using EnterpriseSupportAssistant.Api;
using EnterpriseSupportAssistant.Api.Middleware;
using EnterpriseSupportAssistant.Api.Services;
using EnterpriseSupportAssistant.Api.Settings;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Options;

var builder = WebApplication.CreateBuilder(args);

// ---- Configuration ----
builder.Services.Configure<OpenAIOptions>(builder.Configuration.GetSection(OpenAIOptions.SectionName));
builder.Services.Configure<ChatOptions>(builder.Configuration.GetSection(ChatOptions.SectionName));

// ---- Core services ----
builder.Services.AddControllers();
builder.Services.AddProblemDetails();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<ValidationMetrics>();
builder.Services.AddSingleton<ISessionStore, InMemorySessionStore>();
builder.Services.AddSingleton<QueryRouter>();
builder.Services.AddScoped<ChatOrchestrator>();
builder.Services.AddHostedService<SessionCleanupService>();

// ---- AI provider: real OpenAI when a key is set, otherwise a free mock ----
var openAiKey = builder.Configuration[$"{OpenAIOptions.SectionName}:ApiKey"];
var useOpenAI = !string.IsNullOrWhiteSpace(openAiKey);
if (useOpenAI)
{
    builder.Services.AddHttpClient<IChatCompletionService, OpenAIChatCompletionService>((services, client) =>
        OpenAIChatCompletionService.Configure(client, services.GetRequiredService<IOptions<OpenAIOptions>>().Value));
}
else
{
    builder.Services.AddSingleton<IChatCompletionService, MockChatCompletionService>();
}

// ---- Rate limiting: fixed window per client IP ----
var permitsPerMinute = builder.Configuration.GetValue("RateLimiting:ChatRequestsPerMinute", 60);
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy(RateLimitPolicies.Chat, httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = permitsPerMinute,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            }));
});

// ---- CORS (only needed if the frontend is served from another origin) ----
var allowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
builder.Services.AddCors(options =>
    options.AddDefaultPolicy(policy => policy
        .WithOrigins(allowedOrigins)
        .AllowAnyHeader()
        .WithMethods("GET", "POST", "DELETE")));

var app = builder.Build();

// ---- HTTP pipeline ----
app.UseForwardedHeaders(new ForwardedHeadersOptions
{
    // Trusts X-Forwarded-For from the local Node.js gateway (loopback is trusted by default).
    ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto
});
app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseRouting();
app.UseCors();
app.UseRateLimiter();
app.UseMiddleware<RequestValidationMiddleware>();

app.MapControllers();

app.MapGet("/health", (ISessionStore sessions) => Results.Ok(new
{
    status = "ok",
    aiProvider = useOpenAI ? "openai" : "mock",
    activeSessions = sessions.Count
}));

app.MapGet("/api/metrics/validation", (ValidationMetrics metrics) => Results.Ok(metrics.Snapshot()));

app.Logger.LogInformation("AI provider: {Provider}", useOpenAI ? "OpenAI" : "mock (no API key configured)");

app.Run();

/// <summary>Exposed so integration tests can use WebApplicationFactory&lt;Program&gt;.</summary>
public partial class Program
{
}
