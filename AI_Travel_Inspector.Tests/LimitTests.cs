using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AI_Travel_Inspector.Models;
using AI_Travel_Inspector.Services;

namespace AI_Travel_Inspector.Tests;

public class LimitTests : IAsyncLifetime
{
    private readonly string _directory = Directory.CreateTempSubdirectory("travel-inspector-tests-").FullName;
    private readonly FakeAiServer _ai = new();
    private readonly TestTimeProvider _time = new();
    private readonly List<TravelApp> _apps = new();

    public async ValueTask InitializeAsync() => await _ai.StartAsync();

    public async ValueTask DisposeAsync()
    {
        foreach (var app in _apps)
            await app.DisposeAsync();
        await _ai.DisposeAsync();
        Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public async Task UserLimit_CountsPlansRebuildsAndChat()
    {
        var client = await StartApp(perUser: 3).RegisterAsync("anna");

        var id = await CreateTripAsync(client);
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync($"/api/travel/{id}", Plan())).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await ChatAsync(client, id)).StatusCode);

        foreach (var response in new[]
        {
            await client.PostAsJsonAsync("/api/travel", Plan()),
            await client.PutAsJsonAsync($"/api/travel/{id}", Plan()),
            await ChatAsync(client, id),
        })
        {
            Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
            Assert.Contains("Try again tomorrow", await ReadErrorAsync(response));
        }

        Assert.Equal(3, _ai.Calls);
    }

    [Fact]
    public async Task UserLimit_DoesNotAffectOtherUsersOrTheRestOfTheApp()
    {
        var app = StartApp(perUser: 1);
        var anna = await app.RegisterAsync("anna");
        var id = await CreateTripAsync(anna);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await ChatAsync(anna, id)).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await anna.GetAsync("/api/travel")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await anna.GetAsync($"/api/travel/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await anna.DeleteAsync($"/api/travel/{id}/chat")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await anna.DeleteAsync($"/api/travel/{id}")).StatusCode);

        await CreateTripAsync(await app.RegisterAsync("bertil"));
    }

    [Fact]
    public async Task TotalLimit_StopsAllUsers()
    {
        var app = StartApp(perUser: 2, total: 3);
        var anna = await app.RegisterAsync("anna");
        var bertil = await app.RegisterAsync("bertil");
        await CreateTripAsync(anna);
        await CreateTripAsync(anna);
        await CreateTripAsync(bertil);

        var response = await bertil.PostAsJsonAsync("/api/travel", Plan());

        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        Assert.StartsWith("The app's AI requests", await ReadErrorAsync(response));
        Assert.Equal(3, _ai.Calls);
    }

    [Fact]
    public async Task ConcurrentCalls_NeverPassTheLimits()
    {
        var app = StartApp(perUser: 5, total: 8);
        var anna = await app.RegisterAsync("anna");
        var bertil = await app.RegisterAsync("bertil");

        var responses = await Task.WhenAll(Enumerable.Range(0, 40)
            .Select(i => (i % 2 == 0 ? anna : bertil).PostAsJsonAsync("/api/travel", Plan())));

        Assert.Equal(8, responses.Count(response => response.StatusCode == HttpStatusCode.OK));
        Assert.Equal(32, responses.Count(response => response.StatusCode == HttpStatusCode.TooManyRequests));
        Assert.Equal(8, _ai.Calls);
        Assert.InRange((await GetTripsAsync(anna)).Count, 3, 5);
    }

    [Fact]
    public async Task Count_SurvivesARestart()
    {
        var first = StartApp(perUser: 1);
        await CreateTripAsync(await first.RegisterAsync("anna"));
        await first.DisposeAsync();

        var client = await StartApp(perUser: 1).LoginAsync("anna");

        Assert.Equal(HttpStatusCode.TooManyRequests, (await client.PostAsJsonAsync("/api/travel", Plan())).StatusCode);
    }

    [Fact]
    public async Task Count_StartsOverAtMidnightUtc()
    {
        _time.Now = new DateTimeOffset(DateTime.UtcNow.Date.AddDays(1).AddSeconds(-1), TimeSpan.Zero);
        var client = await StartApp(perUser: 1, total: 1).RegisterAsync("anna");
        await CreateTripAsync(client);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await client.PostAsJsonAsync("/api/travel", Plan())).StatusCode);

        _time.Now = _time.Now.AddSeconds(1);

        await CreateTripAsync(client);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await client.PostAsJsonAsync("/api/travel", Plan())).StatusCode);
    }

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("{ \"Date\": ")]
    public async Task DamagedCounter_DoesNotTurnOffTheAi(string content)
    {
        var client = await StartApp(perUser: 1).RegisterAsync("anna");
        await File.WriteAllTextAsync(Path.Combine(_directory, "Data", "ai-usage.json"), content);

        await CreateTripAsync(client);

        Assert.Equal(HttpStatusCode.TooManyRequests, (await client.PostAsJsonAsync("/api/travel", Plan())).StatusCode);
    }

    [Theory]
    [InlineData(null, "Wait a minute")]
    [InlineData("7", "Wait a minute")]
    [InlineData("600", "about 10 minutes")]
    [InlineData("7200", "about 2 hour(s)")]
    public async Task AiServiceLimit_IsExplainedAndCountedOnce(string? retryAfter, string expected)
    {
        var client = await StartApp(perUser: 1).RegisterAsync("anna");
        _ai.FailureStatus = 429;
        _ai.RetryAfter = retryAfter;

        var response = await client.PostAsJsonAsync("/api/travel", Plan());

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Contains(expected, await ReadErrorAsync(response));
        Assert.Equal(1, _ai.Calls);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await client.PostAsJsonAsync("/api/travel", Plan())).StatusCode);
    }

    [Fact]
    public async Task FullStorage_StopsNewDataWithoutUsingTheAi()
    {
        var app = StartApp(storage: 10_000);
        var anna = await app.RegisterAsync("anna");
        var id = await CreateTripAsync(anna, textLength: 6_000);

        foreach (var response in new[]
        {
            await anna.PostAsJsonAsync("/api/travel", Plan(6_000)),
            await anna.PutAsJsonAsync($"/api/travel/{id}", Plan(12_000)),
            await ChatAsync(anna, id, new string('a', 3_900)),
        })
        {
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
            Assert.Contains("storage is full", await ReadErrorAsync(response));
        }

        Assert.Equal(1, _ai.Calls);
        await CreateTripAsync(await app.RegisterAsync("bertil"), textLength: 6_000);
    }

    [Fact]
    public async Task FullStorage_HasRoomAgainAfterADelete()
    {
        var client = await StartApp(storage: 10_000).RegisterAsync("anna");
        var id = await CreateTripAsync(client, textLength: 6_000);

        await client.DeleteAsync($"/api/travel/{id}");

        await CreateTripAsync(client, textLength: 6_000);
    }

    [Fact]
    public async Task LoweredStorageLimit_StillAllowsSmallerTrips()
    {
        var first = StartApp();
        var id = await CreateTripAsync(await first.RegisterAsync("anna"), textLength: 20_000);
        await first.DisposeAsync();

        var client = await StartApp(storage: 10_000).LoginAsync("anna");

        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync($"/api/travel/{id}", Plan(15_000))).StatusCode);
    }

    [Fact]
    public async Task ConcurrentTrips_NeverPassTheStorageLimit()
    {
        var client = await StartApp(perUser: 100, total: 100, storage: 20_000).RegisterAsync("anna");

        var responses = await Task.WhenAll(Enumerable.Range(0, 20)
            .Select(_ => client.PostAsJsonAsync("/api/travel", Plan(6_000))));

        Assert.Equal(3, responses.Count(response => response.StatusCode == HttpStatusCode.OK));
        Assert.Equal(3, (await GetTripsAsync(client)).Count);
    }

    [Fact]
    public async Task FullTotalStorage_StopsNewDataForEveryoneUntilADelete()
    {
        var app = StartApp(totalStorage: 15_000);
        var anna = await app.RegisterAsync("anna");
        var bertil = await app.RegisterAsync("bertil");
        var annasTrip = await CreateTripAsync(anna, textLength: 6_000);
        var bertilsTrip = await CreateTripAsync(bertil, textLength: 6_000);

        foreach (var response in new[]
        {
            await anna.PostAsJsonAsync("/api/travel", Plan(6_000)),
            await bertil.PutAsJsonAsync($"/api/travel/{bertilsTrip}", Plan(12_000)),
            await ChatAsync(anna, annasTrip, new string('a', 3_900)),
        })
        {
            Assert.Equal(HttpStatusCode.InsufficientStorage, response.StatusCode);
            Assert.StartsWith("The app's storage is full", await ReadErrorAsync(response));
        }

        Assert.Equal(2, _ai.Calls);
        Assert.Equal(HttpStatusCode.OK, (await anna.GetAsync($"/api/travel/{annasTrip}")).StatusCode);

        await anna.DeleteAsync($"/api/travel/{annasTrip}");

        await CreateTripAsync(bertil, textLength: 6_000);
    }

    [Fact]
    public async Task ConcurrentTripsOfSeveralUsers_NeverPassTheTotalStorageLimit()
    {
        var app = StartApp(total: 100, totalStorage: 20_000);
        var clients = new[] { await app.RegisterAsync("anna"), await app.RegisterAsync("bertil") };

        var responses = await Task.WhenAll(Enumerable.Range(0, 20)
            .Select(i => clients[i % 2].PostAsJsonAsync("/api/travel", Plan(6_000))));

        Assert.Equal(3, responses.Count(response => response.StatusCode == HttpStatusCode.OK));
        Assert.Equal(3, (await GetTripsAsync(clients[0])).Count + (await GetTripsAsync(clients[1])).Count);
    }

    [Fact]
    public async Task SharedFile_IsSplitPerUserAndKept()
    {
        var first = StartApp();
        var anna = await first.RegisterAsync("anna");
        var bertil = await first.RegisterAsync("bertil");
        var annasTrip = await CreateTripAsync(anna);
        await ChatAsync(anna, annasTrip);
        await CreateTripAsync(anna);
        await CreateTripAsync(bertil);
        var before = (await GetTripsAsync(anna)).Select(trip => trip.GetRawText()).ToList();
        await first.DisposeAsync();
        var sharedJson = MergeTripsToSharedFile();

        var second = StartApp();
        anna = await second.LoginAsync("anna");

        Assert.Equal(before, (await GetTripsAsync(anna)).Select(trip => trip.GetRawText()));
        Assert.Single(await GetTripsAsync(await second.LoginAsync("bertil")));
        var data = Path.Combine(_directory, "Data");
        Assert.False(File.Exists(Path.Combine(data, "travel.json")));
        Assert.Equal(sharedJson, await File.ReadAllTextAsync(Assert.Single(Directory.GetFiles(data, "travel-old-*.json"))));
        await second.DisposeAsync();

        // An interrupted move, or an older version that ran in between, leaves a shared file next to the new files.
        await File.WriteAllTextAsync(Path.Combine(data, "travel.json"), sharedJson);

        Assert.Equal(2, (await GetTripsAsync(await StartApp().LoginAsync("anna"))).Count);
        Assert.Equal(2, Directory.GetFiles(data, "travel-old-*.json").Length);
    }

    [Fact]
    public async Task DamagedSharedFile_IsNotTouched()
    {
        var path = Path.Combine(_directory, "Data", "travel.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, "[{ \"Id\": ");
        var client = await StartApp().RegisterAsync("anna");

        Assert.Equal(HttpStatusCode.InternalServerError, (await client.GetAsync("/api/travel")).StatusCode);

        Assert.Equal("[{ \"Id\": ", await File.ReadAllTextAsync(path));
    }

    private string MergeTripsToSharedFile()
    {
        var data = Path.Combine(_directory, "Data");
        var plans = Directory.GetFiles(Path.Combine(data, "trips"))
            .SelectMany(file => JsonSerializer.Deserialize<List<TravelPlan>>(File.ReadAllText(file))!)
            .Append(new TravelPlan { Title = "From before accounts existed" });
        var json = JsonSerializer.Serialize(plans);
        File.WriteAllText(Path.Combine(data, "travel.json"), json);
        Directory.Delete(Path.Combine(data, "trips"), recursive: true);
        return json;
    }

    private TravelApp StartApp(
        int perUser = 10, int total = 45, long storage = 50 * 1024 * 1024, long totalStorage = 5L * 1024 * 1024 * 1024)
    {
        var limits = new UsageLimits
        {
            AiCallsPerUser = perUser,
            AiCallsTotal = total,
            StorageBytesPerUser = storage,
            StorageBytesTotal = totalStorage,
        };
        var app = new TravelApp(_directory, _ai.Address, limits, _time);
        _apps.Add(app);
        return app;
    }

    private static object Plan(int textLength = 10)
        => new { documents = new[] { new { fileName = "test.pdf", pageCount = 1, text = new string('a', textLength) } } };

    private static Task<HttpResponseMessage> ChatAsync(HttpClient client, string id, string message = "Hello")
        => client.PostAsJsonAsync($"/api/travel/{id}/chat", new { message });

    private static async Task<string> CreateTripAsync(HttpClient client, int textLength = 10)
    {
        var response = await client.PostAsJsonAsync("/api/travel", Plan(textLength));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;
    }

    private static async Task<List<JsonElement>> GetTripsAsync(HttpClient client)
        => (await client.GetFromJsonAsync<List<JsonElement>>("/api/travel"))!;

    private static async Task<string> ReadErrorAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        return (body.TryGetProperty("error", out var error) ? error : body.GetProperty("detail")).GetString()!;
    }
}
