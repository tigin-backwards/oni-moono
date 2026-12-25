using OniMoono.GameTweaks;
using Xunit;

namespace OniMoono.Tests
{
    /// The more-critter-turns game tweak's count of critter turns a frame
    /// (src/OniMoono.GameTweaks/CritterTurnCount.cs, compiled in here).
    public class CritterTurnCountTests
    {
        static CritterTurnCount Timed(double ms)
        {
            var count = new CritterTurnCount();
            count.Took(5, 5 * ms, 20);
            return count;
        }

        [Theory]
        // Speed 3 at 40 fps: 1,000 critters have a round of 15 game seconds from the game's 5.
        [InlineData(1000, 0.075, 5)]
        [InlineData(1500, 0.075, 8)]
        // Speed 3 at 30 fps, speed 1 at 60.
        [InlineData(3000, 0.1, 20)]
        [InlineData(3000, 1 / 60.0, 5)]
        // A frame advances the game 0.2 s at most, however long it took.
        [InlineData(1500, 1.5, 20)]
        [InlineData(0, 0.1, 5)]
        public void ARoundWithinFifteenGameSeconds(int critters, double gameDt, int turns) =>
            Assert.Equal(turns, Timed(0.01).For(5, critters, gameDt));

        [Fact]
        public void TheAddedTurnsStayWithinATenthOfTheFrame()
        {
            // Frames of 20 ms: 2 ms for them.
            // 9,000 at speed 3 and 30 fps would take 60 a frame.
            Assert.Equal(60, Timed(0.01).For(5, 9000, 0.1));
            Assert.Equal(45, Timed(0.05).For(5, 9000, 0.1));
            Assert.Equal(25, Timed(0.1).For(5, 9000, 0.1));
            // Turns so dear that one is over it: the game's own.
            Assert.Equal(5, Timed(3).For(5, 9000, 0.1));
        }

        [Fact]
        public void TheGamesCountWhilePausedOrBeforeATurnIsTimed()
        {
            Assert.Equal(5, new CritterTurnCount().For(5, 9000, 0.1));
            Assert.Equal(5, Timed(0.01).For(5, 9000, 0));
            Assert.Equal(0, Timed(0.01).For(0, 9000, 0.1));
        }

        [Fact]
        public void TheCostFollowsTheTurns()
        {
            var count = Timed(1);
            for (int i = 0; i < 200; i++) count.Took(20, 1, 20);
            Assert.InRange(count.TurnMs, 0.0499, 0.0501);
            // One slow frame barely moves it; one with no turns doesn't.
            count.Took(20, 4, 20);
            count.Took(0, 50, 50);
            Assert.InRange(count.TurnMs, 0.057, 0.058);
        }
    }
}
