using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace BetaTornBot.Shared;

/// <summary>
/// A set of API keys that share the load. Torn allows 100 requests per minute per key, so every request
/// takes the key with room left, and when every key is full the caller waits until a slot frees up.
/// Only commands that anyone can use should draw from this pool. Staff commands such as /warpay keep
/// using the single ADMIN_KEY.
/// </summary>
public sealed class TornKeyPool
{
    /// <summary>Torn's limit is 100 per minute. Staying a little under leaves room for other users of the same key.</summary>
    public const int RequestsPerMinutePerKey = 90;

    private static readonly TimeSpan Window = TimeSpan.FromSeconds(60);

    private readonly object _lock = new();
    private readonly List<KeySlot> _slots;
    private int _next;

    public TornKeyPool(IEnumerable<string> keys)
    {
        _slots = keys.Select(k => k.Trim())
                     .Where(k => k.Length > 0)
                     .Distinct()
                     .Select(k => new KeySlot(k))
                     .ToList();
    }

    public int KeyCount => _slots.Count;

    /// <summary>
    /// The pool of public keys, from the PUBLIC_KEYS environment variable (separated by commas, semicolons or spaces).
    /// One instance is shared, so the limits hold across all commands.
    /// </summary>
    public static TornKeyPool Public { get; } = new(
        (Environment.GetEnvironmentVariable("PUBLIC_KEYS") ?? "")
            .Split(new[] { ',', ';', ' ', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>Returns a key that has room for one more request, waiting if every key is full.</summary>
    /// <exception cref="TornApiException">No keys are set up.</exception>
    public async Task<string> AcquireAsync(CancellationToken ct)
    {
        if (_slots.Count == 0)
            throw new TornApiException("No public API keys are set up (PUBLIC_KEYS).");

        while (true)
        {
            TimeSpan wait;
            lock (_lock)
            {
                var now = DateTimeOffset.UtcNow;
                DateTimeOffset soonest = DateTimeOffset.MaxValue;

                // Start after the key used last time, so the load spreads evenly.
                for (int i = 0; i < _slots.Count; i++)
                {
                    var slot = _slots[(_next + i) % _slots.Count];
                    slot.Forget(now - Window);

                    if (slot.Used < RequestsPerMinutePerKey)
                    {
                        slot.Record(now);
                        _next = (_next + i + 1) % _slots.Count;
                        return slot.Key;
                    }
                    if (slot.Oldest < soonest) soonest = slot.Oldest;
                }

                wait = soonest + Window - now;
            }

            // Every key is full: wait until the oldest request is more than a minute old.
            await Task.Delay(wait > TimeSpan.Zero ? wait + TimeSpan.FromMilliseconds(50) : TimeSpan.FromMilliseconds(50), ct);
        }
    }

    /// <summary>Torn said this key is going too fast: don't use it for a minute.</summary>
    public void Cooldown(string key)
    {
        lock (_lock)
        {
            var slot = _slots.FirstOrDefault(s => s.Key == key);
            slot?.Fill(DateTimeOffset.UtcNow, RequestsPerMinutePerKey);
        }
    }

    private sealed class KeySlot
    {
        private readonly Queue<DateTimeOffset> _times = new();

        public KeySlot(string key) => Key = key;

        public string Key { get; }
        public int Used => _times.Count;
        public DateTimeOffset Oldest => _times.Count > 0 ? _times.Peek() : DateTimeOffset.MinValue;

        public void Record(DateTimeOffset now) => _times.Enqueue(now);

        public void Forget(DateTimeOffset before)
        {
            while (_times.Count > 0 && _times.Peek() < before) _times.Dequeue();
        }

        public void Fill(DateTimeOffset now, int count)
        {
            while (_times.Count < count) _times.Enqueue(now);
        }
    }
}
