using System;
using System.Collections.Generic;
using System.Linq;

namespace EnemyTracker;

/// <summary>
/// The latest list of enemy members, kept in memory so the pick list in Discord can answer instantly
/// (Discord only gives a command three seconds to suggest names). The watcher refreshes it.
/// </summary>
internal static class EnemyDirectory
{
    private static volatile EnemySnapshot _snapshot = new(null, Array.Empty<EnemyMember>());

    public static IReadOnlyList<EnemyMember> Members => _snapshot.Members;

    /// <summary>The ranked war the list belongs to, or null if none is running.</summary>
    public static long? WarId => _snapshot.WarId;

    public static void Update(EnemySnapshot snapshot) => _snapshot = snapshot;

    public static EnemyMember? Find(long id) => Members.FirstOrDefault(m => m.Id == id);

    /// <summary>Members whose name or id contains the typed text, best matches first. Discord shows at most 25.</summary>
    public static IEnumerable<EnemyMember> Search(string typed, int max = 25)
    {
        typed = (typed ?? "").Trim();

        return Members
            .Where(m => typed.Length == 0
                        || m.Name.Contains(typed, StringComparison.OrdinalIgnoreCase)
                        || m.Id.ToString().Contains(typed, StringComparison.Ordinal))
            .OrderByDescending(m => m.Name.StartsWith(typed, StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(m => m.IsInHospital)          // people in hospital are the interesting ones
            .ThenBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
            .Take(max);
    }
}
