using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace AI_Travel_Inspector.Tests;

public class FakeAiServer : IAsyncDisposable
{
    private const string PlanJson =
        """{"title":"Test trip","destination":"Oslo","startDate":"","endDate":"","travelers":[],"summary":"","segments":[]}""";

    private readonly WebApplication _app;
    private int _calls;

    public FakeAiServer()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        _app = builder.Build();
        _app.MapPost("/chat/completions", async (HttpContext context) =>
        {
            var request = await new StreamReader(context.Request.Body).ReadToEndAsync();
            if (request.Contains("browser_search"))
            {
                WebSearches.Enqueue(request);
                if (WebSearches.Count == 1 && IsWebSearchBusyOnce)
                {
                    context.Response.Headers.RetryAfter = "1";
                    return Results.StatusCode(429);
                }

                return WebSearchMessage is null
                    ? Results.StatusCode(429)
                    : Results.Text($$"""{"choices":[{"message":{{WebSearchMessage}}}]}""", "application/json");
            }

            LastRequest = request;
            Requests.Enqueue(request);
            Interlocked.Increment(ref _calls);
            if (BeforeAnswer is not null)
                await BeforeAnswer();
            if (FailureStatus is not null)
            {
                if (RetryAfter is not null)
                    context.Response.Headers.RetryAfter = RetryAfter;
                return Results.Json(new { error = new { message = "Failed" } }, statusCode: FailureStatus);
            }

            return Results.Text(JsonSerializer.Serialize(new
            {
                id = "test",
                @object = "chat.completion",
                created = 1,
                model = "test",
                choices = new[]
                {
                    new { index = 0, finish_reason = "stop", message = new { role = "assistant", content = Answers.TryDequeue(out var answer) ? answer : PlanJson } },
                },
            }), "application/json");
        });
    }

    public int Calls => _calls;
    public ConcurrentQueue<string> Requests { get; } = new();
    public ConcurrentQueue<string> WebSearches { get; } = new();
    public bool IsWebSearchBusyOnce { get; set; }
    public string? WebSearchMessage { get; set; }
    public ConcurrentQueue<string> Answers { get; } = new();
    public string LastRequest { get; private set; } = "";
    public int? FailureStatus { get; set; }
    public string? RetryAfter { get; set; }
    public Func<Task>? BeforeAnswer { get; set; }
    public string Address => _app.Urls.First();

    public Task StartAsync() => _app.StartAsync();

    public ValueTask DisposeAsync() => _app.DisposeAsync();
}
