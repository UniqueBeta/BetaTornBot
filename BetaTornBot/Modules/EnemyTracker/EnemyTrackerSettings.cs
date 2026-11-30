using System;

namespace EnemyTracker;

/// <summary>The numbers that decide how the enemy tracker behaves. Change them here.</summary>
public static class EnemyTrackerSettings
{
    /// <summary>Where the "who listens to whom" list is saved.</summary>
    public const string DefaultDatabasePath = "enemytracker.db";

    /// <summary>
    /// Where alerts are posted. Leave it null to post in the channel each person used /listen-enemy in.
    /// To always use one channel, put its id here, e.g. 123456789012345678UL (right-click the channel, Copy Channel ID).
    /// </summary>
    public static readonly ulong? AlertChannelId = 1573609171759136860;

    /// <summary>One message pings at most this many people; with more listeners it is sent as several messages.</summary>
    public const int MaxPingsPerMessage = 40;

    /// <summary>Send the warning when an enemy has this many seconds or less left in hospital.</summary>
    public const int WarningSeconds = 45;

    /// <summary>
    /// How often Torn is asked while someone is listening. The warning can arrive up to this many seconds
    /// later than the exact 30 second mark, so keep it well below WarningSeconds.
    /// </summary>
    public static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(5);

    /// <summary>How often the enemy list is refreshed while nobody is listening (it feeds the pick list).</summary>
    public static readonly TimeSpan IdleInterval = TimeSpan.FromSeconds(60);

    /// <summary>
    /// An enemy who leaves hospital more than this many seconds before their timer ran out counts as leaving
    /// early. A few seconds of slack stops clock differences from being reported.
    /// </summary>
    public const int EarlyExitSlackSeconds = 3;

    /// <summary>A hospital end time that moves by no more than this is treated as the same stay (no second warning).</summary>
    public const int SameStaySlackSeconds = 5;

    /// <summary>How long the enemy faction is remembered before the ranked wars are checked again.</summary>
    public static readonly TimeSpan EnemyFactionCache = TimeSpan.FromDays(1);
}
