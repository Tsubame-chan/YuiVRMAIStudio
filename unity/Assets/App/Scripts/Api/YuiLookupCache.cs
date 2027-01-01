using System;
using System.Collections.Generic;

namespace YuiPhysicalAI.Api
{
    // Bounded, in-memory and scoped to a single character conversation.
    internal sealed class YuiLookupCache<TKey, TValue> where TKey : IEquatable<TKey> where TValue : class
    {
        readonly int capacity;
        readonly TimeSpan lifetime;
        readonly List<(TKey key, TValue value, DateTimeOffset saved, DateTimeOffset? departure)> entries = new();

        public YuiLookupCache(int capacity, int minutes)
        {
            this.capacity = capacity;
            lifetime = TimeSpan.FromMinutes(minutes);
        }

        public TValue Get(TKey key, DateTimeOffset now)
        {
            lock (entries)
            {
                entries.RemoveAll(e => now < e.saved || now - e.saved >= lifetime || e.departure < now);
                return entries.Find(e => e.key.Equals(key)).value;
            }
        }

        public void Put(TKey key, TValue value, DateTimeOffset now, DateTimeOffset? departure = null)
        {
            lock (entries)
            {
                entries.RemoveAll(e => e.key.Equals(key));
                if (entries.Count == capacity) entries.RemoveAt(0);
                entries.Add((key, value, now, departure));
            }
        }
    }
}
