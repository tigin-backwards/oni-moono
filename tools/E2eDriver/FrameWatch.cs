using System.Globalization;
using System.Text;
using UnityEngine;

namespace E2eDriver
{
    /// Frame pacing for the idle runs (scripts/mac-original.py's idle stage): with
    /// E2E_FRAME_WATCH=1 in the player's environment, each frame's Update records
    /// Time.realtimeSinceStartupAsDouble, the same in both players. `Take()` (state.get
    /// `type:E2eDriver.FrameWatch::Take()`) returns the intervals since the last call in ms,
    /// comma-separated, and starts over. Holds at most a 30-minute run at 60 fps.
    public static class FrameWatch
    {
        const int Capacity = 120_000;
        static readonly double[] stamps = new double[Capacity];
        static int count;

        public static void InstallIfAsked(GameObject keeper)
        {
            if (System.Environment.GetEnvironmentVariable("E2E_FRAME_WATCH") != "1") return;
            keeper.AddComponent<Ticker>();
        }

        sealed class Ticker : MonoBehaviour
        {
            void Update()
            {
                if (count < Capacity) stamps[count++] = Time.realtimeSinceStartupAsDouble;
            }
        }

        public static string Take()
        {
            var sb = new StringBuilder();
            for (int i = 1; i < count; i++)
            {
                if (i > 1) sb.Append(',');
                sb.Append(((stamps[i] - stamps[i - 1]) * 1000).ToString("0.###", CultureInfo.InvariantCulture));
            }
            if (count > 0)
            {
                stamps[0] = stamps[count - 1];
                count = 1;
            }
            return sb.ToString();
        }
    }
}
