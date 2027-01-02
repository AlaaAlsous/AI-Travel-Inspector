using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AI_Travel_Inspector.Services;

namespace AI_Travel_Inspector.Tests;

public class BookingTests : IAsyncLifetime
{
    private const string Flights = """
        {"structuredContent":{"itineraries":[
        {"price":900,"priceFormatted":"900 SEK","totalDurationSeconds":30000,"bookingUrl":"https://kiwi.com.evil.example/u/1",
         "outbound":{"from":"ARN","to":"FCO","departureTime":"2030-03-10T07:30:00","arrivalTime":"2030-03-10T10:40:00","stops":0,"segments":[{"carrierName":"Trap Air"}]}},
        {"price":1000,"priceFormatted":"1000 SEK","totalDurationSeconds":20000,"bookingUrl":"https://kiwi.com/u/2",
         "outbound":{"from":"ARN","to":"FCO","departureTime":"2030-03-10T20:45:00","arrivalTime":"2030-03-11T08:15:00","stops":1,"segments":[{"carrierName":"Air One"},{"carrierName":"Air Two"}]},
         "inbound":{"from":"FCO","to":"ARN","departureTime":"2030-03-17T11:15:00","arrivalTime":"2030-03-17T14:30:00","stops":0,"segments":[{"carrierName":"Air One"}]}}]}}
        """;

    private const string Hotels = """
        {"structuredContent":{"accommodations":[
        {"accommodation_name":"Cheap But Bad","hotel_rating":1,"review_rating":"5.1","review_count":"10","distance":"1 km",
         "deals":[{"advertiser":"A","price_per_night":"100 kr","price_per_stay":"700 kr","deal_url":"https://www.trivago.se/1","price_attributes":[]}]},
        {"accommodation_name":"Good But Dear","hotel_rating":4,"review_rating":"9.0","review_count":"1,000","distance":"1 km",
         "deals":[{"advertiser":"A","price_per_night":"2 000 kr","price_per_stay":"14 000 kr","deal_url":"https://www.trivago.se/2"}]},
        {"accommodation_name":"Good And Fair","hotel_rating":3,"review_rating":"8.5","review_count":"500","distance":"2 km",
         "deals":[{"advertiser":"Member","price_per_night":"1 kr","price_per_stay":"7 kr","deal_url":"https://www.trivago.se/3","price_attributes":[{"id":"trivagoMemberExclusive","name":"x"}]},
                  {"advertiser":"Open","price_per_night":"1 000 kr","price_per_stay":"7 000 kr","deal_url":"https://www.trivago.se/4","price_attributes":[]}]}]}}
        """;

    private readonly string _directory = Directory.CreateTempSubdirectory("travel-inspector-tests-").FullName;
    private readonly FakeAiServer _ai = new();
    private readonly TestTimeProvider _time = new();
    private TravelApp _app = null!;
    private HttpClient _client = null!;

    public async ValueTask InitializeAsync()
    {
        await _ai.StartAsync();
        _app = new TravelApp(_directory, _ai.Address, new UsageLimits { AiCallsPerUser = 4 }, _time);
        _client = await _app.RegisterAsync("anna");
    }

