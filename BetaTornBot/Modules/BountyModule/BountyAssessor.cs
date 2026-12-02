using System;
using System.Collections.Generic;
using System.Linq;

namespace BountyService;

/// <param name="HospitalEnd">When they leave hospital without any bounties (now, if they are not in hospital).</param>
/// <param name="BountyCount">How many claims on qualifying bounties are waiting on them.</param>
/// <param name="ExpectedOut">When they are expected to be out once the bounties have been claimed.</param>
/// <param name="WantedEnd">When they want to still be in hospital until.</param>
public sealed record BountyAssessment(long HospitalEnd, int BountyCount, long ExpectedOut, long WantedEnd)
{
    /// <summary>They will still be in hospital at the wanted time. Nothing to do.</summary>
    public bool IsCovered => ExpectedOut >= WantedEnd;

    public long ShortBySeconds => Math.Max(0, WantedEnd - ExpectedOut);
}

/// <summary>The rules of /bountyme. No network and no Discord, so they are easy to read and change.</summary>
internal static class BountyAssessor
{
    /// <summary>When the player leaves hospital if nobody touches them: their hospital end, or now if they are out.</summary>
    public static long HospitalEnd(BountyPlayer player, long now) =>
        player.IsInHospital && player.Until > now ? player.Until : now;

    /// <summary>
    /// How many claims on bounties that count: reward at least the minimum, not expired. A bounty that can be
    /// claimed 3 times counts as 3.
    /// </summary>
    public static int CountQualifying(IEnumerable<PlayerBounty> bounties, long now) =>
        bounties
            .Where(b => b.Reward >= BountySettings.MinReward)
            .Where(b => b.ValidUntil == 0 || b.ValidUntil > now)
            .Sum(b => Math.Max(1, b.Quantity));

    public static BountyAssessment Assess(long hospitalEnd, int bountyCount, long wantedEnd)
    {
        long expectedOut = hospitalEnd + bountyCount * BountySettings.HoursPerBounty * 3600L;
        return new BountyAssessment(hospitalEnd, bountyCount, expectedOut, wantedEnd);
    }

    /// <summary>
    /// Did the person who took a request do what they chose?
    /// A bounty counts if there are more qualifying bounties than when they took it (or the hospital time
    /// grew because it was already claimed). An attack counts if the player is now in hospital longer than before.
    /// </summary>
    /// <param name="currentHospitalUntil">When their hospital stay ends now, or 0 if they are not in hospital.</param>
    public static bool ClaimCompleted(
        string job, long claimHospitalEnd, int claimBountyCount, long currentHospitalUntil, int currentBountyCount)
    {
        bool hospitalGrew = currentHospitalUntil > claimHospitalEnd;
        return job == "bounty"
            ? currentBountyCount > claimBountyCount || hospitalGrew
            : hospitalGrew;
    }
}
