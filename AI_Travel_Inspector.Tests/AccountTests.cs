using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AI_Travel_Inspector.Models;
using AI_Travel_Inspector.Services;
using Microsoft.AspNetCore.Identity;

namespace AI_Travel_Inspector.Tests;

public class AccountTests : IAsyncLifetime
{
    private const string Password = "test-password";

    private readonly string _directory = Directory.CreateTempSubdirectory("travel-inspector-tests-").FullName;
    private TravelApp _app = null!;

    public ValueTask InitializeAsync()
    {
        _app = new TravelApp(_directory, "http://127.0.0.1:1", new UsageLimits(), TimeProvider.System);
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        await _app.DisposeAsync();
        Directory.Delete(_directory, recursive: true);
    }

    [Theory]
    [InlineData("anna@example.com")]
    [InlineData(" ANNA@Example.com ")]
    [InlineData("anna.a")]
    [InlineData("Anna.A")]
    public async Task Login_WorksWithEmailAndUsername(string login)
    {
        await RegisterAsync("anna@example.com", "anna.a");
        var client = _app.CreateClient();

        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(client, login)).StatusCode);

        var me = await GetMeAsync(client);
        Assert.Equal("anna.a", me.GetProperty("username").GetString());
        Assert.Equal("anna@example.com", me.GetProperty("email").GetString());
    }

    [Theory]
    [InlineData("bertil@example.com", Password)]
    [InlineData("anna@example.com", "wrong-password")]
    [InlineData("", Password)]
    [InlineData("@", Password)]
    public async Task Login_RefusesWrongEmailOrPassword(string login, string password)
    {
        await RegisterAsync("anna@example.com", "anna");

        Assert.Equal(HttpStatusCode.Unauthorized, (await LoginAsync(_app.CreateClient(), login, password)).StatusCode);
    }

    [Theory]
    [InlineData("")]
    [InlineData("anna")]
    [InlineData("anna@example")]
    [InlineData("an na@example.com")]
    [InlineData("anna@@example.com")]
    [InlineData("anna@example.com\0")]
    public async Task Register_RefusesAnInvalidEmail(string email)
        => Assert.Equal("Enter a valid email address.", await ReadErrorAsync(await PostAccountAsync(email, "anna")));

    [Fact]
    public async Task Register_RefusesATakenEmailOrUsername()
    {
        await RegisterAsync("anna@example.com", "anna");

        Assert.Contains("already has an account", await ReadErrorAsync(await PostAccountAsync("Anna@Example.com", "other")));
        Assert.Contains("username is taken", await ReadErrorAsync(await PostAccountAsync("other@example.com", "ANNA")));
    }

    [Fact]
    public async Task Register_SameEmailManyTimesAtOnce_CreatesOneAccount()
    {
        var responses = await Task.WhenAll(
            Enumerable.Range(0, 8).Select(i => PostAccountAsync("anna@example.com", $"user{i}")));

        Assert.Single(responses, response => response.IsSuccessStatusCode);
    }

    [Fact]
    public async Task OldAccount_LogsInWithUsernameAndCanAddAnEmail()
    {
        await WriteOldAccountAsync("anna");
        var client = _app.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(client, "anna")).StatusCode);
        Assert.Equal(JsonValueKind.Null, (await GetMeAsync(client)).GetProperty("email").ValueKind);

        Assert.Equal("Wrong password.", await ReadErrorAsync(await PostEmailAsync(client, "anna@example.com", "wrong-password")));
        Assert.Equal(HttpStatusCode.Unauthorized, (await LoginAsync(_app.CreateClient(), "anna@example.com")).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await PostEmailAsync(client, "anna@example.com")).StatusCode);

        Assert.Equal("anna@example.com", (await GetMeAsync(client)).GetProperty("email").GetString());
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(_app.CreateClient(), "anna@example.com")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(_app.CreateClient(), "anna")).StatusCode);
    }

    [Fact]
    public async Task Email_CanBeChangedButNotToSomeoneElses()
    {
        var anna = await RegisterAsync("anna@example.com", "anna");
        await RegisterAsync("bertil@example.com", "bertil");

        Assert.Contains("already has an account", await ReadErrorAsync(await PostEmailAsync(anna, "BERTIL@example.com")));
        Assert.Equal(HttpStatusCode.NoContent, (await PostEmailAsync(anna, "Anna@example.com")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await PostEmailAsync(anna, "new@example.com")).StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, (await LoginAsync(_app.CreateClient(), "anna@example.com")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(_app.CreateClient(), "new@example.com")).StatusCode);
    }

    [Fact]
    public async Task Email_NeedsALogin()
        => Assert.Equal(
            HttpStatusCode.Unauthorized, (await PostEmailAsync(_app.CreateClient(), "anna@example.com")).StatusCode);

    private async Task WriteOldAccountAsync(string username)
    {
        var hash = new PasswordHasher<User>().HashPassword(new User(), Password);
        var data = Directory.CreateDirectory(Path.Combine(_directory, "Data")).FullName;
        await File.WriteAllTextAsync(Path.Combine(data, "users.json"), JsonSerializer.Serialize(new[]
        {
            new { Id = Guid.NewGuid().ToString(), Username = username, PasswordHash = hash, CreatedAt = DateTime.UtcNow },
        }));
    }

    private Task<HttpResponseMessage> PostAccountAsync(string email, string username)
        => _app.CreateClient().PostAsJsonAsync("/api/auth/register", new { email, username, password = Password });

    private async Task<HttpClient> RegisterAsync(string email, string username)
    {
        Assert.Equal(HttpStatusCode.OK, (await PostAccountAsync(email, username)).StatusCode);
        return await _app.LoginAsync(username);
    }

    private static Task<HttpResponseMessage> LoginAsync(HttpClient client, string username, string password = Password)
        => client.PostAsJsonAsync("/api/auth/login", new { username, password });

    private static Task<HttpResponseMessage> PostEmailAsync(HttpClient client, string email, string password = Password)
        => client.PostAsJsonAsync("/api/auth/email", new { email, password });

    private static Task<JsonElement> GetMeAsync(HttpClient client)
        => client.GetFromJsonAsync<JsonElement>("/api/auth/me");

    private static async Task<string> ReadErrorAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString()!;
    }
}
