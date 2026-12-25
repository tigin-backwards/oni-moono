using System;
using System.Collections.Generic;

namespace OniMoono.GameTweaks
{
    /// The critters that wait for a turn for one need (CritterNeedsFirst: to inhale, to excrete),
    /// first come, first served. One removed, or no longer ready when its place comes up, costs
    /// no turn. One place a critter: a place left by Remove is not taken up again by a later Add.
    /// Allocates nothing once grown to the critters waiting. Plain .NET: the unit tests compile
    /// it in.
    public sealed class WaitingTurns<T> where T : class
    {
        readonly Queue<(T Key, int Stamp)> queue = new Queue<(T, int)>();
        readonly Dictionary<T, int> waiting = new Dictionary<T, int>();
        int stamps;

        public int Count => waiting.Count;

        /// Waits from now on; one that waits already keeps its place.
        public void Add(T key)
        {
            if (!waiting.TryAdd(key, stamps + 1)) return;
            queue.Enqueue((key, ++stamps));
        }

        /// It had its turn, or needs none anymore.
        public void Remove(T key) => waiting.Remove(key);

        public void Clear()
        {
            queue.Clear();
            waiting.Clear();
        }

        /// Asks for the turn of the first that waits and is still `ready`; those before it are
        /// forgotten. False when there is none.
        public bool Serve(Func<T, bool> ready, Action<T> ask)
        {
            while (queue.TryDequeue(out var place))
            {
                if (!waiting.TryGetValue(place.Key, out int stamp) || stamp != place.Stamp) continue;
                waiting.Remove(place.Key);
                if (!ready(place.Key)) continue;
                ask(place.Key);
                return true;
            }
            return false;
        }
    }
}
