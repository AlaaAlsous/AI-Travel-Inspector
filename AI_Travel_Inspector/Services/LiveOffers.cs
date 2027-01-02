using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AI_Travel_Inspector.Models;

namespace AI_Travel_Inspector.Services;

// Reads real offers from the services that Kiwi.com, trivago and Peek run for AI assistants (MCP).
// They get the places, dates and number of adults, and nothing about the user.
public class LiveOffers(HttpClient http, IConfiguration configuration, ILogger<LiveOffers> logger)
{
    private const int MaxOffers = 3;
    private const int MaxTextLength = 120;
    private const double GoodReview = 8;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    private bool IsOn => !"off".Equals(configuration["LIVE_TRAVEL_SEARCH"]?.Trim(), StringComparison.OrdinalIgnoreCase);

    public async Task AddAsync(IReadOnlyList<BookingSuggestion> bookings)
    {
        if (IsOn)
            await Task.WhenAll(bookings.Select(AddAsync));
    }

    private async Task AddAsync(BookingSuggestion booking)
    {
        try
        {
            using var timeout = new CancellationTokenSource(Timeout);
            var offers = booking.Type switch
            {
                "Flight" when booking.StartDate != "" => await FindFlightsAsync(booking, timeout.Token),
                "Hotel" when booking.EndDate != "" => await FindHotelsAsync(booking, timeout.Token),
                "Activity" when booking.Search.HasPlace || booking.Search.To != "" => await FindActivitiesAsync(booking, timeout.Token),
                _ => [],
            };
            booking.Offers = offers.Count > 0 ? offers : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException
            or InvalidOperationException or KeyNotFoundException or FormatException or IOException)
        {
            // The links still work, so a service that is down must not stop the answer.
            logger.LogWarning(ex, "Could not read live offers for {Type}", booking.Type);
        }
    }

    private async Task<List<BookingOffer>> FindFlightsAsync(BookingSuggestion booking, CancellationToken token)
    {
        var arguments = new Dictionary<string, object>
        {
            ["flyFrom"] = GetCity(booking.Search.From),
            ["flyTo"] = GetCity(booking.Search.To),
            ["departureDate"] = ToKiwiDate(booking.StartDate),
            ["adults"] = booking.Adults,
            ["currency"] = booking.Search.Currency,
        };
        if (booking.EndDate != "")
            arguments["returnDate"] = ToKiwiDate(booking.EndDate);

        var flights = await GetFlightsAsync(arguments, token);
        if (flights.Count == 0 && booking.Search is { FromAirport: not "", ToAirport: not "" })
        {
            // Kiwi.com does not know every spelling of a city, such as its name in another language.
            arguments["flyFrom"] = booking.Search.FromAirport;
            arguments["flyTo"] = booking.Search.ToAirport;
            flights = await GetFlightsAsync(arguments, token);
        }

        booking.PriceRange = DescribeRange(
            flights
                .Where(flight => GetText(flight, "priceFormatted") != "")
                .Select(flight => (flight.GetProperty("price").GetDouble(), GetText(flight, "priceFormatted"))),
            "total",
            "flights");
        var cheapest = flights.OrderBy(flight => flight.GetProperty("price").GetDouble()).Take(2);
        var fastest = flights.OrderBy(flight => flight.GetProperty("totalDurationSeconds").GetDouble()).Take(1);

        return Collect(cheapest.Concat(fastest).Concat(flights), flight => new BookingOffer(
            string.Join(", ", GetLegs(flight)
                .SelectMany(leg => leg.GetProperty("segments").EnumerateArray())
                .Select(segment => GetText(segment, "carrierName"))
                .Distinct()),
            string.Join(" · ", GetLegs(flight).Select((leg, index) => $"{(index == 0 ? "Out" : "Back")}: {DescribeLeg(leg)}")),
            $"{GetText(flight, "priceFormatted")} total",
            "Kiwi.com",
            GetText(flight, "bookingUrl")), "kiwi.com");
    }

    private async Task<List<JsonElement>> GetFlightsAsync(Dictionary<string, object> arguments, CancellationToken token)
        => GetData(await CallAsync("https://mcp.kiwi.com", "search-flight", arguments, token), "itineraries");

