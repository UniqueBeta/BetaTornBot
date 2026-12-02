using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using BetaTornBot.Shared;

namespace BountyService;

/// <summary>
/// Rechecks the requests that are still running. A bounty may have been placed, or claimed by someone
/// outside the faction (which puts our player in hospital), so the numbers from when /bountyme ran go stale.
/// Closes a request when it is no longer needed or its time has passed, and reports every change.
/// </summary>
internal sealed class BountyWatcher
{
    private readonly BountyStore _store;
    private readonly BountyClient _client;
    private readonly Func<BountyRequest, Task> _changed;
    private readonly Func<BountyRequest, Task> _claimFailed;

    /// <param name="changed">Called with the new state whenever a request changed or closed, so its message can be edited.</param>
    /// <param name="claimFailed">Called with the request as it was (still showing who took it) when that person didn't finish.</param>
    public BountyWatcher(
        BountyStore store, BountyClient client, Func<BountyRequest, Task> changed, Func<BountyRequest, Task> claimFailed)
    {
        _store = store;
        _client = client;
        _changed = changed;
        _claimFailed = claimFailed;
    }

    /// <summary>
    /// Looks at requests that someone took at least <see cref="BountySettings.ClaimCheckDelay"/> ago and checks they did it.
    /// If not, the request goes back to being open for anyone.
    /// </summary>
    public async Task CheckClaimsAsync(CancellationToken ct)
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        foreach (var request in _store.ListClaimsDue(now, (long)BountySettings.ClaimCheckDelay.TotalSeconds))
        {
            ct.ThrowIfCancellationRequested();
            if (request.TakenBy is not ulong takenBy || request.TakenJob is null) continue;

            try
            {
                var player = await _client.GetPlayerAsync(request.TornId, ct);
                long until = player.IsInHospital && player.Until > now ? player.Until : 0;

                // Only the bounty job needs the bounty list.
                int count = request.ClaimBountyCount;
                if (request.TakenJob == "bounty")
                {
                    var bounties = await _client.GetBountiesAsync(request.TornId, ct);
                    count = BountyAssessor.CountQualifying(bounties, now);
                }

                if (BountyAssessor.ClaimCompleted(request.TakenJob, request.ClaimHospitalEnd, request.ClaimBountyCount, until, count))
                {
                    _store.MarkClaimChecked(request.Id, takenBy);
                    continue;
                }

                // They didn't do it: back to the start.
                if (_store.Release(request.Id, takenBy))
                {
                    await _claimFailed(request);
                    await _changed(request with
                    {
                        TakenBy = null,
                        TakenByName = null,
                        TakenJob = null,
                        TakenAt = 0,
                    });
                }
            }
            catch (Exception ex) when (ex is TornApiException or HttpRequestException)
            {
                // Torn didn't answer. Try again on the next round, but don't hold the request forever.
                if (now - request.TakenAt > BountySettings.ClaimCheckDelay.TotalSeconds + BountySettings.ClaimGiveUp.TotalSeconds)
                    _store.MarkClaimChecked(request.Id, takenBy);
            }
        }
    }

    /// <summary>One pass over all running requests.</summary>
    public async Task CheckAllAsync(CancellationToken ct)
    {
        foreach (var request in _store.ListRunning())
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                await CheckAsync(request, ct);
            }
            catch (Exception ex) when (ex is TornApiException or HttpRequestException)
            {
                // Torn didn't answer for this player: leave the request as it is and try again next time.
            }
        }
    }

    private async Task CheckAsync(BountyRequest request, CancellationToken ct)
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        // The time they wanted has come: nothing left to do.
        if (now >= request.WantedEnd)
        {
            if (_store.Close(request.Id, "expired"))
                await _changed(request with { CloseReason = "expired" });
            return;
        }

        var player = await _client.GetPlayerAsync(request.TornId, ct);
        long hospitalEnd = BountyAssessor.HospitalEnd(player, now);

        // Hospital time alone is enough now, for example because a bounty was claimed on them.
        if (hospitalEnd >= request.WantedEnd)
        {
            await CloseCoveredAsync(request, hospitalEnd, request.BountyCount, hospitalEnd);
            return;
        }

        var bounties = await _client.GetBountiesAsync(request.TornId, ct);
        int count = BountyAssessor.CountQualifying(bounties, now);
        var assessment = BountyAssessor.Assess(hospitalEnd, count, request.WantedEnd);

        if (assessment.IsCovered)
        {
            await CloseCoveredAsync(request, hospitalEnd, count, assessment.ExpectedOut);
            return;
        }

        // Still short. Edit the message only if something changed.
        if (hospitalEnd != request.HospitalEnd || count != request.BountyCount)
        {
            _store.UpdateAssessment(request.Id, hospitalEnd, assessment.ExpectedOut, count);
            await _changed(request with
            {
                HospitalEnd = hospitalEnd,
                BountyCount = count,
                ExpectedOut = assessment.ExpectedOut,
            });
        }
    }

    private async Task CloseCoveredAsync(BountyRequest request, long hospitalEnd, int count, long expectedOut)
    {
        _store.UpdateAssessment(request.Id, hospitalEnd, expectedOut, count);
        if (_store.Close(request.Id, "covered"))
        {
            await _changed(request with
            {
                HospitalEnd = hospitalEnd,
                BountyCount = count,
                ExpectedOut = expectedOut,
                CloseReason = "covered",
            });
        }
    }
}
