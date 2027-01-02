using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AI_Travel_Inspector.Services;

namespace AI_Travel_Inspector.Tests;

public class TripIdeaTests : IAsyncLifetime
{
    private readonly string _directory = Directory.CreateTempSubdirectory("travel-inspector-tests-").FullName;
    private readonly FakeAiServer _ai = new();
    private TravelApp _app = null!;
    private HttpClient _client = null!;

    public async ValueTask InitializeAsync()
    {
        await _ai.StartAsync();
        _app = new TravelApp(_directory, _ai.Address, new UsageLimits { AiCallsPerUser = 3 }, new TestTimeProvider());
        _client = await _app.RegisterAsync("anna");
    }

    public async ValueTask DisposeAsync()
    {
        await _app.DisposeAsync();
        await _ai.DisposeAsync();
        Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public async Task FirstQuestion_IsSavedAsATripWithoutDocuments()
    {
        var trip = await StartTripAsync("A warm week in March?");

        Assert.Contains("has not booked anything yet", _ai.LastRequest);
        Assert.DoesNotContain("--- TRIP ---", _ai.LastRequest);
        var saved = Assert.Single(await GetTripsAsync());
        Assert.Equal(trip.GetRawText(), saved.GetRawText());
        Assert.Equal("A warm week in March?", saved.GetProperty("title").GetString());
        Assert.Equal(["user", "assistant"], GetRoles(saved));
        Assert.False(saved.TryGetProperty("isIdea", out _));
    }

    [Fact]
    public async Task NextQuestion_SendsTheEarlierMessages()
    {
        var id = (await StartTripAsync("First question")).GetProperty("id").GetString();

        var response = await _client.PostAsJsonAsync($"/api/travel/{id}/chat", new { message = "Second question" });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("First question", _ai.LastRequest);
        Assert.Contains("has not booked anything yet", _ai.LastRequest);
        Assert.Equal(4, GetRoles(Assert.Single(await GetTripsAsync())).Count());
    }

    [Fact]
    public async Task AddedDocuments_TurnItIntoATripAndKeepTheChat()
    {
        var id = (await StartTripAsync("First question")).GetProperty("id").GetString();

        Assert.Equal(HttpStatusCode.OK, (await PutDocumentsAsync(id)).StatusCode);

        var trip = Assert.Single(await GetTripsAsync());
        Assert.Equal(id, trip.GetProperty("id").GetString());
        Assert.Equal("Test trip", trip.GetProperty("title").GetString());
        Assert.Equal(2, GetRoles(trip).Count());
        await _client.PostAsJsonAsync($"/api/travel/{id}/chat", new { message = "When do I fly?" });
        Assert.Contains("--- TRIP ---", _ai.LastRequest);
    }

    [Fact]
    public async Task AnswerThatArrivesAfterTheDocuments_DoesNotUndoThem()
    {
        var id = (await StartTripAsync("First question")).GetProperty("id").GetString();
        _ai.BeforeAnswer = async () =>
        {
            _ai.BeforeAnswer = null;
            Assert.Equal(HttpStatusCode.OK, (await PutDocumentsAsync(id)).StatusCode);
        };

        var response = await _client.PostAsJsonAsync($"/api/travel/{id}/chat", new { message = "Second question" });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var trip = Assert.Single(await GetTripsAsync());
        Assert.Equal(1, trip.GetProperty("documents").GetArrayLength());
        Assert.Equal(4, GetRoles(trip).Count());
    }

    [Fact]
    public async Task FailedAnswer_SavesNothing()
    {
        _ai.FailureStatus = 500;

        Assert.Equal(HttpStatusCode.InternalServerError, (await PostQuestionAsync("Hello")).StatusCode);

        Assert.Empty(await GetTripsAsync());
    }

    [Fact]
    public async Task Questions_CountTowardsTheDailyLimit()
    {
        for (var i = 0; i < 3; i++)
            await StartTripAsync("Hello");

        Assert.Equal(HttpStatusCode.TooManyRequests, (await PostQuestionAsync("Hello")).StatusCode);
        Assert.Equal(3, (await GetTripsAsync()).Count);
    }

    [Fact]
    public async Task InvalidQuestions_AreRefusedWithoutUsingTheAi()
    {
        foreach (var message in new[] { null, "", "  ", new string('a', 4001) })
            Assert.Equal(HttpStatusCode.BadRequest, (await PostQuestionAsync(message)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await _app.CreateClient().PostAsJsonAsync("/api/travel/chat", new { message = "Hello" })).StatusCode);

        Assert.Equal(0, _ai.Calls);
    }

    [Fact]
    public async Task LongQuestion_GetsAShortTitleWithoutBrokenCharacters()
    {
        var title = (await StartTripAsync(new string('a', 59) + "🏖️ and\nmore")).GetProperty("title").GetString();

        Assert.Equal(new string('a', 59) + "…", title);
    }

    private Task<HttpResponseMessage> PostQuestionAsync(string? message)
        => _client.PostAsJsonAsync("/api/travel/chat", new { message });

    private async Task<JsonElement> StartTripAsync(string message)
    {
        var response = await PostQuestionAsync(message);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private Task<HttpResponseMessage> PutDocumentsAsync(string? id)
        => _client.PutAsJsonAsync(
            $"/api/travel/{id}", new { documents = new[] { new { fileName = "a.pdf", pageCount = 1, text = "text" } } });

    private async Task<List<JsonElement>> GetTripsAsync()
        => (await _client.GetFromJsonAsync<List<JsonElement>>("/api/travel"))!;

    private static IEnumerable<string?> GetRoles(JsonElement trip)
        => trip.GetProperty("chatHistory").EnumerateArray().Select(turn => turn.GetProperty("role").GetString());
}
