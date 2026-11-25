// File: Services/WebServiceResendLock.cs
using System.Collections.Concurrent;

namespace SahayataNidhi.Services
{
    /// <summary>
    /// Process-wide in-memory lock so only one resend operation (single or bulk)
    /// can run per webservice at a time.
    ///
    /// ⚠️ If you run multiple app instances / load-balanced nodes, replace this
    /// with a distributed lock (Redis SET NX EX, or a row in a locks table).
    /// </summary>
    public static class WebServiceResendLock
    {
        private static readonly ConcurrentDictionary<int, DateTime> _locks = new();
        private static readonly TimeSpan StaleAfter = TimeSpan.FromMinutes(10);

        public static bool TryAcquire(int webserviceId)
        {
            var now = DateTime.UtcNow;

            // Purge leaked/stale locks from crashed requests
            foreach (var kv in _locks)
            {
                if (now - kv.Value > StaleAfter)
                    _locks.TryRemove(kv.Key, out _);
            }

            return _locks.TryAdd(webserviceId, now);
        }

        public static void Release(int webserviceId) => _locks.TryRemove(webserviceId, out _);

        public static bool IsLocked(int webserviceId) =>
            _locks.TryGetValue(webserviceId, out var startedAt)
            && DateTime.UtcNow - startedAt < StaleAfter;
    }
}