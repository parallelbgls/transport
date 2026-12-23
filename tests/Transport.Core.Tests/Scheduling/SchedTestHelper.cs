using System.Diagnostics;
using Transport.Scheduling;

namespace Transport.Core.Tests.Scheduling
{
    internal static class SchedTestHelper
    {
        /// <summary>自旋等待条件成立（默认超时 3s）；超时则断言失败。</summary>
        /// <param name="condition">条件。</param>
        /// <param name="message">失败消息。</param>
        /// <param name="timeoutMs">超时（毫秒）。</param>
        public static async Task WaitUntilAsync(Func<bool> condition, string message, int timeoutMs = 3000)
        {
            Stopwatch sw = Stopwatch.StartNew();
            while (!condition() && sw.ElapsedMilliseconds < timeoutMs)
            {
                await Task.Delay(2);
            }

            Assert.True(condition(), $"{message} (waited {sw.ElapsedMilliseconds}ms)");
        }

        /// <summary>推进假时钟并等待条件成立。</summary>
        /// <param name="clock">假时钟。</param>
        /// <param name="delta">推进量。</param>
        /// <param name="condition">条件。</param>
        /// <param name="message">失败消息。</param>
        public static async Task AdvanceAndWaitAsync(
            FakeTimeProvider clock,
            TimeSpan delta,
            Func<bool> condition,
            string message)
        {
            clock.Advance(delta);
            await WaitUntilAsync(condition, message);
        }

        /// <summary>短暂真实停顿后断言计数未再增长（负向：循环已结束/任务已移除）。</summary>
        /// <param name="count">计数读取委托。</param>
        /// <param name="expected">期望值（应保持不变）。</param>
        /// <param name="settleMs">停顿毫秒数。</param>
        public static async Task AssertStaysAsync(Func<int> count, int expected, int settleMs = 120)
        {
            await Task.Delay(settleMs);
            Assert.Equal(expected, count());
        }
    }

    internal sealed class RecordingWork : IScheduledWork
    {
        private int _concurrent;
        private int _execCount;
        private int _maxConcurrent;

        public RecordingWork(string name, ITrigger trigger)
        {
            Name = name;
            Trigger = trigger;
        }

        public string Name { get; }

        public ITrigger Trigger { get; }

        /// <summary>自定义执行体；缺省立即完成。签名：(ct) => Task。</summary>
        public Func<CancellationToken, Task>? Body { get; set; }

        /// <summary>累计执行次数（执行体入口即 +1）。</summary>
        public int ExecCount => Volatile.Read(ref _execCount);

        /// <summary>观察到的最大同时在执行的次数（不重入断言用，应恒为 1）。</summary>
        public int MaxConcurrent => Volatile.Read(ref _maxConcurrent);

        public Func<CancellationToken, Task> ExecuteAsync => RunAsync;

        private async Task RunAsync(CancellationToken ct)
        {
            int c = Interlocked.Increment(ref _concurrent);
            UpdateMax(c);
            Interlocked.Increment(ref _execCount);
            try
            {
                if (Body is not null)
                {
                    await Body(ct);
                }
            }
            finally
            {
                Interlocked.Decrement(ref _concurrent);
            }
        }

        private void UpdateMax(int c)
        {
            int m;
            do
            {
                m = Volatile.Read(ref _maxConcurrent);
                if (c <= m)
                {
                    return;
                }
            }
            while (Interlocked.CompareExchange(ref _maxConcurrent, c, m) != m);
        }
    }
}
