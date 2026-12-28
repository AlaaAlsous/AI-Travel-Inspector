namespace AI_Travel_Inspector.Tests;

public class TestTimeProvider : TimeProvider
{
    // Close to the real time, since the test client drops login cookies that have expired.
    public DateTimeOffset Now { get; set; } = new(DateTime.UtcNow.Date.AddHours(12), TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => Now;
}