    private async Task<List<BookingOffer>> FindHotelsAsync(BookingSuggestion booking, CancellationToken token)
    {
        var arguments = new Dictionary<string, object>
        {
            ["arrival"] = booking.StartDate,
            ["departure"] = booking.EndDate,
            ["adults"] = booking.Adults,
            ["rooms"] = (booking.Adults + 1) / 2,
            ["currency"] = booking.Search.Currency,
        };
        if (booking.Search.Country != "")
            arguments["country"] = booking.Search.Country;

        var tool = "trivago-accommodation-search";
        if (booking.Search.HasPlace && booking.Search.Hotel == "")
        {
            tool = "trivago-accommodation-radius-search";
            arguments["latitude"] = booking.Search.Latitude;
            arguments["longitude"] = booking.Search.Longitude;
        }
        else
        {
            arguments["query"] = booking.Search.Hotel == ""
                ? booking.Search.To
                : $"{booking.Search.Hotel}, {GetCity(booking.Search.To)}";
        }

        var result = await CallAsync("https://mcp.trivago.com/mcp", tool, arguments, token);
        var hotels = GetData(result, "accommodations")
            .Select(hotel => (Hotel: hotel, Deals: GetPublicDeals(hotel)))
            .Where(x => x.Deals.Count > 0)
            .Select(x => (x.Hotel, Deal: x.Deals[0], x.Deals))
            .ToList();
        var name = booking.Search.Hotel;
        var isNamed = false;
        if (name != "")
        {
            var words = GetWords(name);
            var named = hotels
                .Select(x => (Item: x, Words: GetWords(GetText(x.Hotel, "accommodation_name"))))
                .Where(x => x.Words.Count > 0 && (x.Words.IsSubsetOf(words) || words.IsSubsetOf(x.Words)))
                .OrderBy(x => Math.Abs(x.Words.Count - words.Count))
                .Select(x => x.Item)
                .Take(1)
                .ToList();
            isNamed = named.Count == 1;
            if (isNamed)
                hotels = named;
        }

        // For one hotel the range is between the booking sites, else between the hotels.
        booking.PriceRange = DescribeRange(
            (isNamed ? hotels.SelectMany(x => x.Deals) : hotels.Select(x => x.Deal))
                .Select(deal => GetText(deal, "price_per_stay"))
                .Select(price => ((double)GetDigits(price), price)),
            "total",
            isNamed ? "booking sites" : "hotels");
        var ordered = hotels
            .OrderByDescending(x => GetNumber(GetText(x.Hotel, "review_rating")) >= GoodReview)
            .ThenBy(x => GetDigits(GetText(x.Deal, "price_per_stay")));

        return Collect(ordered, x =>
        {
            var stars = GetText(x.Hotel, "hotel_rating");
            return new BookingOffer(
                GetText(x.Hotel, "accommodation_name"),
                string.Join(" · ", new[]
                {
                    stars is "" or "0" ? "" : $"{stars} stars",
                    $"{GetText(x.Hotel, "review_rating")}/10 ({GetText(x.Hotel, "review_count")} reviews)",
                    GetText(x.Hotel, "distance"),
                    $"via {GetText(x.Deal, "advertiser")}",
                }.Where(part => part != "")),
                $"{GetText(x.Deal, "price_per_night")}/night, {GetText(x.Deal, "price_per_stay")} total",
                "trivago",
                GetText(x.Deal, "deal_url"));
        }, "trivago");
    }

