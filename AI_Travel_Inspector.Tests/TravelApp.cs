using System.Net.Http.Json;
using AI_Travel_Inspector.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace AI_Travel_Inspector.Tests;

public class TravelApp : WebApplicationFactory<Program>
{
    private readonly string _directory;
    private readonly UsageLimits _limits;
    private readonly TimeProvider _timeProvider;

    public TravelApp(string directory, string aiAddress, UsageLimits limits, TimeProvider timeProvider)
    {
        _directory = directory;
        _limits = limits;
        _timeProvider = timeProvider;
        Environment.SetEnvironmentVariable("OPENAI_ENDPOINT", aiAddress);
        Environment.SetEnvironmentVariable("OPENAI_KEY", "test");
        Environment.SetEnvironmentVariable("OPENAI_DEPLOYMENT", "test");
        Environment.SetEnvironmentVariable("REGISTRATION_CODE", "");
    }

    public string AdminKey { get; init; } = "";
    public int AdminPort { get; init; }
    public string WebSearchModel { get; init; } = "test-search";
    public FakeTravelSites TravelSites { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("ADMIN_API_KEY", AdminKey);
        builder.UseSetting("ADMIN_API_PORT", AdminPort.ToString());
        builder.UseSetting("WEB_SEARCH_MODEL", WebSearchModel);
        builder.UseContentRoot(_directory);
        builder.ConfigureLogging(logging => logging.ClearProviders());
        builder.ConfigureTestServices(services =>
        {
            services.AddSingleton(_limits);
            services.AddSingleton(_timeProvider);
            services.AddHttpClient<LiveOffers>().ConfigurePrimaryHttpMessageHandler(() => TravelSites);
        });
    }

    public async Task<HttpClient> RegisterAsync(string username)
    {
        var client = CreateClient();
        var response = await client.PostAsJsonAsync("/api/auth/register", new { email = $"{username}@example.com", username, password = "test-password" });
        response.EnsureSuccessStatusCode();
        return client;
    }

    public async Task<HttpClient> LoginAsync(string username)
    {
        var client = CreateClient();
        var response = await client.PostAsJsonAsync("/api/auth/login", new { username, password = "test-password" });
        response.EnsureSuccessStatusCode();
        return client;
    }
}
