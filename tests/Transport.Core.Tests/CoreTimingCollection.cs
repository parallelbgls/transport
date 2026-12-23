using Xunit;

namespace Transport.Core.Tests
{
    /// <summary>
    ///     真实时钟 + 真实 TCP 的 E2E 用例独占禁用并行的 collection：
    ///     与其它测试类并行时线程池/定时器争用会让 50 ms 轮询的恢复等待超过 5 s 窗口（假红）。
    /// </summary>
    [CollectionDefinition("core-timing", DisableParallelization = true)]
    public sealed class CoreTimingCollection
    {
    }
}
