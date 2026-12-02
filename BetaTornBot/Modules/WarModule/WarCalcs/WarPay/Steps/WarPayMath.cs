using System;
using System.Collections.Generic;
using System.Linq;

namespace WarPay;

/// <summary>The small bits of arithmetic behind scores, shares and payouts, in one place.</summary>
internal static class WarPayMath
{
    /// <summary>
    /// Rounds down to a whole number. The tiny epsilon stops floating-point noise (9.9999999999 from
    /// adding thirds) from rounding a true 10 down to 9.
    /// </summary>
    public static long RoundDown(double value) => (long)Math.Floor(value + 1e-9);

    /// <summary>A member's share of the faction's total score, as a percentage (0-100).</summary>
    public static double SharePercent(double score, double totalScore) =>
        totalScore > 0 ? score / totalScore * 100.0 : 0;

    /// <summary>
    /// A member's cut of the payout pool: pool * share, with the share as a fraction (33% = 0.33),
    /// rounded down. Decimal keeps money maths exact, so 33% of 1,000,000,000 is 330,000,000 and
    /// not 329,999,999.
    /// </summary>
    public static long Payout(long payoutPool, double score, double totalScore)
    {
        decimal fraction = totalScore > 0 ? (decimal)score / (decimal)totalScore : 0m;
        return (long)Math.Floor(payoutPool * fraction);
    }

    /// <summary>
    /// Splits the pool between members so the payouts add up to the pool exactly: every member gets their
    /// share rounded down, and the few left-over dollars go one each to the members with the biggest
    /// fraction that was cut off. A pool of 800,000 always pays out 800,000 in total.
    /// </summary>
    /// <param name="scores">Each member's exact score, in the order the payouts are wanted.</param>
    public static long[] SplitPool(long payoutPool, IReadOnlyList<double> scores)
    {
        var payouts = new long[scores.Count];
        decimal total = 0m;
        foreach (double score in scores) total += (decimal)score;
        if (total <= 0m || payoutPool <= 0) return payouts;

        var cutOff = new decimal[scores.Count];
        long paid = 0;
        for (int i = 0; i < scores.Count; i++)
        {
            decimal exact = payoutPool * ((decimal)scores[i] / total);
            payouts[i] = (long)Math.Floor(exact);
            cutOff[i] = exact - payouts[i];
            paid += payouts[i];
        }

        // Rounding down loses less than one dollar per member, so the leftover is smaller than the member count.
        long leftover = payoutPool - paid;
        var order = Enumerable.Range(0, scores.Count)
            .OrderByDescending(i => cutOff[i])
            .ThenBy(i => i);                       // ties go to the higher-scoring member (they come first)
        foreach (int i in order)
        {
            if (leftover <= 0) break;
            payouts[i]++;
            leftover--;
        }

        return payouts;
    }
}
