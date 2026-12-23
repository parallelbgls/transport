using System;
using System.Collections.Generic;
using System.Reflection;
using Transport;
using Transport.Modbus.Codec;
using Transport.MSpec;
using Xunit;

namespace Transport.Modbus.Tests.Codec
{
    /// <summary>
    ///     「成帧规则入语料」试点：Modbus 三变体的语料帧长通道与两条锁。
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         本类只锁**语料路线特有**的性质，逐功能码的数值表仍由
    ///         <see cref="ModbusRtuAsciiFramingTests" /> / <see cref="ModbusRtuFramingGapTests" /> /
    ///         <see cref="ModbusTcpFramingTests" /> 锁定（迁移前后断言一字未改 ⇒ 行为等价的证据）。
    ///     </para>
    ///     <para>
    ///         锁 A（缺键失步）：表外功能码必须返回 <see cref="FrameFraming.Desynchronized" />，
    ///         **绝不返回 0 或正数**。理由是探针 P9a 的实测：<c>typeSwitch</c> 无匹配 case 时引擎
    ///         静默跳过、返回字典里根本没有帧长键；拿 0 当帧长会静默切错帧，比抛异常更危险。
    ///         语料侧的兜底 case 显式产出 0，codec 侧「缺键 ⇒ 失步」+「0 ⇒ 失步」是两道独立的闸。
    ///     </para>
    /// </remarks>
    public class ModbusCorpusFramingTests
    {
        private readonly ModbusTcpMSpecCodec _tcp = new();
        private readonly ModbusRtuMSpecCodec _rtu = new();
        private readonly ModbusAsciiMSpecCodec _ascii = new();

        /// <summary>
        ///     表外功能码（0x0A/0x60/0x64/0x7F 都不在任何响应表里，且 bit7=0 ⇒ 不是异常响应）。
        /// </summary>
        [Theory]
        [InlineData(0x09)]
        [InlineData(0x0A)]
        [InlineData(0x60)]
        [InlineData(0x64)]
        [InlineData(0x7F)]
        public void Rtu_UnlistedFunctionCode_IsDesynchronized_NeverZeroOrPositive(byte functionCode)
        {
            byte[] buffer = [0x01, functionCode, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00];

            int length = _rtu.GetFrameLength(buffer, buffer.Length);

            Assert.Equal(FrameFraming.Desynchronized, length);
            Assert.True(length <= FrameFraming.Desynchronized,
                $"帧长只能是三态哨兵或正数；表外功能码实得 {length}（0 会被静默当空帧切走）");
        }

        /// <summary>
        ///     语料兜底 case 显式产出 0 ⇒ codec 必须把它翻成失步（0 不是合法帧长）。
        /// </summary>
        [Fact]
        public void Rtu_FallbackCase_ZeroSignal_IsNotAFrameLength()
        {
            byte[] buffer = [0x01, 0x64, 0x02, 0x00, 0x00];

            int length = _rtu.GetFrameLength(buffer, buffer.Length);

            Assert.NotEqual(0, length);
            Assert.Equal(FrameFraming.Desynchronized, length);
        }


        public static TheoryData<Type> ModbusCodecTypes() => new()
        {
            typeof(ModbusTcpMSpecCodec),
            typeof(ModbusRtuMSpecCodec),
            typeof(ModbusAsciiMSpecCodec)
        };

        [Theory]
        [MemberData(nameof(ModbusCodecTypes))]
        public void Codec_DoesNotOverride_GetFrameLength(Type codecType)
        {
            MethodInfo method = codecType.GetMethod(nameof(IProtocolCodec.GetFrameLength))!;

            Assert.Equal(typeof(MSpecProtocolCodec).FullName, method.GetBaseDefinition().DeclaringType!.FullName);
        }

        [Theory]
        [MemberData(nameof(ModbusCodecTypes))]
        public void Codec_DeclaresLengthDrivenFraming(Type codecType)
        {
            IProtocolCodec codec = (IProtocolCodec)Activator.CreateInstance(codecType)!;

            Assert.True(codec.SupportsLengthDrivenFraming);
        }


        [Fact]
        public void Tcp_ExceptionResponse_FramesByDeclaredLength()
        {
            byte[] buffer = [0x00, 0x01, 0x00, 0x00, 0x00, 0x03, 0x01, 0x83, 0x02];

            Assert.Equal(9, _tcp.GetFrameLength(buffer, buffer.Length));
        }