    private async Task<List<BookingOffer>> FindActivitiesAsync(BookingSuggestion booking, CancellationToken token)
    {
        var arguments = new Dictionary<string, object>();
        if (booking.Search.HasPlace)
            arguments["latLng"] = string.Create(
                CultureInfo.InvariantCulture, $"{booking.Search.Latitude},{booking.Search.Longitude}");
        else if (await FindRegionAsync(booking.Search.To, token) is { } region)
            arguments["regionId"] = region;
        else
            return [];

        if (booking.Search.Keyword != "")
            arguments["query"] = booking.Search.Keyword;
        if (booking.StartDate != "")
            arguments["startDate"] = booking.StartDate;
        if (booking.EndDate != "")
            arguments["endDate"] = booking.EndDate;

        var result = await CallAsync("https://mcp.peek.com", "search_experiences", arguments, token);
        var matches = Regex.Matches(
            GetAllText(result),
            @"^• (?<title>.+?)(?: - [^\n]*)?\n\s+ID: (?<id>\w+)\n(?:\s+Average Rating: (?<rating>[\d.]+)/5 \((?<reviews>\d+) reviews\)\n)?\s+Booking URL: (?<url>\S+)",
            RegexOptions.Multiline);

        var ids = matches.DistinctBy(match => match.Groups["url"].Value)
            .ToDictionary(match => match.Groups["url"].Value, match => match.Groups["id"].Value);
        var offers = Collect(matches, match => new BookingOffer(
            match.Groups["title"].Value,
            match.Groups["rating"].Success
                ? $"{GetNumber(match.Groups["rating"].Value).ToString("0.0", CultureInfo.InvariantCulture)}/5 ({match.Groups["reviews"].Value} reviews)"
                : "",
            "",
            "Peek",
            match.Groups["url"].Value), "peek.com");
        var prices = await Task.WhenAll(offers.Select(offer => GetActivityPriceAsync(ids[offer.Url], token)));
        booking.PriceRange = DescribeRange(
            prices.Where(price => price != "").Select(price => (GetNumber(price.Split(' ')[1].Replace(",", "")), price)),
            "",
            "tours shown");
        return offers.Zip(prices, (offer, price) => offer with { Price = price == "" ? "" : $"from {price}" }).ToList();
    }

    private async Task<string> GetActivityPriceAsync(string id, CancellationToken token)
    {
        try
        {
            var result = await CallAsync("https://mcp.peek.com", "experience_details", new() { ["id"] = id }, token);
            var match = Regex.Match(GetAllText(result), @"\*\*Price:\*\* (?<price>[A-Z]{3} \d[\d,]*(?:\.\d+)?)");
            return match.Groups["price"].Value;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException
            or InvalidOperationException or KeyNotFoundException or IOException)
        {
            logger.LogWarning(ex, "Could not read the price of an activity");
            return "";
        }
    }

    // Without accents, so that "Grand Hôtel" and "Hotel Grand" are the same name.
    private static HashSet<string> GetWords(string name)
        => Regex.Matches(Regex.Replace(name.Normalize(NormalizationForm.FormD), @"\p{M}", "").ToLowerInvariant(), @"\w+")
            .Select(match => match.Value)
            .ToHashSet();

    private static string? DescribeRange(IEnumerable<(double Amount, string Text)> prices, string unit, string kind)
    {
        var ordered = prices.Where(price => price.Amount is > 0 and < long.MaxValue).OrderBy(price => price.Amount).ToList();
        return ordered.Count < 2 || ordered[0].Amount == ordered[^1].Amount
            ? null
            : $"{ordered[0].Text} – {ordered[^1].Text} {unit}".TrimEnd() + $" ({ordered.Count} {kind})";
    }

    private async Task<string?> FindRegionAsync(string place, CancellationToken token)
    {
        var city = GetCity(place);
        var result = await CallAsync(
            "https://mcp.peek.com", "search_regions", new() { ["query"] = city, ["limit"] = 10 }, token);
        var match = Regex.Match(
            GetAllText(result), $@"{Regex.Escape(city)}\b[^\n]*?ID: (?<id>\w+)", RegexOptions.IgnoreCase);
        return match.Success ? match.Groups["id"].Value : null;
    }

    private static string GetCity(string place) => place.Split(',', '،')[0].Trim();

    private static string GetAllText(JsonElement result)
        => string.Join("\n", result.GetProperty("content").EnumerateArray().Select(part => GetText(part, "text")));

    private async Task<JsonElement> CallAsync(
        string address, string tool, Dictionary<string, object> arguments, CancellationToken token)
    {
        var (_, session) = await SendAsync(address, null, new
        {
            jsonrpc = "2.0",
            id = 1,
            method = "initialize",
            @params = new
            {
                protocolVersion = "2025-06-18",
                capabilities = new { },
                clientInfo = new { name = "travel-assistant", version = "1.0" },
            },
        }, token);
        await SendAsync(address, session, new { jsonrpc = "2.0", method = "notifications/initialized" }, token);
        var (body, _) = await SendAsync(address, session, new
        {
            jsonrpc = "2.0",
            id = 2,
            method = "tools/call",
            @params = new { name = tool, arguments },
        }, token);

        using var document = JsonDocument.Parse(body);
        if (!document.RootElement.TryGetProperty("result", out var result)
            || (result.TryGetProperty("isError", out var isError) && isError.ValueKind == JsonValueKind.True))
            throw new InvalidOperationException($"{tool} refused the search.");
        return result.Clone();
    }

