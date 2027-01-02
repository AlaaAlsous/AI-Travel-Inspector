using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;

namespace AI_Travel_Inspector.Tests;

public class FakeTravelSites : HttpMessageHandler
{
    public ConcurrentDictionary<string, string> Results { get; } = new();
    public ConcurrentQueue<(string Tool, JsonElement Arguments)> Searches { get; } = new();

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var message = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken)).RootElement;
        if (message.GetProperty("method").GetString() != "tools/call")
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") };

        var call = message.GetProperty("params");
        var tool = call.GetProperty("name").GetString()!;
        Searches.Enqueue((tool, call.GetProperty("arguments").Clone()));
        if (!Results.TryGetValue(tool, out var result))
            return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);

        var body = $$"""{"jsonrpc":"2.0","id":2,"result":{{result.ReplaceLineEndings("")}}}""";
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = request.RequestUri!.Host == "mcp.kiwi.com"
                ? new StringContent($"event: message\ndata: {body}\n\n", Encoding.UTF8, "text/event-stream")
                : new StringContent(body, Encoding.UTF8, "application/json"),
        };
    }
}