    public async ValueTask DisposeAsync()
    {
        await _app.DisposeAsync();
        await _ai.DisposeAsync();
        Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public async Task Flights_AreReadByTheAiAndShownWithTheirPrices()
    {
        _app.TravelSites.Results["search-flight"] = Flights;
        _ai.Answers.Enqueue(Answer("Draft", Search("Flight")));
        _ai.Answers.Enqueue("**Take** Air One");

        var turn = await AskAsync("Rome in March");

        Assert.Equal("Take Air One", turn.GetProperty("content").GetString());
        Assert.Contains("Air One, Air Two", _ai.LastRequest);
        Assert.Contains("1000 SEK total", _ai.LastRequest);
        Assert.Equal(2, _ai.Calls);
        var offer = Assert.Single(GetOffers(turn));
        Assert.Equal("https://kiwi.com/u/2", offer.GetProperty("url").GetString());
        Assert.Equal(
            "Out: ARN 20:45 → FCO 08:15 +1d, 1 stop · Back: FCO 11:15 → ARN 14:30, direct",
            offer.GetProperty("details").GetString());
        var (_, arguments) = Assert.Single(_app.TravelSites.Searches);
        Assert.Equal("Rome", arguments.GetProperty("flyTo").GetString());
        Assert.Equal("10/03/2030", arguments.GetProperty("departureDate").GetString());
        Assert.Equal("17/03/2030", arguments.GetProperty("returnDate").GetString());
    }

    [Fact]
    public async Task Flights_AreSearchedByAirportWhenTheCityGivesNothing()
    {
        _app.TravelSites.Results["search-flight"] = """{"structuredContent":{"itineraries":[]}}""";
        _ai.Answers.Enqueue(Answer("Draft", Search("Flight")));

        Assert.Empty(GetOffers(await AskAsync("Rome in March")));

        Assert.Equal(
            ["Rome", "FCO"],
            _app.TravelSites.Searches.Select(search => search.Arguments.GetProperty("flyTo").GetString()));
    }

    [Fact]
    public async Task Hotels_StartWithTheCheapestGoodOneAtAPriceForEveryone()
    {
        _app.TravelSites.Results["trivago-accommodation-radius-search"] = Hotels;
        _ai.Answers.Enqueue(Answer("Draft", Search("Hotel")));

        var offers = GetOffers(await AskAsync("Hotel in Rome"));

        Assert.Equal(
            ["Good And Fair", "Good But Dear", "Cheap But Bad"],
            offers.Select(offer => offer.GetProperty("title").GetString()));
        Assert.Equal("1 000 kr/night, 7 000 kr total", offers[0].GetProperty("price").GetString());
    }

    [Fact]
    public async Task Hotels_AreFoundByNameWhenTheAiGivesNoCoordinates()
    {
        _app.TravelSites.Results["trivago-accommodation-search"] = Hotels;
        _ai.Answers.Enqueue(Answer("Draft", Search("Hotel", latitude: 0, longitude: 0)));

        Assert.NotEmpty(GetOffers(await AskAsync("Hotel in Rome")));

        Assert.Equal("Rome, Italy", Assert.Single(_app.TravelSites.Searches).Arguments.GetProperty("query").GetString());
    }

    [Fact]
    public async Task Activities_AreReadFromTheText()
    {
        _app.TravelSites.Results["search_experiences"] = JsonSerializer.Serialize(new
        {
            content = new[]
            {
                new
                {
                    type = "text",
                    text = "Found 2:\n\n  • Rome - ID: r1\n\n• Food Tour: Wine - Via A, Rome (41.9, 12.4)\n  ID: a1\n"
                        + "  Average Rating: 4.66/5 (52 reviews)\n  Booking URL: https://www.peek.com/b/a1?x=1\n  Nice.\n\n"
                        + "• New Tour - Via B, Rome (41.9, 12.4)\n  ID: a2\n  Booking URL: https://www.peek.com/b/a2\n",
                },
            },
        });
        _ai.Answers.Enqueue(Answer("Draft", Search("Activity")));

        var offers = GetOffers(await AskAsync("Food tour"));

        Assert.Equal(["Food Tour: Wine", "New Tour"], offers.Select(offer => offer.GetProperty("title").GetString()));
        Assert.Equal("4.7/5 (52 reviews)", offers[0].GetProperty("details").GetString());
    }

    [Fact]
    public async Task SiteThatIsDown_LeavesTheAnswerAndTheLinks()
    {
        _ai.Answers.Enqueue(Answer("Draft", Search("Flight"), Search("Hotel")));

        var turn = await AskAsync("Rome in March");

        Assert.Equal("Draft", turn.GetProperty("content").GetString());
        Assert.Equal(1, _ai.Calls);
        Assert.Empty(GetOffers(turn));
        Assert.All(
            turn.GetProperty("bookings").EnumerateArray(),
            booking => Assert.Equal(2, booking.GetProperty("links").GetArrayLength()));
    }

    [Fact]
    public async Task LimitReachedBeforeTheSecondAnswer_StillShowsTheOffers()
    {
        for (var i = 0; i < 3; i++)
            await AskAsync("Hello");
        _app.TravelSites.Results["search-flight"] = Flights;
        _ai.Answers.Enqueue(Answer("Draft", Search("Flight")));

        var turn = await AskAsync("Rome in March");

        Assert.Equal("Draft", turn.GetProperty("content").GetString());
        Assert.Single(GetOffers(turn));
        Assert.Equal(4, _ai.Calls);
    }

    [Fact]
    public async Task PastDates_AreNotSearchedFor()
    {
        _app.TravelSites.Results["search-flight"] = Flights;
        _ai.Answers.Enqueue(Answer("Draft", Search("Flight", start: "2020-03-10", end: "2020-03-17")));

        var booking = Assert.Single((await AskAsync("Rome")).GetProperty("bookings").EnumerateArray());

        Assert.Equal("", booking.GetProperty("startDate").GetString());
        Assert.Empty(_app.TravelSites.Searches);
    }

    [Fact]
    public async Task EveryAnswer_MustBeInTheLanguageOfTheUser()
    {
        _app.TravelSites.Results["search-flight"] = Flights;
        _ai.Answers.Enqueue(Answer("Draft", Search("Flight")));

        await AskAsync("أريد السفر إلى روما");

        Assert.Equal(2, _ai.Requests.Count);
        Assert.All(_ai.Requests, request => Assert.Contains("language of the user", request));
    }

    [Fact]
    public async Task EarlierQuestions_AreUsedOnlyForTheSameUserAndOnlyWhileTheTripExists()
    {
        await AskAsync("I love sushi");
        await AskAsync("Where next?");
        Assert.Contains("Asked: I love sushi", _ai.LastRequest);

        var other = await _app.RegisterAsync("bertil");
        await other.PostAsJsonAsync("/api/travel/chat", new { message = "Where next?" });
        Assert.DoesNotContain("sushi", _ai.LastRequest);

        foreach (var trip in (await _client.GetFromJsonAsync<List<JsonElement>>("/api/travel"))!)
            await _client.DeleteAsync($"/api/travel/{trip.GetProperty("id").GetString()}");
        await AskAsync("And now?");
        Assert.DoesNotContain("sushi", _ai.LastRequest);
    }

    [Fact]
    public async Task TripRemovedWhileTheAiAnswers_IsNotReportedAsSaved()
    {
        await AskAsync("Hello");
        var id = Assert.Single((await _client.GetFromJsonAsync<List<JsonElement>>("/api/travel"))!).GetProperty("id").GetString();
        _ai.BeforeAnswer = () => _client.DeleteAsync($"/api/travel/{id}");

        var response = await _client.PostAsJsonAsync($"/api/travel/{id}/chat", new { message = "More" });

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Empty((await _client.GetFromJsonAsync<List<JsonElement>>("/api/travel"))!);
    }

    [Fact]
    public async Task FilesAddedOnTwoDevices_DoNotReplaceEachOther()
    {
        await AskAsync("Hello");
        var id = Assert.Single((await _client.GetFromJsonAsync<List<JsonElement>>("/api/travel"))!).GetProperty("id").GetString();
        _ai.BeforeAnswer = async () =>
        {
            _ai.BeforeAnswer = null;
            Assert.Equal(HttpStatusCode.OK, (await AddFileAsync(id, "phone.pdf")).StatusCode);
        };

        Assert.Equal(HttpStatusCode.Conflict, (await AddFileAsync(id, "computer.pdf")).StatusCode);

        var trip = Assert.Single((await _client.GetFromJsonAsync<List<JsonElement>>("/api/travel"))!);
        Assert.Equal("phone.pdf", Assert.Single(trip.GetProperty("documents").EnumerateArray()).GetProperty("fileName").GetString());
    }

    [Fact]
    public async Task SameFileSentAgain_IsNotSavedTwice()
    {
        await AskAsync("Hello");
        var id = await GetOnlyTripIdAsync();
        await AddFileAsync(id, "ticket.pdf");
        var calls = _ai.Calls;

        var response = await AddFileAsync(id, "ticket.pdf");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("documents").GetArrayLength());
        Assert.Equal(calls, _ai.Calls);
    }

