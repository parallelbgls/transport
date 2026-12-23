using Transport.Scheduling;

namespace Transport.Core.Tests.Scheduling
{
    /// <summary>
    ///     <see cref="WorkScheduler"/> 调度循环测试（抽象验收 + 时间驱动验收）。
    ///     全部经由 <see cref="FakeTimeProvider"/> 假时钟推进虚拟时间触发，
    ///     不依赖真实 sleep（快、稳定）；仅"等待后台循环观察到
    ///     已推进的虚拟时间"用毫秒级自旋协调（见 <see cref="SchedTestHelper"/>）。
    ///     <para>
    ///         ⚠️ 假时钟语义（与 BCL FakeTimeProvider 测试替身一致）：<c>Advance</c> 只触发
    ///         调用时刻已存在的到期定时器；循环在回调后<b>异步</b>重新武装下一个定时器。
    ///         因此每步推进后必须等待"执行计数 + 重新武装的定时器数"双双到位再推进下一步，
    ///         否则会漏触发（时序仍由虚拟时钟决定，无真实 sleep 依赖）。
    ///     </para>
    /// </summary>
    public class WorkSchedulerTests
    {
        [Fact]
        public async Task Register_BeforeStart_ListsName_ButNoLoop()
        {
            FakeTimeProvider clock = new();
            await using WorkScheduler scheduler = new(null, clock);
            ManualTrigger trigger = new();
            RecordingWork work = new("w1", trigger);
            scheduler.Register(work);

            Assert.Equal(new[] { "w1" }, scheduler.WorkNames);
            Assert.False(scheduler.IsRunning);

            trigger.Signal();
            clock.Advance(TimeSpan.FromMinutes(1));
            await Task.Delay(50);
            Assert.Equal(0, work.ExecCount);
        }

        [Fact]
        public async Task Register_DuplicateName_Throws()
        {
            FakeTimeProvider clock = new();
            await using WorkScheduler scheduler = new(null, clock);
            scheduler.Register(new ScheduledWork("dup", _ => Task.CompletedTask, new ManualTrigger()));
            Assert.Throws<ArgumentException>(() =>
                scheduler.Register(new ScheduledWork("dup", _ => Task.CompletedTask, new ManualTrigger())));
        }

        [Fact]
        public async Task ManualTrigger_DrivesExecution_PerSignal()
        {
            FakeTimeProvider clock = new();
            await using WorkScheduler scheduler = new(null, clock);
            ManualTrigger trigger = new();
            RecordingWork work = new("manual", trigger);
            trigger.Signal(2);
            scheduler.Register(work);
            scheduler.Start();
            Assert.True(scheduler.IsRunning);

            await SchedTestHelper.WaitUntilAsync(() => work.ExecCount == 2, "both queued signals execute");
            Assert.Equal(1, work.MaxConcurrent);

            await SchedTestHelper.WaitUntilAsync(() => clock.PendingTimerCount == 0,
                "loop ended after signals exhausted");
            trigger.Signal();
            clock.Advance(TimeSpan.FromMinutes(1));
            await SchedTestHelper.AssertStaysAsync(() => work.ExecCount, 2);
        }

        [Fact]
        public async Task IntervalTrigger_FixedDelay_FiresImmediatelyThenPerVirtualAdvance()
        {
            FakeTimeProvider clock = new();
            await using WorkScheduler scheduler = new(null, clock);
            RecordingWork work = new("interval", new IntervalTrigger(1000));
            scheduler.Register(work);
            scheduler.Start();

            await SchedTestHelper.WaitUntilAsync(() => work.ExecCount == 1 && clock.PendingTimerCount == 1,
                "first fire immediate and next timer armed");

            await Task.Delay(30);
            Assert.Equal(1, work.ExecCount);

            clock.Advance(TimeSpan.FromMilliseconds(1000));
            await SchedTestHelper.WaitUntilAsync(() => work.ExecCount == 2 && clock.PendingTimerCount == 1,
                "second fire at +1000ms");

            clock.Advance(TimeSpan.FromMilliseconds(999));
            await Task.Delay(30);
            Assert.Equal(2, work.ExecCount);

            clock.Advance(TimeSpan.FromMilliseconds(1));
            await SchedTestHelper.WaitUntilAsync(() => work.ExecCount == 3, "third fire at +2000ms");
        }

