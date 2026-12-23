using Transport.Scheduling;

namespace Transport.Core.Tests.Scheduling
{
    /// <summary>
    ///     触发器单元测试（<see cref="ManualTrigger"/> +
    ///     <see cref="IntervalTrigger"/>/<see cref="OnceTrigger"/>）——纯函数式断言，
    ///     不依赖时钟或调度器。
    /// </summary>
    public class TriggerTests
    {
        private static readonly DateTimeOffset T0 = new(2026, 9, 14, 8, 0, 0, TimeSpan.Zero);

        [Fact]
        public void ManualTrigger_NoSignals_ReturnsNull()
        {
            ManualTrigger trigger = new();
            Assert.Null(trigger.GetNextOccurrence(T0));
            Assert.Equal(0, trigger.PendingSignals);
        }

        [Fact]
        public void ManualTrigger_Signals_ConsumeOnePerCall_AndReturnNow()
        {
            ManualTrigger trigger = new(2);
            Assert.Equal(T0, trigger.GetNextOccurrence(T0));
            Assert.Equal(T0, trigger.GetNextOccurrence(T0));
            Assert.Null(trigger.GetNextOccurrence(T0));
        }

        [Fact]
        public void ManualTrigger_SignalZeroOrNegative_IsNoOp()
        {
            ManualTrigger trigger = new();
            trigger.Signal(0);
            trigger.Signal(-3);
            Assert.Equal(0, trigger.PendingSignals);
            Assert.Null(trigger.GetNextOccurrence(T0));
        }

        [Fact]
        public void OnceTrigger_FiresOnce_ThenNullForever()
        {
            OnceTrigger trigger = new(TimeSpan.FromMilliseconds(500));
            Assert.Equal(T0 + TimeSpan.FromMilliseconds(500), trigger.GetNextOccurrence(T0));
            Assert.Null(trigger.GetNextOccurrence(T0.AddSeconds(1)));
            Assert.Null(trigger.GetNextOccurrence(T0.AddSeconds(2)));
        }

        [Fact]
        public void OnceTrigger_NegativeDelay_NormalizesToImmediate()
        {
            OnceTrigger trigger = new(TimeSpan.FromMilliseconds(-100));
            Assert.Equal(T0, trigger.GetNextOccurrence(T0));
            Assert.Null(trigger.GetNextOccurrence(T0));
        }

        [Theory]
        [InlineData(49, 50)]
        [InlineData(50, 50)]
        [InlineData(1000, 1000)]
        [InlineData(60000, 60000)]
        [InlineData(60001, 60000)]
        [InlineData(1000000, 60000)]
        public void IntervalTrigger_ClampsToBounds(int requestedMs, int expectedMs)
        {
            IntervalTrigger trigger = new(requestedMs);
            Assert.Equal(expectedMs, (int)trigger.Interval.TotalMilliseconds);
        }

        [Fact]
        public void IntervalTrigger_FirstOccurrence_Immediate_WhenNoInitialDelay()
        {
            IntervalTrigger trigger = new(1000);
            Assert.Equal(T0, trigger.GetNextOccurrence(T0));
        }

        [Fact]
        public void IntervalTrigger_FirstOccurrence_RespectsInitialDelay()
        {
            IntervalTrigger trigger = new(1000, 300);
            Assert.Equal(T0 + TimeSpan.FromMilliseconds(300), trigger.GetNextOccurrence(T0));
        }

        [Fact]
        public void IntervalTrigger_FixedDelay_SchedulesFromNowPlusInterval()
        {
            IntervalTrigger trigger = new(1000);
            Assert.Equal(T0, trigger.GetNextOccurrence(T0));

            DateTimeOffset afterLongExecution = T0.AddMilliseconds(3500);
            Assert.Equal(afterLongExecution + TimeSpan.FromMilliseconds(1000),
                trigger.GetNextOccurrence(afterLongExecution));
            Assert.Equal(0, trigger.SkippedOccurrences);
        }

        [Fact]
        public void IntervalTrigger_FixedRate_KeepsSlotTable_AndCountsMisfires()
        {
            IntervalTrigger trigger = new(1000, 0, DriftPolicy.FixedRate);
            Assert.Equal(T0, trigger.GetNextOccurrence(T0));

            DateTimeOffset lateNow = T0.AddMilliseconds(2500);
            Assert.Equal(T0.AddMilliseconds(3000), trigger.GetNextOccurrence(lateNow));
            Assert.Equal(2, trigger.SkippedOccurrences);

            Assert.Equal(T0.AddMilliseconds(4000), trigger.GetNextOccurrence(T0.AddMilliseconds(3100)));
            Assert.Equal(2, trigger.SkippedOccurrences);
        }

        [Fact]
        public void IntervalTrigger_IntervalChange_NextCycleTakesEffect()
        {
            IntervalTrigger trigger = new(1000);
            Assert.Equal(T0, trigger.GetNextOccurrence(T0));

            trigger.Interval = TimeSpan.FromMilliseconds(200);
            Assert.Equal(T0.AddMilliseconds(200), trigger.GetNextOccurrence(T0));

            DateTimeOffset after = T0.AddMilliseconds(1100);
            Assert.Equal(after.AddMilliseconds(200), trigger.GetNextOccurrence(after));
        }

        [Fact]
        public void IntervalTrigger_IntervalSetter_ClampsToo()
        {
            IntervalTrigger trigger = new(1000);
            trigger.Interval = TimeSpan.FromMilliseconds(10);
            Assert.Equal(50, (int)trigger.Interval.TotalMilliseconds);
            trigger.Interval = TimeSpan.FromMilliseconds(999999);
            Assert.Equal(60000, (int)trigger.Interval.TotalMilliseconds);
        }
    }
}
