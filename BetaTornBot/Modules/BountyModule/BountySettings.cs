namespace BountyService;

/// <summary>The numbers that decide how /bountyme judges a request. Change them here.</summary>
public static class BountySettings
{
    /// <summary>Where the requests (and who took them) are saved.</summary>
    public const string DefaultDatabasePath = "bounty.db";

    /// <summary>How much hospital time one bounty is expected to add.</summary>
    public const int HoursPerBounty = 4;

    /// <summary>A bounty only counts if its reward is at least this much (in dollars).</summary>
    public const long MinReward = 150_000;

    /// <summary>Requests older than this many days are deleted. Their buttons stop working.</summary>
    public const int KeepRequestsDays = 1;

    /// <summary>How often running requests are rechecked. Each running request costs two Torn calls per check.</summary>
    public static readonly System.TimeSpan CheckInterval = System.TimeSpan.FromSeconds(60);
}