        [Fact]
        public async Task FixedDelay_ActualPeriodIsExecTimePlusInterval()
        {
            FakeTimeProvider clock = new();
            await using WorkScheduler scheduler = new(null, clock);
            RecordingWork work = new("slow", new IntervalTrigger(1000));
            work.Body = async ct => await Task.Delay(TimeSpan.FromMilliseconds(400), clock, ct);
            scheduler.Register(work);
            scheduler.Start();

            await SchedTestHelper.WaitUntilAsync(() => work.ExecCount == 1 && clock.PendingTimerCount == 1,
                "exec1 in flight with body timer armed");

            clock.Advance(TimeSpan.FromMilliseconds(400));
            await SchedTestHelper.WaitUntilAsync(() => clock.PendingTimerCount == 1,
                "loop re-armed at completion+interval (body timer consumed, new loop timer due t=1400)");

            clock.Advance(TimeSpan.FromMilliseconds(999));
            await Task.Delay(30);
            Assert.Equal(1, work.ExecCount);

            clock.Advance(TimeSpan.FromMilliseconds(1));
            await SchedTestHelper.WaitUntilAsync(() => work.ExecCount == 2,
                "fixed-delay: next fire at completion+interval");
        }

        [Fact]
        public async Task FixedRate_CatchesUpToSlotTable_MisfiresSkipped()
        {
            FakeTimeProvider clock = new();
            await using WorkScheduler scheduler = new(null, clock);
            IntervalTrigger trigger = new(1000, 0, DriftPolicy.FixedRate);
            RecordingWork work = new("rate", trigger);
            work.Body = async ct => await Task.Delay(TimeSpan.FromMilliseconds(2500), clock, ct);
            scheduler.Register(work);
            scheduler.Start();

            await SchedTestHelper.WaitUntilAsync(() => work.ExecCount == 1 && clock.PendingTimerCount == 1,
                "exec1 in flight");
            clock.Advance(TimeSpan.FromMilliseconds(2500));
            await SchedTestHelper.WaitUntilAsync(() => trigger.SkippedOccurrences == 2 && clock.PendingTimerCount == 1,
                "slot table advanced past 2 missed slots; next timer due t=3000");

            Assert.Equal(1, work.ExecCount);

            clock.Advance(TimeSpan.FromMilliseconds(500));
            await SchedTestHelper.WaitUntilAsync(() => work.ExecCount == 2,
                "fixed-rate fires at slot T0+3000");
        }

        [Fact]
        public async Task OnceTrigger_ExecutesExactlyOnce()
        {
            FakeTimeProvider clock = new();
            await using WorkScheduler scheduler = new(null, clock);
            RecordingWork work = new("once", new OnceTrigger(500));
            scheduler.Register(work);
            scheduler.Start();
            await SchedTestHelper.WaitUntilAsync(() => clock.PendingTimerCount == 1, "once timer armed");

            clock.Advance(TimeSpan.FromMilliseconds(499));
            await Task.Delay(30);
            Assert.Equal(0, work.ExecCount);

            clock.Advance(TimeSpan.FromMilliseconds(1));
            await SchedTestHelper.WaitUntilAsync(() => work.ExecCount == 1, "once fires at +500ms");

            clock.Advance(TimeSpan.FromMinutes(10));
            await SchedTestHelper.AssertStaysAsync(() => work.ExecCount, 1);
        }

