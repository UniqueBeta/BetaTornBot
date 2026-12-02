namespace BountyService;

/// <summary>The numbers that decide how /bountyme judges a request. Change them here.</summary>
public static class BountySettings
{
    /// <summary>Where the requests (and who took them) are saved.</summary>
    public const string DefaultDatabasePath = "bounty.db";

    /// <summary>How much hospital time one bounty is expected to add.</summary>
    public const int HoursPerBounty = 3;

    /// <summary>A bounty only counts if its reward is at least this much (in dollars).</summary>
    public const long MinReward = 150_000;

    /// <summary>Requests older than this many days are deleted. Their buttons stop working.</summary>
    public const int KeepRequestsDays = 1;

    /// <summary>How often running requests are rechecked. Each running request costs two Torn calls per check.</summary>
    public static readonly System.TimeSpan CheckInterval = System.TimeSpan.FromSeconds(60);

    /// <summary>How long a person has to finish after pressing a button before it is checked.</summary>
    public static readonly System.TimeSpan ClaimCheckDelay = System.TimeSpan.FromSeconds(30);

    /// <summary>If Torn can't answer for this long after the check was due, the claim is let through unchecked.</summary>
    public static readonly System.TimeSpan ClaimGiveUp = System.TimeSpan.FromMinutes(5);

    /// <summary>How often the service looks for claims that are due.</summary>
    public static readonly System.TimeSpan ClaimPollInterval = System.TimeSpan.FromSeconds(5);
}