    private async Task<(string Body, string? Session)> SendAsync(
        string address, string? session, object message, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, address) { Content = JsonContent.Create(message) };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        request.Headers.Add("MCP-Protocol-Version", "2025-06-18");
        if (session is not null)
            request.Headers.Add("Mcp-Session-Id", session);

        using var response = await http.SendAsync(request, token);
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadAsStringAsync(token);
        if (response.Content.Headers.ContentType?.MediaType == "text/event-stream")
            body = body.Split('\n').LastOrDefault(line => line.StartsWith("data:"))?[5..] ?? "";

        return (body, response.Headers.TryGetValues("Mcp-Session-Id", out var values) ? values.First() : session);
    }

    // Only links to the service itself are kept.
    private static List<BookingOffer> Collect<T>(IEnumerable<T> items, Func<T, BookingOffer> create, string site)
        => items.Select(create)
            .Where(offer => offer.Title != "" && IsOwnLink(offer.Url, site))
            .DistinctBy(offer => offer.Url)
            .Take(MaxOffers)
            .Select(offer => offer with { Title = Shorten(offer.Title), Details = Shorten(offer.Details) })
            .ToList();

    private static bool IsOwnLink(string url, string site)
        => Uri.TryCreate(url, UriKind.Absolute, out var uri)
            && uri.Scheme == Uri.UriSchemeHttps
            && Regex.IsMatch(uri.Host, site == "trivago"
                ? @"^(www\.)?trivago\.(com?\.)?[a-z]{2,3}\z"
                : $@"^(www\.)?{Regex.Escape(site)}\z");

    private static List<JsonElement> GetData(JsonElement result, string name)
        => result.GetProperty("structuredContent").GetProperty(name).EnumerateArray().ToList();

    private static IEnumerable<JsonElement> GetLegs(JsonElement flight)
        => new[] { "outbound", "inbound" }
            .Where(name => flight.TryGetProperty(name, out var leg) && leg.ValueKind == JsonValueKind.Object)
            .Select(flight.GetProperty);

    private static string DescribeLeg(JsonElement leg)
    {
        var departure = leg.GetProperty("departureTime").GetDateTime();
        var arrival = leg.GetProperty("arrivalTime").GetDateTime();
        var days = (arrival.Date - departure.Date).Days;
        var stops = leg.GetProperty("stops").GetInt32();
        return string.Create(CultureInfo.InvariantCulture,
            $"{GetText(leg, "from")} {departure:HH:mm} → {GetText(leg, "to")} {arrival:HH:mm}{(days > 0 ? $" +{days}d" : "")}, ")
            + (stops == 0 ? "direct" : stops == 1 ? "1 stop" : $"{stops} stops");
    }

    // A price for trivago members only would be wrong for everyone else.
    private static List<JsonElement> GetPublicDeals(JsonElement hotel)
        => hotel.GetProperty("deals").EnumerateArray()
            .Where(deal => !deal.TryGetProperty("price_attributes", out var attributes)
                || attributes.ValueKind != JsonValueKind.Array
                || attributes.EnumerateArray().All(attribute => GetText(attribute, "id") != "trivagoMemberExclusive"))
            .OrderBy(deal => GetDigits(GetText(deal, "price_per_stay")))
            .ToList();

    private static string GetText(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.String or JsonValueKind.Number
            ? value.ToString()
            : "";

    private static double GetNumber(string text)
        => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? number : 0;

    private static long GetDigits(string price)
        => long.TryParse(Regex.Replace(Regex.Replace(price, @"[.,]\d{1,2}(?=\D*\z)", ""), @"\D", ""), out var number)
            ? number
            : long.MaxValue;

    private static string ToKiwiDate(string date)
        => DateOnly.ParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture)
            .ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);

    private static string Shorten(string text) => text.Length <= MaxTextLength ? text : text[..MaxTextLength].TrimEnd() + "…";
}