    [Fact]
    public async Task AnswerWithOffers_KnowsTheUsersOwnBookings()
    {
        await AskAsync("Hello");
        var id = await GetOnlyTripIdAsync();
        await AddFileAsync(id, "ticket.pdf");
        _app.TravelSites.Results["search-flight"] = Flights;
        _ai.Answers.Enqueue(Answer("Draft", Search("Flight")));

        await _client.PostAsJsonAsync($"/api/travel/{id}/chat", new { message = "And a flight home?" });

        Assert.Contains("SEARCH RESULTS", _ai.LastRequest);
        Assert.Contains("Title: Test trip", _ai.LastRequest);
    }

    [Fact]
    public async Task LongAnswer_DoesNotPushItsOffersOutOfTheChat()
    {
        Environment.SetEnvironmentVariable("OPENAI_MAX_INPUT_CHARS", "3000");
        try
        {
            await using var app = new TravelApp(_directory, _ai.Address, new UsageLimits(), _time);
            app.TravelSites.Results["search-flight"] = Flights;
            var client = await app.RegisterAsync("carin");
            _ai.Answers.Enqueue(Answer("Draft", Search("Flight")));
            _ai.Answers.Enqueue(new string('x', 5000));
            var trip = await (await client.PostAsJsonAsync("/api/travel/chat", new { message = "To Rome" }))
                .Content.ReadFromJsonAsync<JsonElement>();

            await client.PostAsJsonAsync(
                $"/api/travel/{trip.GetProperty("id").GetString()}/chat", new { message = "Which is best?" });

            Assert.Contains("1000 SEK total", _ai.LastRequest);
            Assert.Contains("To Rome", _ai.LastRequest);
        }
        finally
        {
            Environment.SetEnvironmentVariable("OPENAI_MAX_INPUT_CHARS", null);
        }
    }