        [Fact]
        public async Task SameWork_NeverReenters_MisfiresSkippedWhileExecuting()
        {
            FakeTimeProvider clock = new();
            await using WorkScheduler scheduler = new(null, clock);
            RecordingWork work = new("noReentry", new IntervalTrigger(50));
            TaskCompletionSource<bool> release = new(TaskCreationOptions.RunContinuationsAsynchronously);
            work.Body = async ct => await release.Task.WaitAsync(ct);
            scheduler.Register(work);
            scheduler.Start();

            await SchedTestHelper.WaitUntilAsync(() => work.ExecCount == 1, "exec1 in flight");
            Assert.Equal(0, clock.PendingTimerCount);

            clock.Advance(TimeSpan.FromMilliseconds(500));
            await Task.Delay(50);
            Assert.Equal(1, work.MaxConcurrent);
            Assert.Equal(1, work.ExecCount);

            release.SetResult(true);
            await SchedTestHelper.WaitUntilAsync(() => clock.PendingTimerCount == 1,
                "loop re-armed after completion (fixed-delay: now+50ms)");
            clock.Advance(TimeSpan.FromMilliseconds(50));
            await SchedTestHelper.WaitUntilAsync(() => work.ExecCount == 2, "resumes normal cadence");
            Assert.Equal(1, work.MaxConcurrent);
        }

        [Fact]
        public async Task ExceptionIsolated_SingleFailure_DoesNotAffectOtherWork()
        {
            FakeTimeProvider clock = new();
            await using WorkScheduler scheduler = new(null, clock);
            RecordingWork bad = new("bad", new IntervalTrigger(50));
            bad.Body = _ => throw new InvalidOperationException("boom");
            RecordingWork good = new("good", new IntervalTrigger(50));
            scheduler.Register(bad);
            scheduler.Register(good);
            scheduler.Start();

            await SchedTestHelper.WaitUntilAsync(
                () => bad.ExecCount >= 1 && good.ExecCount >= 1 && clock.PendingTimerCount == 2,
                "both fire immediately and re-arm");
            clock.Advance(TimeSpan.FromMilliseconds(100));
            await SchedTestHelper.WaitUntilAsync(() => bad.ExecCount >= 2 && good.ExecCount >= 2,
                "both keep firing: failing work stays (default skip policy), healthy work unaffected");
        }

        [Fact]
        public async Task FailurePolicy_IsConsulted_DefaultSkip_NoRetryStorm()
        {
            RecordingFailurePolicy policy = new(FailureAction.Continue);
            FakeTimeProvider clock = new();
            await using WorkScheduler scheduler = new(policy, clock);
            RecordingWork work = new("fail", new IntervalTrigger(1000));
            work.Body = _ => throw new InvalidOperationException("boom");
            scheduler.Register(work);
            scheduler.Start();

            await SchedTestHelper.WaitUntilAsync(() => policy.Calls.Count >= 1, "policy consulted on failure");
            (string name, Exception ex, int consecutive) = policy.Calls[0];
            Assert.Equal("fail", name);
            Assert.IsType<InvalidOperationException>(ex);
            Assert.Equal(1, consecutive);

            await SchedTestHelper.WaitUntilAsync(() => clock.PendingTimerCount == 1, "next timer armed at +1000ms");
            Assert.Equal(1, work.ExecCount);

            clock.Advance(TimeSpan.FromMilliseconds(1000));
            await SchedTestHelper.WaitUntilAsync(() => work.ExecCount == 2, "next scheduled fire proceeds");
            Assert.Contains("fail", scheduler.WorkNames);
        }

