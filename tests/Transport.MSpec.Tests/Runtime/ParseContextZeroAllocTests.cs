using Transport.MSpec.Parser;
using Transport.MSpec.Runtime;
using Transport.MSpec.TestHelpers;

namespace Transport.MSpec.Tests.Runtime
{
    /// <summary>
    ///     零分配（彻底版）——ParseContext 双轨读取的**专项回归网**。
    ///
    ///     背景（非对齐语义必须保持）：mspec 位字段广泛使用（上游语料数十处实证），
    ///     PLC4X parity 下 byte/uint 字段语义是"当前位置起 N bit"，**不保证字节对齐** ——
    ///     一个 [simple bit] 之后的 [simple uint 16] 从 bit 偏移 1 开始读。
    ///     零分配改造（对齐走 Span.Slice 快路径）绝不能破坏非对齐语义；
    ///     而**多数既有测试用例恰好字节对齐**，抓不到这类回归 → 本文件专门补：
    ///     <list type="bullet">
    ///         <item>①-⑤ 非对齐位级慢路径的**数值正确性**（期望值全部由位级公式
    ///             独立实算：0x81=10000001、0xAB=10101011，消费 bit7 后取 16 bit
    ///             = 0000001_1010101_1 = 0x0357）</item>
    ///         <item>⑥ 非对齐读取**确有分配**——反向锁定慢路径被真实走到
    ///             （零分配将意味着误入 Span 快路径 = 位字段语义被破坏）</item>
    ///         <item>⑦ 对齐读取（ReadByte/UInt16/32/64/Float32/64/ReadBytesSpan）
    ///             **实测 0 分配**（GC.GetAllocatedBytesForCurrentThread，
    ///             零分配必须实测证明，不能只靠"代码看起来没 new"）</item>
    ///         <item>⑧ 引擎级端到端：mspec [simple bit]+[simple uint 16] 解码
    ///             走非对齐路径得到正确值（双轨在真实解码管线中生效的证明）</item>
    ///     </list>
    /// </summary>
    public class ParseContextZeroAllocTests
    {
        private static readonly byte[] BitFrame = [0x81, 0xAB, 0xCD, 0xEF];


        [Fact]
        public void ReadBit_Then_ReadUInt16_Unaligned_ReadsBitwiseNotAligned()
        {
            ParseContext ctx = new(BitFrame);

            Assert.True(ctx.ReadBit());

            ushort value = ctx.ReadUInt16();

            Assert.NotEqual((ushort)0xABCD, value);
            Assert.Equal((ushort)0x0357, value);
            Assert.Equal(2, ctx.Position);
        }

        [Fact]
        public void ReadBit_Then_ReadUInt16_LittleEndian_Unaligned()
        {
            ParseContext ctx = new(BitFrame) { ByteOrder = ByteOrder.LittleEndian };

            Assert.True(ctx.ReadBit());

            ushort value = ctx.ReadUInt16();

            Assert.Equal((ushort)0x5703, value);
        }

        [Fact]
        public void ReadBit_Then_ReadByte_Unaligned_TakesNext8Bits()
        {
            ParseContext ctx = new(BitFrame);

            Assert.True(ctx.ReadBit());

            byte value = ctx.ReadByte();

            Assert.NotEqual((byte)0xAB, value);
            Assert.Equal((byte)0x03, value);
        }

        [Fact]
        public void ReadBit_Then_ReadBytes_Unaligned_AccumulatesBitwise()
        {
            ParseContext ctx = new(BitFrame);

            Assert.True(ctx.ReadBit());

            byte[] bytes = ctx.ReadBytes(2);

            Assert.Equal([0x03, 0x57], bytes);
        }

        [Fact]
        public void ReadBit_Then_ReadUInt32_Unaligned_SpansFourBytes()
        {
            ParseContext ctx = new([0x81, 0xAB, 0xCD, 0xEF, 0xFF]);

            Assert.True(ctx.ReadBit());

            uint value = ctx.ReadUInt32();

            Assert.Equal(0x03579BDFu, value);
            Assert.Equal(4, ctx.Position);
        }


