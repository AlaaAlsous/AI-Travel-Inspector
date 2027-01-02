using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using AI_Travel_Inspector.Services;

namespace AI_Travel_Inspector.Tests;

public class AdminTests : IAsyncLifetime
{
    private const string Key = "test-key-test-key-test-key-test-key";

    private readonly string _directory = Directory.CreateTempSubdirectory("travel-inspector-tests-").FullName;
    private readonly FakeAiServer _ai = new();
    private readonly TestTimeProvider _time = new();
    private readonly List<TravelApp> _apps = new();
    private readonly HttpClient _admin = new();
    private readonly int _port = GetFreePort();

    public async ValueTask InitializeAsync()
    {
        await _ai.StartAsync();
        _admin.BaseAddress = new Uri($"http://localhost:{_port}/admin/v1/");
        _admin.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Key);
    }

    public async ValueTask DisposeAsync()
    {
        _admin.Dispose();
        foreach (var app in _apps)
            await app.DisposeAsync();
        await _ai.DisposeAsync();
        Environment.SetEnvironmentVariable("REGISTRATION_CODE", null);
        Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public async Task WrongKey_IsRefused()
    {
        StartApp();
        foreach (var key in new[] { null, "wrong", Key + "x" })
        {
            _admin.DefaultRequestHeaders.Authorization = key is null ? null : new AuthenticationHeaderValue("Bearer", key);
            Assert.Equal(HttpStatusCode.Unauthorized, (await _admin.GetAsync("status")).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await _admin.GetAsync("missing")).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await _admin.GetAsync("accounts")).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await _admin.DeleteAsync($"accounts/{Guid.NewGuid()}")).StatusCode);
        }
    }

    [Fact]
    public async Task NormalPort_KnowsNothingAboutTheAdminPart()
    {
        var client = StartApp().CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Key);

        Assert.Equal((await client.GetAsync("/missing")).StatusCode, (await client.GetAsync("/admin/v1/status")).StatusCode);
    }

    [Fact]
    public void ShortKey_StopsTheStart()
        => Assert.Throws<InvalidOperationException>(() => StartApp(key: "short"));

    [Fact]
    public async Task NoKey_StartsWithoutTheAdminPart()
    {
        var client = StartApp(key: "").CreateClient();

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/auth/me")).StatusCode);
        await Assert.ThrowsAsync<HttpRequestException>(() => _admin.GetAsync("status"));
    }

    [Fact]
    public async Task Status_ShowsEnvironmentAndUsage()
    {
        var app = StartApp();
        Assert.Equal(
            """{"settings":{"registration":"code","storagePerUserBytes":52428800,"storageTotalBytes":5368709120,"aiPerUser":10,"aiTotal":45,"aiPaused":false},"usage":{"accounts":0,"newAccounts":0,"storageBytes":0,"largestUserBytes":0,"aiToday":0}}""",
            await _admin.GetStringAsync("status"));

        var anna = await RegisterAsync(app, "anna", "family");
        await RegisterAsync(app, "bertil", "family");
        Assert.Equal(HttpStatusCode.OK, (await CreateTripAsync(anna)).StatusCode);
        var file = Assert.Single(new DirectoryInfo(Path.Combine(_directory, "Data", "trips")).GetFiles());

        var usage = (await ReadAsync(await _admin.GetAsync("status"))).GetProperty("usage");
        Assert.Equal(2, usage.GetProperty("accounts").GetInt32());
        Assert.Equal(file.Length, usage.GetProperty("storageBytes").GetInt64());
        Assert.Equal(file.Length, usage.GetProperty("largestUserBytes").GetInt64());
        Assert.Equal(1, usage.GetProperty("aiToday").GetInt32());
    }

    [Fact]
    public async Task Settings_SurviveARestart()
    {
        var app = StartApp();
        await ReadAsync(await PatchAsync("""{"registration":"closed","aiPerUser":20,"storagePerUserBytes":1024}"""));
        await app.DisposeAsync();
        _apps.Remove(app);

        var me = await StartApp().CreateClient().GetFromJsonAsync<JsonElement>("/api/auth/me");

        Assert.True(me.GetProperty("registrationClosed").GetBoolean());
        Assert.False(me.GetProperty("registrationCodeRequired").GetBoolean());
        var settings = (await ReadAsync(await _admin.GetAsync("status"))).GetProperty("settings");
        Assert.Equal(20, settings.GetProperty("aiPerUser").GetInt32());
        Assert.Equal(45, settings.GetProperty("aiTotal").GetInt32());
        Assert.Equal(1024, settings.GetProperty("storagePerUserBytes").GetInt64());
    }

    [Theory]
    [InlineData("{ \"Registration\": ")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("")]
    public async Task DamagedSettings_CloseNewAccountsButKeepTheAppRunning(string content)
    {
        Directory.CreateDirectory(Path.Combine(_directory, "Data"));
        await File.WriteAllTextAsync(Path.Combine(_directory, "Data", "app-settings.json"), content);
        var app = StartApp();

        Assert.Contains("closed", await ReadErrorAsync(await PostAccountAsync(app, "anna", "family")));

        await ReadAsync(await PatchAsync("""{"registration":"code"}"""));
        await RegisterAsync(app, "anna", "family");
    }

    [Theory]
    [InlineData("""{"registration":"open","aiPerUser":0}""", "invalid_request")]
    [InlineData("""{"registration":"open","aiPerUser":46}""", "invalid_request")]
    [InlineData("""{"registration":"open","aiPerUser":null}""", "invalid_request")]
    [InlineData("""{"registration":"open","aiTotal":99999999999}""", "invalid_request")]
    [InlineData("""{"registration":"open","storagePerUserBytes":1.5}""", "invalid_request")]
    [InlineData("""{"registration":"open","storageTotalBytes":1024}""", "invalid_request")]
    [InlineData("""{"registration":"open","aiPaused":"yes"}""", "invalid_request")]
    [InlineData("""{"registration":"OPEN"}""", "invalid_request")]
    [InlineData("""{"registration":"open","matches":1}""", "unsupported")]
    [InlineData("[]", "invalid_request")]
    [InlineData("{", "invalid_request")]
    [InlineData("", "invalid_request")]
    public async Task InvalidSettings_ChangeNothing(string body, string error)
    {
        StartApp();

        var response = await PatchAsync(body);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(error, await ReadErrorAsync(response));
        var settings = (await ReadAsync(await _admin.GetAsync("status"))).GetProperty("settings");
        Assert.Equal("code", settings.GetProperty("registration").GetString());
    }

    [Fact]
    public async Task Registration_FollowsTheModeAtOnce()
    {
        var app = StartApp();
        Assert.Equal("Wrong invite code.", await ReadErrorAsync(await PostAccountAsync(app, "anna", "")));

        await PatchAsync("""{"registration":"closed"}""");
        Assert.Equal("New accounts are closed right now.", await ReadErrorAsync(await PostAccountAsync(app, "anna", "family")));

        await PatchAsync("""{"registration":"open"}""");
        await RegisterAsync(app, "anna", "");

        await PatchAsync("""{"registration":"closed"}""");
        await app.LoginAsync("anna");
    }

    [Fact]
    public async Task CodeRequiredWithoutSharedCode_RefusesAnEmptyCode()
    {
        var app = StartApp(sharedCode: "");
        await PatchAsync("""{"registration":"code"}""");

        Assert.Equal("Wrong invite code.", await ReadErrorAsync(await PostAccountAsync(app, "anna", "")));
        await RegisterAsync(app, "anna", await CreateInviteAsync());
    }

    [Fact]
    public async Task PausedAi_StopsWithoutCounting()
    {
        var client = await RegisterAsync(StartApp(), "anna", "family");
        await PatchAsync("""{"aiPaused":true}""");

        var response = await CreateTripAsync(client);

        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        Assert.Contains("paused", await ReadErrorAsync(response));
        Assert.Equal(0, _ai.Calls);
        await PatchAsync("""{"aiPaused":false}""");
        Assert.Equal(HttpStatusCode.OK, (await CreateTripAsync(client)).StatusCode);
    }

    [Fact]
    public async Task LoweredLimits_ApplyAtOnceAndDeleteNothing()
    {
        var client = await RegisterAsync(StartApp(), "anna", "family");
        Assert.Equal(HttpStatusCode.OK, (await CreateTripAsync(client)).StatusCode);

        await PatchAsync("""{"storagePerUserBytes":100}""");
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await CreateTripAsync(client)).StatusCode);
        await PatchAsync("""{"storagePerUserBytes":1000000,"aiPerUser":1}""");
        Assert.Equal(HttpStatusCode.TooManyRequests, (await CreateTripAsync(client)).StatusCode);

        Assert.Single((await client.GetFromJsonAsync<List<JsonElement>>("/api/travel"))!);
    }

    [Fact]
    public async Task Invite_WorksOnceAndIsNeverListedWithItsCode()
    {
        var app = StartApp();
        var code = await CreateInviteAsync(" Anna ");
        Assert.Matches("^([2-9A-HJ-NP-Z]{5}-){3}[2-9A-HJ-NP-Z]{5}$", code);

        await RegisterAsync(app, "anna", code.ToLowerInvariant().Replace("-", " "));
        Assert.Equal("Wrong invite code.", await ReadErrorAsync(await PostAccountAsync(app, "bertil", code)));

        await CreateInviteAsync("Second");
        var text = await _admin.GetStringAsync("invites");
        var invites = JsonDocument.Parse(text).RootElement;
        Assert.Equal(["Second", "Anna"], invites.EnumerateArray().Select(x => x.GetProperty("note").GetString()));
        Assert.EndsWith("Z", invites[1].GetProperty("usedAt").GetString());
        Assert.DoesNotContain(code, text);
        Assert.DoesNotContain(code, await File.ReadAllTextAsync(Path.Combine(_directory, "Data", "invites.json")));
    }

    [Fact]
    public async Task Invite_IsKeptWhenTheUsernameIsTaken()
    {
        var app = StartApp();
        await RegisterAsync(app, "anna", "family");
        var code = await CreateInviteAsync();

        Assert.Equal("That username is taken.", await ReadErrorAsync(await PostAccountAsync(app, "Anna", code)));

        await RegisterAsync(app, "bertil", code);
    }

    [Fact]
    public async Task Invite_UsedByManyAtOnce_CreatesOneAccount()
    {
        var app = StartApp();
        var code = await CreateInviteAsync();

        var responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(i => PostAccountAsync(app, $"user{i}", code)));

        Assert.Single(responses, response => response.IsSuccessStatusCode);
    }

    [Fact]
    public async Task Invite_StopsWorkingWhenRemovedOrExpired()
    {
        var app = StartApp();
        var removed = await CreateInviteAsync();
        var id = (await ReadAsync(await _admin.GetAsync("invites")))[0].GetProperty("id").GetString();
        Assert.Equal(HttpStatusCode.NoContent, (await _admin.DeleteAsync($"invites/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await _admin.DeleteAsync($"invites/{id}")).StatusCode);
        Assert.False((await PostAccountAsync(app, "anna", removed)).IsSuccessStatusCode);

        var expired = await CreateInviteAsync();
        _time.Now += TimeSpan.FromDays(7);
        Assert.False((await PostAccountAsync(app, "anna", expired)).IsSuccessStatusCode);
    }

    [Theory]
    [InlineData("""{"note":5}""")]
    [InlineData("""{"note":"1234567890123456789012345678901234567890123456789012345678901"}""")]
    [InlineData("[]")]
    public async Task Invite_WithInvalidNote_IsRefused(string body)
    {
        StartApp();

        Assert.Equal(HttpStatusCode.BadRequest, (await _admin.PostAsync("invites", CreateBody(body))).StatusCode);
    }

    [Fact]
    public async Task Accounts_AreListedNewestFirstWithoutSecretsOrContent()
    {
        var app = StartApp();
        Assert.Equal("[]", await _admin.GetStringAsync("accounts"));
        var anna = await RegisterAsync(app, "anna", "family");
        await RegisterAsync(app, "bertil", "family");
        await CreateTripAsync(anna);

        var accounts = await ReadAsync(await _admin.GetAsync("accounts"));

        Assert.Equal(["bertil@example.com", "anna@example.com"], accounts.EnumerateArray().Select(x => x.GetProperty("name").GetString()));
        Assert.Equal(["id", "name", "createdAt", "storageBytes"], accounts[1].EnumerateObject().Select(x => x.Name));
        Assert.EndsWith("Z", accounts[1].GetProperty("createdAt").GetString());
        Assert.Equal(0, accounts[0].GetProperty("storageBytes").GetInt64());
        Assert.Equal(
            new FileInfo(TripsPath(accounts[1].GetProperty("id").GetString()!)).Length,
            accounts[1].GetProperty("storageBytes").GetInt64());
    }

    [Fact]
    public async Task DeletedAccount_LeavesNothingBehindAndOthersUntouched()
    {
        var app = StartApp();
        var anna = await RegisterAsync(app, "anna", "family");
        var annasPhone = await app.LoginAsync("anna");
        var bertil = await RegisterAsync(app, "bertil", "family");
        await CreateTripAsync(anna);
        await CreateTripAsync(bertil);
        var annasId = await GetAccountIdAsync("anna");
        var bertilsId = await GetAccountIdAsync("bertil");
        var oldCopy = Path.Combine(_directory, "Data", "travel-old-1.json");
        await File.WriteAllTextAsync(
            oldCopy, $$"""[{"UserId":"{{annasId}}","Title":"A"},{"UserId":"{{bertilsId}}","Title":"B"},{"Title":"C"}]""");
        await File.WriteAllTextAsync(TripsPath(annasId) + ".tmp", "interrupted");
        var bertilsTrips = await File.ReadAllTextAsync(TripsPath(bertilsId));

        Assert.Equal(HttpStatusCode.NoContent, (await _admin.DeleteAsync($"accounts/{annasId}")).StatusCode);

        foreach (var file in Directory.GetFiles(Path.Combine(_directory, "Data"), "*", SearchOption.AllDirectories))
        {
            Assert.DoesNotContain(annasId, file);
            Assert.DoesNotContain(annasId, await File.ReadAllTextAsync(file));
        }
        foreach (var client in new[] { anna, annasPhone })
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/travel")).StatusCode);
            var me = await client.GetFromJsonAsync<JsonElement>("/api/auth/me");
            Assert.Equal(JsonValueKind.Null, me.GetProperty("username").ValueKind);
        }
        var login = await app.CreateClient().PostAsJsonAsync(
            "/api/auth/login", new { username = "anna", password = "test-password" });
        Assert.Equal(HttpStatusCode.Unauthorized, login.StatusCode);

        Assert.Equal(bertilsTrips, await File.ReadAllTextAsync(TripsPath(bertilsId)));
        Assert.Single((await bertil.GetFromJsonAsync<List<JsonElement>>("/api/travel"))!);
        var copies = JsonDocument.Parse(await File.ReadAllTextAsync(oldCopy)).RootElement;
        Assert.Equal(["B", "C"], copies.EnumerateArray().Select(x => x.GetProperty("Title").GetString()));
        var usage = (await ReadAsync(await _admin.GetAsync("status"))).GetProperty("usage");
        Assert.Equal(1, usage.GetProperty("accounts").GetInt32());
        Assert.Equal(1, usage.GetProperty("aiToday").GetInt32());
    }

    [Fact]
    public async Task DeletedAccount_WithTheSameNameAgain_StartsEmptyAndOldLoginsStayOut()
    {
        var app = StartApp();
        var old = await RegisterAsync(app, "anna", "family");
        await CreateTripAsync(old);
        await _admin.DeleteAsync($"accounts/{await GetAccountIdAsync("anna")}");

        var created = await RegisterAsync(app, "anna", "family");

        Assert.Empty((await created.GetFromJsonAsync<List<JsonElement>>("/api/travel"))!);
        Assert.Equal(HttpStatusCode.Unauthorized, (await old.GetAsync("/api/travel")).StatusCode);
    }

    [Theory]
    [InlineData("create")]
    [InlineData("rebuild")]
    [InlineData("chat")]
    public async Task DeletedAccount_IsNotBroughtBackByARunningRequest(string action)
    {
        var client = await RegisterAsync(StartApp(), "anna", "family");
        var trip = await ReadAsync(await CreateTripAsync(client));
        var tripUrl = $"/api/travel/{trip.GetProperty("id").GetString()}";
        var id = await GetAccountIdAsync("anna");
        _ai.BeforeAnswer = async () =>
            Assert.Equal(HttpStatusCode.NoContent, (await _admin.DeleteAsync($"accounts/{id}")).StatusCode);

        var response = action switch
        {
            "create" => await CreateTripAsync(client),
            "rebuild" => await client.PutAsJsonAsync(tripUrl, TripRequest),
            _ => await client.PostAsJsonAsync($"{tripUrl}/chat", new { message = "Hello" }),
        };

        Assert.Equal(2, _ai.Calls);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Empty(Directory.GetFiles(Path.Combine(_directory, "Data", "trips")));
        Assert.DoesNotContain(id, await File.ReadAllTextAsync(Path.Combine(_directory, "Data", "ai-usage.json")));
    }

    [Fact]
    public async Task DeleteAccount_FinishesAnInterruptedRemoval()
    {
        await RegisterAsync(StartApp(), "anna", "family");
        var id = Guid.NewGuid().ToString();
        await _admin.GetAsync("accounts");
        await File.WriteAllTextAsync(TripsPath(id), "[]");

        Assert.Equal(HttpStatusCode.NoContent, (await _admin.DeleteAsync($"accounts/{id}")).StatusCode);

        Assert.False(File.Exists(TripsPath(id)));
    }

    [Theory]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    [InlineData("42")]
    [InlineData("..%2Fusers")]
    [InlineData("..%5Cusers")]
    public async Task DeleteAccount_WithUnknownId_ChangesNothing(string id)
    {
        var client = await RegisterAsync(StartApp(), "anna", "family");
        await CreateTripAsync(client);

        Assert.Equal(HttpStatusCode.NoContent, (await _admin.DeleteAsync($"accounts/{id}")).StatusCode);

        Assert.Single((await client.GetFromJsonAsync<List<JsonElement>>("/api/travel"))!);
    }

    private string TripsPath(string userId) => Path.Combine(_directory, "Data", "trips", userId + ".json");

    private async Task<string> GetAccountIdAsync(string username)
        => (await ReadAsync(await _admin.GetAsync("accounts"))).EnumerateArray()
            .Single(account => account.GetProperty("name").GetString() == $"{username}@example.com")
            .GetProperty("id").GetString()!;

    private TravelApp StartApp(string key = Key, string sharedCode = "family")
    {
        var app = new TravelApp(_directory, _ai.Address, new UsageLimits(), _time) { AdminKey = key, AdminPort = _port };
        _apps.Add(app);
        Environment.SetEnvironmentVariable("REGISTRATION_CODE", sharedCode);
        app.CreateClient().Dispose();
        return app;
    }

    private static Task<HttpResponseMessage> PostAccountAsync(TravelApp app, string username, string code)
        => app.CreateClient().PostAsJsonAsync("/api/auth/register",
            new { email = $"{username}@example.com", username, password = "test-password", code });

    private static async Task<HttpClient> RegisterAsync(TravelApp app, string username, string code)
    {
        Assert.Equal(HttpStatusCode.OK, (await PostAccountAsync(app, username, code)).StatusCode);
        return await app.LoginAsync(username);
    }

    private static object TripRequest
        => new { documents = new[] { new { fileName = "a.pdf", pageCount = 1, text = "text" } } };

    private static Task<HttpResponseMessage> CreateTripAsync(HttpClient client)
        => client.PostAsJsonAsync("/api/travel", TripRequest);

    private async Task<string> CreateInviteAsync(string note = "")
    {
        var response = await _admin.PostAsJsonAsync("invites", new { note });
        return (await ReadAsync(response)).GetProperty("code").GetString()!;
    }

    private Task<HttpResponseMessage> PatchAsync(string body) => _admin.PatchAsync("settings", CreateBody(body));

    private static StringContent CreateBody(string body) => new(body, Encoding.UTF8, "application/json");

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task<string> ReadErrorAsync(HttpResponseMessage response)
        => (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString()!;

    private static int GetFreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}
