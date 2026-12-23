using Xunit;

namespace Transport.Core.Tests
{
    /// <summary>
    ///     <see cref="IProtocolCodec.SupportsLengthDrivenFraming" /> 能力标志（接口层）。
    ///
    ///     为什么需要它：Device 迁移不能一刀切。普查（script/census_codec_framing.py）实测
    ///     33 个 codec 中 19 个是 D 类（GetFrameLength 落基类默认 availableBytes = "有多少算多少"），
    ///     它们迁移到 FrameReader 会**每帧只交付 1 字节**（探针实测证实）。
    ///
    ///     渐进方案：codec 显式声明自己是否有真实的帧边界判定能力；Device 据此选择
    ///     FrameReader 新路径或旧 SendReceiveAsync 路径。档3 协议逐个补完定帧能力后
    ///     把声明翻为 true，Device **无需再改**即自动切换。
    ///
    ///     基类 MSpecProtocolCodec 的派生规则测试在
    ///     Transport.MSpec.Tests/FramingCapabilityBaseTests.cs（Core 不引用 MSpec，分层使然）。
    /// </summary>
    public class FramingCapabilityTests
    {
        private sealed class BareCodec : IProtocolCodec
        {
            public string ProtocolName => "Bare";
            public byte[] Encode(ProtocolRequest request) => [];
            public ProtocolResponse Decode(byte[] data) => new() { IsSuccess = true, Data = data };
            public FrameCheckResult CheckFrame(byte[] buffer, int offset, int length) => FrameCheckResult.Complete;
        }

        [Fact]
        public void SupportsLengthDrivenFraming_DimDefault_IsFalse()
        {
            IProtocolCodec codec = new BareCodec();

            Assert.False(codec.SupportsLengthDrivenFraming);
        }

        [Fact]
        public void SupportsLengthDrivenFraming_DimDefault_ConsistentWithGetFrameLengthFallback()
        {
            IProtocolCodec codec = new BareCodec();

            Assert.False(codec.SupportsLengthDrivenFraming);
            Assert.Equal(10, codec.GetFrameLength(new byte[16], 10));
        }
    }
}