        [Fact]
        public async Task FailurePolicy_Remove_EndsLoopAndUnregisters()
        {
            RecordingFailurePolicy policy = new(FailureAction.Remove);
            FakeTimeProvider clock = new();
            await using WorkScheduler scheduler = new(policy, clock);
            RecordingWork work = new("doomed", new IntervalTrigger(50));
            work.Body = _ => throw new InvalidOperationException("boom");
            scheduler.Register(work);
            scheduler.Start();

            await SchedTestHelper.WaitUntilAsync(() => work.ExecCount == 1, "first failure");
            await SchedTestHelper.WaitUntilAsync(() => !scheduler.WorkNames.Contains("doomed"),
                "Remove action unregisters the work");

            clock.Advance(TimeSpan.FromMilliseconds(500));
            await SchedTestHelper.AssertStaysAsync(() => work.ExecCount, 1);
        }

        [Fact]
        public async Task FailurePolicy_ThrowingPolicy_IsSwallowed_SchedulerKeepsRunning()
        {
            ThrowingFailurePolicy policy = new();
            FakeTimeProvider clock = new();
            await using WorkScheduler scheduler = new(policy, clock);
            RecordingWork work = new("f", new IntervalTrigger(50));
            work.Body = _ => throw new InvalidOperationException("boom");
            scheduler.Register(work);
            scheduler.Start();

            await SchedTestHelper.WaitUntilAsync(
                () => work.ExecCount >= 1 && clock.PendingTimerCount == 1, "first failure, re-armed");
            clock.Advance(TimeSpan.FromMilliseconds(100));
            await SchedTestHelper.WaitUntilAsync(() => work.ExecCount >= 2, "policy failure must not kill loop");
        }

        [Fact]
        public async Task Remove_TakesEffectImmediately()
        {
            FakeTimeProvider clock = new();
            await using WorkScheduler scheduler = new(null, clock);
            RecordingWork work = new("r", new IntervalTrigger(50));
            scheduler.Register(work);
            scheduler.Start();

            await SchedTestHelper.WaitUntilAsync(() => work.ExecCount == 1 && clock.PendingTimerCount == 1,
                "first fire, next timer armed");
            Assert.True(scheduler.Remove("r"));
            Assert.False(scheduler.Remove("r")); // 幂等：第二次 false
            Assert.DoesNotContain("r", scheduler.WorkNames);

            int countAtRemove = work.ExecCount;
            clock.Advance(TimeSpan.FromMilliseconds(500));
            await SchedTestHelper.AssertStaysAsync(() => work.ExecCount, countAtRemove);
        }

        [Fact]
        public async Task Register_WhileRunning_StartsLoopImmediately()
        {
            FakeTimeProvider clock = new();
            await using WorkScheduler scheduler = new(null, clock);
            scheduler.Start();
            Assert.True(scheduler.IsRunning);

            RecordingWork work = new("late", new IntervalTrigger(1000));
            scheduler.Register(work);
            await SchedTestHelper.WaitUntilAsync(() => work.ExecCount == 1, "late-registered work fires");
        }

        [Fact]
        public async Task Stop_ReleasesRunCts_NoCallbacksAfterwards()
        {
            FakeTimeProvider clock = new();
            WorkScheduler scheduler = new(null, clock);
            RecordingWork work = new("s", new IntervalTrigger(50));
            scheduler.Register(work);
            scheduler.Start();

            await SchedTestHelper.WaitUntilAsync(() => work.ExecCount >= 1 && clock.PendingTimerCount == 1,
                "first fire, timer armed");
            scheduler.Stop();
            Assert.False(scheduler.IsRunning);
            Assert.True(scheduler.RunCtsDisposedForTests);

            int countAtStop = work.ExecCount;
            clock.Advance(TimeSpan.FromSeconds(5));
            await SchedTestHelper.AssertStaysAsync(() => work.ExecCount, countAtStop, 200);
            Assert.Equal(0, clock.PendingTimerCount);

            await scheduler.DisposeAsync();
        }

