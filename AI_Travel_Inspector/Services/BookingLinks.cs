using System.Globalization;
using System.Text.RegularExpressions;
using AI_Travel_Inspector.Models;

namespace AI_Travel_Inspector.Services;

public class BookingSearch
{
    public string? Type { get; set; }
    public string? What { get; set; }
    public string? From { get; set; }
    public string? To { get; set; }
    public string? FromAirport { get; set; }
    public string? ToAirport { get; set; }
    public string? StartDate { get; set; }
    public string? EndDate { get; set; }
    public int? Adults { get; set; }
    public string? Keyword { get; set; }
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }
    public string? Currency { get; set; }
    public string? UserCountry { get; set; }
}

// The AI only says what to search for. The addresses are made here, so it cannot send anyone to a made-up site.
public static class BookingLinks
{
    private const int MaxSuggestions = 6;
    private const int MaxTextLength = 100;
    private const int MaxAdults = 9;

    public static List<BookingSuggestion> Create(IEnumerable<BookingSearch?>? searches, DateOnly today)
        => (searches ?? [])
            .Select(search => search is null ? null : Create(search, today))
            .OfType<BookingSuggestion>()
            .Take(MaxSuggestions)
            .ToList();

    private static BookingSuggestion? Create(BookingSearch search, DateOnly today)
    {
        var what = Clean(search.What);
        var from = Clean(search.From);
        var to = Clean(search.To);
        var adults = Math.Clamp(search.Adults ?? 1, 1, MaxAdults);

        var start = ParseDate(search.StartDate);
        var end = ParseDate(search.EndDate);
        if (start < today)
            start = null;
        if (start is null || end < start)
            end = null;

        var type = search.Type ?? "";
        var (title, links) = type switch
        {
            "Flight" when from != "" && to != "" => ($"{from} → {to}", FlightLinks(search, from, to, start, end, adults)),
            "Hotel" when to != "" => (what == "" ? to : what, HotelLinks(what, to, start, end, adults)),
            "Transport" when from != "" && to != "" => ($"{from} → {to}", [MapsRoute(from, to)]),
            "Car" when to != "" => (to, [MapsSearch($"car rental in {to}")]),
            "Activity" or "Restaurant" when what != "" => (what, [MapsSearch(Join(what, to))]),
            _ when what != "" => (what, [WebSearch(Join(what, to))]),
            _ => ("", new List<BookingLink>()),
        };
        if (links.Count == 0)
            return null;

        return new BookingSuggestion
        {
            Type = type is "Flight" or "Hotel" or "Transport" or "Car" or "Activity" or "Restaurant" ? type : "Other",
            Title = title,
            StartDate = Format(start),
            EndDate = Format(end),
            Adults = type is "Flight" or "Hotel" ? adults : 0,
            Links = links,
            Search = new PlaceSearch(
                from,
                to,
                Clean(search.Keyword),
                Math.Clamp(search.Latitude ?? 0, -90, 90),
                Math.Clamp(search.Longitude ?? 0, -180, 180),
                GetCode(search.Currency, 3, "EUR"),
                GetCode(search.UserCountry, 2, ""),
                GetCode(search.FromAirport, 3, ""),
                GetCode(search.ToAirport, 3, ""),
                type == "Hotel" ? what : ""),
        };
    }

    private static List<BookingLink> FlightLinks(
        BookingSearch search, string from, string to, DateOnly? start, DateOnly? end, int adults)
    {
        var people = adults == 1 ? "1 adult" : $"{adults} adults";
        var query = $"{(start is not null && end is null ? "One way flights" : "Flights")} from {from} to {to}"
            + (start is null ? "" : $" on {Format(start)}")
            + (end is null ? "" : $" through {Format(end)}")
            + $" for {people}";
        var links = new List<BookingLink>
        {
            new("Google Flights", $"https://www.google.com/travel/flights?q={Uri.EscapeDataString(query)}"),
        };

        var fromAirport = GetCode(search.FromAirport, 3, "");
        var toAirport = GetCode(search.ToAirport, 3, "");
        if (start is not null && fromAirport != "" && toAirport != "")
            links.Add(new("KAYAK", $"https://www.kayak.com/flights/{fromAirport}-{toAirport}/{Format(start)}"
                + (end is null ? "" : $"/{Format(end)}")
                + (adults == 1 ? "" : $"/{adults}adults")));
        return links;
    }

    private static List<BookingLink> HotelLinks(string hotel, string city, DateOnly? start, DateOnly? end, int adults)
    {
        var place = Join(hotel, city);
        var hasDates = start is not null && end > start;
        var query = (hotel == "" ? $"hotels in {place}" : place)
            + (hasDates ? $" from {Format(start)} to {Format(end)}" : "")
            + $" for {adults} {(adults == 1 ? "adult" : "adults")}";
        return
        [
            new("Google Hotels", $"https://www.google.com/travel/search?q={Uri.EscapeDataString(query)}"),
            new("Booking.com", $"https://www.booking.com/searchresults.html?ss={Uri.EscapeDataString(place)}"
                + (hasDates ? $"&checkin={Format(start)}&checkout={Format(end)}" : "")
                + $"&group_adults={adults}&no_rooms=1&group_children=0"),
        ];
    }

    private static BookingLink MapsSearch(string query)
        => new("Google Maps", $"https://www.google.com/maps/search/?api=1&query={Uri.EscapeDataString(query)}");

    private static BookingLink MapsRoute(string from, string to)
        => new("Google Maps", "https://www.google.com/maps/dir/?api=1"
            + $"&origin={Uri.EscapeDataString(from)}&destination={Uri.EscapeDataString(to)}&travelmode=transit");

    private static BookingLink WebSearch(string query)
        => new("Google", $"https://www.google.com/search?q={Uri.EscapeDataString(query)}");

    private static string Join(string what, string place)
        => what == "" ? place : place == "" || what.Contains(place, StringComparison.OrdinalIgnoreCase) ? what : $"{what} {place}";

    private static string GetCode(string? code, int length, string fallback)
    {
        code = code?.Trim().ToUpperInvariant() ?? "";
        return Regex.IsMatch(code, $@"^[A-Z]{{{length}}}\z") ? code : fallback;
    }

    private static string Clean(string? text)
    {
        var clean = Regex.Replace(text ?? "", @"[\s\p{C}]+", " ").Trim();
        return clean.Length <= MaxTextLength ? clean : clean[..MaxTextLength].TrimEnd();
    }

    private static DateOnly? ParseDate(string? value)
        => DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date
            : null;

    private static string Format(DateOnly? date) => date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "";
}
