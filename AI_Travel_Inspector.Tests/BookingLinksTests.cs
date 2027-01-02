using AI_Travel_Inspector.Models;
using AI_Travel_Inspector.Services;

namespace AI_Travel_Inspector.Tests;

public class BookingLinksTests
{
    private static readonly DateOnly Today = new(2030, 1, 1);

    [Theory]
    [InlineData("Flight")]
    [InlineData("Hotel")]
    [InlineData("Transport")]
    [InlineData("Car")]
    [InlineData("Activity")]
    [InlineData("Restaurant")]
    [InlineData("Unknown")]
    public void Links_OnlyGoToKnownSites(string type)
    {
        var booking = Create(new()
        {
            Type = type,
            What = "https://evil.example/?a=1&b=2",
            From = "//evil.example",
            To = "x&url=https://evil.example#",
            FromAirport = "../",
            ToAirport = "FCO\n",
            StartDate = "2030-02-01",
        });

        Assert.All(booking.Links, link =>
        {
            Assert.Contains(new Uri(link.Url).Host, new[] { "www.google.com", "www.booking.com", "www.kayak.com" });
            Assert.DoesNotContain("&url=", link.Url);
            Assert.DoesNotContain("#", link.Url);
        });
        Assert.DoesNotContain(booking.Links, link => link.Site == "KAYAK");
    }

    [Fact]
    public void Dates_ThatMakeNoSenseAreLeftOut()
    {
        Assert.Equal(("", ""), GetDates("2029-12-31", "2030-02-01"));
        Assert.Equal(("2030-02-01", ""), GetDates("2030-02-01", "2030-01-15"));
        Assert.Equal(("", ""), GetDates("soon", "2030-02-01"));
        Assert.Equal(("2030-01-01", "2030-01-02"), GetDates("2030-01-01", "2030-01-02"));
    }

    [Fact]
    public void Nothing_IsMadeOfEmptySearches()
        => Assert.Empty(BookingLinks.Create([null, new(), new() { Type = "Flight", To = "Rome" }], Today));

    private static (string, string) GetDates(string start, string end)
    {
        var booking = Create(new() { Type = "Hotel", To = "Rome", StartDate = start, EndDate = end });
        return (booking.StartDate, booking.EndDate);
    }

    private static BookingSuggestion Create(BookingSearch search) => Assert.Single(BookingLinks.Create([search], Today));
}