        [Fact]
        public async Task StopAsync_WaitsForLoops_ThenRestartWorks()
        {
            FakeTimeProvider clock = new();
            WorkScheduler scheduler = new(null, clock);
            RecordingWork work = new("rs", new IntervalTrigger(1000));
            scheduler.Register(work);
            scheduler.Start();
            await SchedTestHelper.WaitUntilAsync(() => work.ExecCount == 1, "first fire");

            await scheduler.StopAsync();
            Assert.False(scheduler.IsRunning);

            scheduler.Start();
            await SchedTestHelper.WaitUntilAsync(() => clock.PendingTimerCount == 1, "re-armed after restart");
            clock.Advance(TimeSpan.FromMilliseconds(1000));
            await SchedTestHelper.WaitUntilAsync(() => work.ExecCount == 2, "restart fires again");

            await scheduler.DisposeAsync();
            Assert.False(scheduler.IsRunning);
        }

        [Fact]
        public async Task DisposeAsync_Idempotent_AndStopsEverything()
        {
            FakeTimeProvider clock = new();
            WorkScheduler scheduler = new(null, clock);
            RecordingWork work = new("d", new IntervalTrigger(50));
            scheduler.Register(work);
            scheduler.Start();
            await SchedTestHelper.WaitUntilAsync(() => work.ExecCount >= 1, "first fire");

            await scheduler.DisposeAsync();
            await scheduler.DisposeAsync();
            Assert.False(scheduler.IsRunning);

            int countAtDispose = work.ExecCount;
            clock.Advance(TimeSpan.FromSeconds(5));
            await SchedTestHelper.AssertStaysAsync(() => work.ExecCount, countAtDispose, 200);
            Assert.Equal(0, clock.PendingTimerCount);

            Assert.Throws<ObjectDisposedException>(() =>
                scheduler.Register(new ScheduledWork("x", _ => Task.CompletedTask, new ManualTrigger())));
        }

        [Fact]
        public async Task PerWork_IndependentIntervals()
        {
            FakeTimeProvider clock = new();
            await using WorkScheduler scheduler = new(null, clock);
            RecordingWork fast = new("fast", new IntervalTrigger(100));
            RecordingWork slow = new("slow", new IntervalTrigger(1000));
            scheduler.Register(fast);
            scheduler.Register(slow);
            scheduler.Start();

            await SchedTestHelper.WaitUntilAsync(
                () => fast.ExecCount == 1 && slow.ExecCount == 1 && clock.PendingTimerCount == 2,
                "both fire immediately and re-arm");

            for (int step = 1; step <= 10; step++)
            {
                int expectedFast = step + 1;
                int expectedSlow = step == 10 ? 2 : 1;
                clock.Advance(TimeSpan.FromMilliseconds(100));
                await SchedTestHelper.WaitUntilAsync(
                    () => fast.ExecCount == expectedFast && slow.ExecCount == expectedSlow && clock.PendingTimerCount == 2,
                    $"step {step}: fast={expectedFast} slow={expectedSlow}");
            }

            Assert.Equal(11, fast.ExecCount);
            Assert.Equal(2, slow.ExecCount);
        }

        private sealed class RecordingFailurePolicy : IFailurePolicy
        {
            private readonly FailureAction _action;
            private readonly List<(string, Exception, int)> _calls = new();

            public RecordingFailurePolicy(FailureAction action)
            {
                _action = action;
            }

            public IReadOnlyList<(string Name, Exception Ex, int Consecutive)> Calls
            {
                get
                {
                    lock (_calls)
                    {
                        return _calls.ToList();
                    }
                }
            }

            public FailureAction OnFailure(IScheduledWork work, Exception exception, int consecutiveFailures)
            {
                lock (_calls)
                {
                    _calls.Add((work.Name, exception, consecutiveFailures));
                }

                return _action;
            }
        }

        private sealed class ThrowingFailurePolicy : IFailurePolicy
        {
            public FailureAction OnFailure(IScheduledWork work, Exception exception, int consecutiveFailures)
            {
                throw new InvalidOperationException("policy is broken");
            }
        }
    }
}
