using System;
using System.Collections.Generic;

namespace OniMoono.GameTweaks
{
    /// What the `fast-jobs` scheduler learns per call site of JobManager.Run (the work items'
    /// type), on the main thread: whether the next run on the main thread usually starts soon
    /// after this one ends, and so whether the workers spin after it or block at once
    /// (spin-then-block made adaptive per site, after Karlin et al. 1991). An item's cost on the
    /// caller is kept too, for the measurements. Only how the workers wait changes: every item
    /// still runs once before Run returns. Plain .NET (no game types): the unit tests compile it in.
    public sealed class RunPlans
    {
        public sealed class Plan
        {
            /// An item's time on the caller (Stopwatch ticks, a moving average); -1 until seen.
            public double ItemTicks = -1;
            /// How often the next run on the main thread started within SpinWindow of this
            /// one's end (a moving average, 0 to 1).
            public double Soon = 1;
            public long Runs;
        }

        const double Weight = 0.25;

        readonly Dictionary<Type, Plan> plans = new Dictionary<Type, Plan>();
        Plan last;
        long lastEnd;

        /// The workers' spin after a run whose next run usually follows within it (Stopwatch ticks).
        public long SpinWindow;

        public RunPlans(long spinWindow) => SpinWindow = spinWindow;

        /// A run of `site` begins at `now`: the run before it learns how soon this one came.
        public Plan Begin(Type site, long now)
        {
            if (last != null)
            {
                last.Soon += Weight * ((now - lastEnd < SpinWindow ? 1 : 0) - last.Soon);
                last = null;
            }
            if (!plans.TryGetValue(site, out var plan)) plans[site] = plan = new Plan();
            plan.Runs++;
            return plan;
        }

        /// The run ended at `now`; the caller ran `items` of its items in `ticks`.
        public void End(Plan plan, long now, int items, long ticks)
        {
            if (items > 0)
            {
                double sample = (double)ticks / items;
                plan.ItemTicks = plan.ItemTicks < 0 ? sample : plan.ItemTicks + Weight * (sample - plan.ItemTicks);
            }
            last = plan;
            lastEnd = now;
        }

        /// How long the run's workers spin when they are done: the window when the next run
        /// usually comes within it, else none (they block at once).
        public long SpinAfter(Plan plan) => plan.Soon >= 0.5 ? SpinWindow : 0;
    }
}
