using System.Text.Json.Serialization;

namespace AI_Travel_Inspector.Models;

public class BookingSuggestion
{
    public string Type { get; set; } = "Other";
    public string Title { get; set; } = "";
    public string StartDate { get; set; } = "";
    public string EndDate { get; set; } = "";
    public int Adults { get; set; }
    public List<BookingLink> Links { get; set; } = new();

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<BookingOffer>? Offers { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PriceRange { get; set; }

    [JsonIgnore]
    public PlaceSearch Search { get; set; } = new();
}

public record BookingOffer(string Title, string Details, string Price, string Site, string Url);

public record PriceQuestion(string? Title, string? Query);

public record PlaceSearch(
    string From = "",
    string To = "",
    string Keyword = "",
    double Latitude = 0,
    double Longitude = 0,
    string Currency = "EUR",
    string Country = "",
    string FromAirport = "",
    string ToAirport = "",
    string Hotel = "")
{
    public bool HasPlace => (Latitude, Longitude) != (0, 0);
}

public record BookingLink(string Site, string Url);

public record ChatAnswer(string Text, List<BookingSuggestion> Bookings, string? Language = null, PriceQuestion? Prices = null)
{
    public ChatTurn ToTurn() => new()
    {
        Role = "assistant",
        Content = Text,
        Bookings = Bookings.Count > 0 ? Bookings : null,
    };
}
