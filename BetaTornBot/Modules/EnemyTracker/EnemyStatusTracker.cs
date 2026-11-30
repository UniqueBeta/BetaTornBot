using System;
using System.Collections.Generic;
using System.Linq;

namespace EnemyTracker;

public enum EnemyEventKind
{
    /// <summary>The enemy is about to leave hospital (30 seconds or less to go).</summary>
    LeavingHospitalSoon,

    /// <summary>The enemy left hospital before their timer ran out (a medical item, or a revive).</summary>
    LeftHospitalEarly,

    /// <summary>The enemy took a flight out of Torn.</summary>
    FlewOutOfTorn,
}

/// <param name="Seconds">For a warning: seconds until they leave. For an early exit: how many seconds early they left. For a flight: seconds until they land (0 if unknown).</param>
public sealed record EnemyEvent(EnemyEventKind Kind, EnemyMember Member, long Seconds);

/// <summary>
/// Remembers what each enemy was doing at the last look and says when something worth a message happened:
/// about to leave hospital, left hospital early, or flew out of Torn.
/// No network and no Discord in here, so the rules are easy to read and change.
/// </summary>
internal sealed class EnemyStatusTracker
{
    // What we saw last time: were they in hospital, until when, which hospital stay already got its warning,
    // and were they already on a plane out of Torn.
    private sealed record Seen(bool InHospital, long Until, long WarnedUntil, bool FlyingOut);

    private readonly Dictionary<long, Seen> _seen = new();

    /// <summary>Looks at one enemy right now. Returns the thing to tell people about, or null.</summary>
    public EnemyEvent? Observe(EnemyMember member, long now)
    {
        _seen.TryGetValue(member.Id, out var before);

        bool inHospital = member.IsInHospital && member.Until > now;
        long warnedUntil = before?.WarnedUntil ?? 0;
        EnemyEvent? result = null;

        if (inHospital)
        {
            // Rule 1: warn once per hospital stay when 30 seconds or less are left.
            long secondsLeft = member.Until - now;
            bool alreadyWarned = Math.Abs(member.Until - warnedUntil) <= EnemyTrackerSettings.SameStaySlackSeconds;

            if (secondsLeft <= EnemyTrackerSettings.WarningSeconds && !alreadyWarned)
            {
                result = new EnemyEvent(EnemyEventKind.LeavingHospitalSoon, member, secondsLeft);
                warnedUntil = member.Until;
            }
        }
        else if (before is { InHospital: true } && member.IsOkay)
        {
            // Rule 2: they were in hospital and are now Okay. If that happened well before their timer
            // ran out, they got out early.
            long secondsEarly = before.Until - now;
            if (secondsEarly > EnemyTrackerSettings.EarlyExitSlackSeconds)
                result = new EnemyEvent(EnemyEventKind.LeftHospitalEarly, member, secondsEarly);
        }

        // Rule 3: they were not on a plane out of Torn at the last look and now they are. Someone who is
        // already in the air the first time we see them has no earlier look to compare with, so no message.
        bool flyingOut = member.IsFlyingOut;
        if (result is null && before is { FlyingOut: false } && flyingOut)
        {
            long secondsToLanding = member.Until > now ? member.Until - now : 0;
            result = new EnemyEvent(EnemyEventKind.FlewOutOfTorn, member, secondsToLanding);
        }

        _seen[member.Id] = new Seen(inHospital, inHospital ? member.Until : before?.Until ?? 0, warnedUntil, flyingOut);
        return result;
    }

    /// <summary>Forgets everyone except these enemies, so an old look can't cause a wrong message later.</summary>
    public void KeepOnly(IReadOnlySet<long> enemyIds)
    {
        foreach (long id in _seen.Keys.Where(id => !enemyIds.Contains(id)).ToList())
            _seen.Remove(id);
    }
}
