using System;
using System.Collections.Generic;

namespace EnemyTracker;

/// <summary>The enemy faction right now: which ranked war it is, and its members. WarId is null when no war is running.</summary>
public sealed record EnemySnapshot(long? WarId, IReadOnlyList<EnemyMember> Members);

/// <summary>An enemy faction member and what they are doing right now.</summary>
/// <param name="State">Torn's status state: Okay, Hospital, Traveling, Abroad, Jail...</param>
/// <param name="Until">When the status ends (unix seconds). Only meaningful in hospital.</param>
public sealed record EnemyMember(long Id, string Name, int Level, string State, long Until, string Description)
{
    public bool IsInHospital => string.Equals(State, "Hospital", StringComparison.OrdinalIgnoreCase);
    public bool IsOkay => string.Equals(State, "Okay", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// On a plane out of Torn. Torn describes the way out as "Traveling to Mexico" and the way back as
    /// "Returning to Torn from Mexico", and both have the state Traveling.
    /// </summary>
    public bool IsFlyingOut =>
        string.Equals(State, "Traveling", StringComparison.OrdinalIgnoreCase)
        && !Description.StartsWith("Returning", StringComparison.OrdinalIgnoreCase);

    /// <summary>On a plane back to Torn ("Returning to Torn from Mexico").</summary>
    public bool IsReturning =>
        string.Equals(State, "Traveling", StringComparison.OrdinalIgnoreCase)
        && Description.StartsWith("Returning", StringComparison.OrdinalIgnoreCase);

    /// <summary>Where they are flying back from, taken from "Returning to Torn from Mexico". Empty if it can't be read.</summary>
    public string Origin
    {
        get
        {
            const string Marker = " from ";
            int at = Description.LastIndexOf(Marker, StringComparison.OrdinalIgnoreCase);
            return at < 0 ? "" : Description[(at + Marker.Length)..].Trim();
        }
    }

    /// <summary>Where they are flying to, taken from "Traveling to Mexico". Empty if it can't be read.</summary>
    public string Destination
    {
        get
        {
            const string Marker = "Traveling to ";
            int at = Description.IndexOf(Marker, StringComparison.OrdinalIgnoreCase);
            return at < 0 ? "" : Description[(at + Marker.Length)..].Trim();
        }
    }
}