        [Fact]
        public void Rtu_ExceptionResponse_IsFiveBytes()
        {
            byte[] buffer = [0x01, 0x83, 0x02, 0xAA, 0xBB];

            Assert.Equal(5, _rtu.GetFrameLength(buffer, buffer.Length));
        }

        [Fact]
        public void Ascii_ExceptionResponse_FramesByCrlf()
        {
            byte[] buffer = System.Text.Encoding.ASCII.GetBytes(":0183025A\r\n");

            Assert.Equal(buffer.Length, _ascii.GetFrameLength(buffer, buffer.Length));
        }


        [Fact]
        public void Tcp_TruncatedHeader_ReturnsNeedMoreData()
        {
            byte[] buffer = [0x00, 0x01, 0x00, 0x00, 0x00];

            Assert.Equal(FrameFraming.NeedMoreData, _tcp.GetFrameLength(buffer, buffer.Length));
        }

        [Fact]
        public void Rtu_TruncatedAfterByteCount_StillReportsDeclaredLength()
        {
            byte[] buffer = [0x01, 0x03, 0x04];

            Assert.Equal(9, _rtu.GetFrameLength(buffer, buffer.Length));
        }

        [Fact]
        public void Ascii_TruncatedBeforeCrlf_ReturnsNeedMoreData()
        {
            byte[] buffer = System.Text.Encoding.ASCII.GetBytes(":0103001000");

            Assert.Equal(FrameFraming.NeedMoreData, _ascii.GetFrameLength(buffer, buffer.Length));
        }

        [Fact]
        public void Ascii_SingleCrAtEnd_IsNotAFrameEnd()
        {
            byte[] buffer = System.Text.Encoding.ASCII.GetBytes(":010300100002\r");

            Assert.Equal(FrameFraming.NeedMoreData, _ascii.GetFrameLength(buffer, buffer.Length));
        }


        [Fact]
        public void Tcp_DirtyTailBeyondDeclaredFrame_IsIgnored()
        {
            byte[] buffer = new byte[4096];
            Array.Fill(buffer, (byte)0xEE);
            buffer[0] = 0x00; buffer[1] = 0x01;
            buffer[2] = 0x00; buffer[3] = 0x00;
            buffer[4] = 0x00; buffer[5] = 0x0A;
            buffer[6] = 0x01; buffer[7] = 0x03; buffer[8] = 0x06;

            Assert.Equal(16, _tcp.GetFrameLength(buffer.AsSpan(0, 32), 32));
        }

        [Fact]
        public void Rtu_DirtyTailBeyondFrame_IsIgnored()
        {
            byte[] buffer = new byte[512];
            Array.Fill(buffer, (byte)0xEE);
            byte[] frame = [0x01, 0x03, 0x04, 0x00, 0x0A, 0x00, 0x14];
            frame.CopyTo(buffer, 0);

            Assert.Equal(9, _rtu.GetFrameLength(buffer, buffer.Length));
        }

        [Fact]
        public void Ascii_DirtyTailWithStrayCrlf_StillDeliversFirstFrameOnly()
        {
            byte[] frame = System.Text.Encoding.ASCII.GetBytes(":010300100002\r\n");
            byte[] buffer = new byte[64];
            Array.Fill(buffer, (byte)0xEE);
            frame.CopyTo(buffer, 0);

            Assert.Equal(frame.Length, _ascii.GetFrameLength(buffer, buffer.Length));
        }


        [Theory]
        [InlineData(0x01, 6)]
        [InlineData(0x02, 6)]
        [InlineData(0x03, 4)]
        [InlineData(0x04, 8)]
        [InlineData(0x0C, 8)]
        [InlineData(0x11, 3)]
        [InlineData(0x14, 6)]
        [InlineData(0x15, 6)]
        [InlineData(0x17, 6)]
        public void Rtu_ReadClassFamily_IsFivePlusByteCount(byte functionCode, byte byteCount)
        {
            byte[] buffer = [0x01, functionCode, byteCount];

            Assert.Equal(5 + byteCount, _rtu.GetFrameLength(buffer, buffer.Length));
        }
    }
}
