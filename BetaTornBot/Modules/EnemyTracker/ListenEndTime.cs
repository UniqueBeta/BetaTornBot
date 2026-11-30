using System;
using System.Globalization;
using System.Text.RegularExpressions;

namespace EnemyTracker;

/// <summary>Reads the optional end time of a listen, as typed in Discord.</summary>
public static class ListenEndTime
{
    // 2h, 90m, 1h30m, 1h 30m
    private static readonly Regex Duration = new(
        @"^\s*(?:(?<h>\d+)\s*h)?\s*(?:(?<m>\d+)\s*m)?\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// Accepts a length of time (2h, 90m, 1h30m), a UTC clock time (18:30, meaning the next time it is 18:30),
    /// or a UTC date and time (2026-12-01 18:30). Torn time is UTC.
    /// </summary>
    /// <param name="text">What the person typed.</param>
    /// <param name="now">The current time.</param>
    /// <param name="end">The end time, when the text could be read.</param>
    /// <param name="error">What was wrong, when it couldn't.</param>
    public static bool TryParse(string text, DateTimeOffset now, out DateTimeOffset end, out string error)
    {
        end = default;
        error = "";
        text = (text ?? "").Trim();

        const string Help = "Use a length of time like 2h or 90m, or a UTC time like 18:30 or 2026-12-01 18:30.";

        var match = Duration.Match(text);
        if (text.Length > 0 && match.Success && (match.Groups["h"].Success || match.Groups["m"].Success))
        {
            int hours = match.Groups["h"].Success ? int.Parse(match.Groups["h"].Value, CultureInfo.InvariantCulture) : 0;
            int minutes = match.Groups["m"].Success ? int.Parse(match.Groups["m"].Value, CultureInfo.InvariantCulture) : 0;
            end = now.AddHours(hours).AddMinutes(minutes);
        }
        else if (TimeOnly.TryParseExact(text, "H:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var clock))
        {
            var today = new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero) + clock.ToTimeSpan();
            end = today > now ? today : today.AddDays(1);
        }
        else if (DateTimeOffset.TryParseExact(text, "yyyy-MM-dd H:mm", CultureInfo.InvariantCulture,
                     DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var dateTime))
        {
            end = dateTime;
        }
        else
        {
            error = $"I couldn't read '{text}' as an end time. {Help}";
            return false;
        }

        if (end <= now)
        {
            error = "That end time has already passed.";
            return false;
        }

        return true;
    }
}