        [Fact]
        public void UnalignedReads_DoAllocate_ProvingBitwiseSlowPathEngaged()
        {
            ParseContext ctx = new(BitFrame);
            Assert.True(ctx.ReadBit());

            ParseContext warm = new(BitFrame);
            warm.ReadBit();
            _ = warm.ReadUInt16();

            long before = GC.GetAllocatedBytesForCurrentThread();
            _ = ctx.ReadUInt16();
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

            Assert.True(allocated > 0,
                $"非对齐 ReadUInt16 应走位级物化慢路径（有分配），实测 {allocated} 字节——" +
                "若为 0 说明 Span 快路径被误用于非对齐位字段");
        }


        [Fact]
        public void AlignedReads_AllocateZero_MeasuredByGc()
        {
            byte[] buffer = new byte[64];
            for (int i = 0; i < buffer.Length; i++)
            {
                buffer[i] = (byte)(i * 7 + 3);
            }

            ParseContext ctx = new(buffer);

            WarmAlignedReads(ctx);
            WarmAlignedReads(ctx);

            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 1000; i++)
            {
                WarmAlignedReads(ctx);
            }

            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

            Assert.True(allocated == 0,
                $"对齐读取 1000 轮应零分配，实测 {allocated} 字节（每轮 = ReadByte+UInt16+UInt32+UInt64+Float32+Float64+ReadBytesSpan）");
        }

        private static void WarmAlignedReads(ParseContext ctx)
        {
            ctx.Position = 0;
            _ = ctx.ReadByte();
            ctx.Position = 0;
            _ = ctx.ReadUInt16();
            ctx.Position = 0;
            _ = ctx.ReadUInt32();
            ctx.Position = 0;
            _ = ctx.ReadUInt64();
            ctx.Position = 0;
            _ = ctx.ReadFloat32();
            ctx.Position = 0;
            _ = ctx.ReadFloat64();
            ctx.Position = 0;
            _ = ctx.ReadBytesSpan(32);
        }

        [Fact]
        public void AlignedReads_ProduceSameValuesAsBefore_ZeroAllocRefactor()
        {
            byte[] buffer = [0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08];

            ParseContext be = new(buffer);
            Assert.Equal((byte)0x01, be.ReadByte());
            be.Position = 0;
            Assert.Equal((ushort)0x0102, be.ReadUInt16());
            be.Position = 0;
            Assert.Equal(0x01020304u, be.ReadUInt32());
            be.Position = 0;
            Assert.Equal(0x0102030405060708ul, be.ReadUInt64());

            ParseContext le = new(buffer) { ByteOrder = ByteOrder.LittleEndian };
            Assert.Equal((ushort)0x0201, le.ReadUInt16());
            le.Position = 0;
            Assert.Equal(0x04030201u, le.ReadUInt32());
            le.Position = 0;
            Assert.Equal(0x0807060504030201ul, le.ReadUInt64());
        }


        [Fact]
        public void Engine_BitThenUint16_Unaligned_DecodesBitwise()
        {
            const string mspec = "[type T\n    [simple bit flag]\n    [simple uint 16 value]\n]";
            CompiledCorpus corpus = CreateEngine(mspec);

            Dictionary<string, object?> result = corpus.Decode("T", BitFrame);

            Assert.True(Convert.ToBoolean(result["flag"]));
            Assert.Equal(0x0357L, Convert.ToInt64(result["value"]));
        }

        [Fact]
        public void Engine_BitThenByteThenUint16_Unaligned_Cascades()
        {
            const string mspec = "[type T\n    [simple bit flag]\n    [simple byte b]\n    [simple uint 16 value]\n]";
            CompiledCorpus corpus = CreateEngine(mspec);

            Dictionary<string, object?> result = corpus.Decode("T", BitFrame);

            Assert.True(Convert.ToBoolean(result["flag"]));
            Assert.Equal(0x03L, Convert.ToInt64(result["b"]));
            Assert.Equal(0x579BL, Convert.ToInt64(result["value"]));
        }

        private static CompiledCorpus CreateEngine(string mspec) =>
            InlineCorpusHarness.ForAllTypes(mspec);
    }
}