    [Fact]
    public async Task NamedHotel_IsSearchedForByItsName()
    {
        _app.TravelSites.Results["trivago-accommodation-search"] = Hotels;
        _ai.Answers.Enqueue(Answer("Draft", Search("Hotel", what: "Hotel Artemide")));

        var turn = await AskAsync("Hotel Artemide in Rome");

        Assert.Equal(
            "Hotel Artemide, Rome",
            Assert.Single(_app.TravelSites.Searches).Arguments.GetProperty("query").GetString());
        Assert.All(
            Assert.Single(turn.GetProperty("bookings").EnumerateArray()).GetProperty("links").EnumerateArray(),
            link => Assert.Contains("Hotel%20Artemide", link.GetProperty("url").GetString()));
    }

    [Fact]
    public async Task SlightlyWrongJson_IsStillUnderstood()
    {
        _ai.Answers.Enqueue(
            """{"answer":"Hi","bookings":[{"type":"Hotel","to":"Rome","adults":"2","latitude":null,"longitude":null}]}""");

        var turn = await AskAsync("Hotel in Rome");

        Assert.Equal("Hi", turn.GetProperty("content").GetString());
        Assert.Equal(2, Assert.Single(turn.GetProperty("bookings").EnumerateArray()).GetProperty("adults").GetInt32());
    }

    [Theory]
    [InlineData("""{"language":"English","answer":"Cut o""")]
    [InlineData("""{"language":"English","answer":"","bookings":[]}""")]
    public async Task BrokenJson_IsNeverShownOrSaved(string answer)
    {
        _ai.Answers.Enqueue(answer);

        var response = await _client.PostAsJsonAsync("/api/travel/chat", new { message = "Hello" });

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Empty((await _client.GetFromJsonAsync<List<JsonElement>>("/api/travel"))!);
    }

    private async Task<string?> GetOnlyTripIdAsync()
        => Assert.Single((await _client.GetFromJsonAsync<List<JsonElement>>("/api/travel"))!).GetProperty("id").GetString();

    private Task<HttpResponseMessage> AddFileAsync(string? id, string fileName)
        => _client.PutAsJsonAsync($"/api/travel/{id}", new
        {
            addToExisting = true,
            documents = new[] { new { fileName, pageCount = 1, text = "text" } },
        });

    private async Task<JsonElement> AskAsync(string message)
    {
        var response = await _client.PostAsJsonAsync("/api/travel/chat", new { message });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("chatHistory").EnumerateArray().Last();
    }

    private static List<JsonElement> GetOffers(JsonElement turn)
        => turn.GetProperty("bookings").EnumerateArray()
            .Where(booking => booking.TryGetProperty("offers", out _))
            .SelectMany(booking => booking.GetProperty("offers").EnumerateArray())
            .ToList();

    private static string Answer(string text, params object[] bookings)
        => JsonSerializer.Serialize(new { answer = text, bookings });

    private static object Search(
        string type, string start = "2030-03-10", string end = "2030-03-17", double latitude = 41.9, double longitude = 12.5,
        string what = "")
        => new
        {
            type,
            what = type == "Activity" ? "Food tour" : what,
            from = "Stockholm",
            to = "Rome, Italy",
            fromAirport = "ARN",
            toAirport = "FCO",
            startDate = start,
            endDate = end,
            adults = 2,
            keyword = "food",
            latitude,
            longitude,
            currency = "SEK",
            userCountry = "SE",
        };
}
