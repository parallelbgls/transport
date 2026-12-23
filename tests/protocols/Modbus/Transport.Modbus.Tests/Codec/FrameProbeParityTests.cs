using System;
using System.Collections.Generic;
using System.Text;
using Transport;
using Transport.Modbus.Codec;
using Transport.MSpec.Parser;
using Transport.MSpec.Runtime;
using Transport.MSpec.TestHelpers;
using Xunit;

namespace Transport.Modbus.Tests.Codec
{
    /// <summary>
    ///     帧长快路径（生成代码的成帧探针）与完整解码通道的**差分锁**。
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         快路径不是「另一套帧长算法」，而是同一条语料判据的**免分配执行面**：不产出结果字典、
    ///         不物化数组、不逐字段合并变量。它与完整解码等价这件事不能只靠代码审阅 —— 本类对每个
    ///         Modbus 变体、每个代表性帧、**每一个前缀长度**（<c>1..frame.Length</c>）逐一比对两条通道的
    ///         三态结论与数值，任何一处分歧都立即失败。
    ///     </para>
    ///     <para>
    ///         比对口径（与 <c>MSpecProtocolCodec.CorpusGetFrameLength</c> 的映射表同源）：
    ///         <c>MSpecBufferUnderrunException ⇒ NeedMoreData</c>；键缺失 / const 不符 / 其它解析异常
    ///         ⇒ Desynchronized；解出正值且 ≤ <see cref="int.MaxValue" /> ⇒ Resolved + 该值；
    ///         解出 ≤ 0 ⇒ Desynchronized。
    ///     </para>
    ///     <para>
    ///         🔴 同时锁「快路径真的在跑」：支持档判错（例如语料加了属性、字段形状变化）会让快路径
    ///         静默回落到完整解码 —— 性能改进消失但功能全绿，是最难发现的一类退化。故每条用例都先断言
    ///         <see cref="CompiledProbe.IsSupported" /> 为真。
    ///     </para>
    /// </remarks>
    public class FrameProbeParityTests
    {
        private const string FrameLengthField = "totalFrameLength";

        /// <summary>三个 Modbus 帧长探针类型都必须落在快路径支持档内。</summary>
        [Theory]
        [InlineData("ModbusTcpFraming")]
        [InlineData("ModbusRtuFraming")]
        [InlineData("ModbusAsciiFraming")]
        public void ModbusFramingType_IsOnTheFastProbePath(string typeName)
        {
            CompiledCorpus engine = CompiledCorpus.FromCodec(new ModbusTcpMSpecCodec());
            CompiledProbe probe = engine.GetFrameLengthProbe(typeName, FrameLengthField);

            Assert.True(probe.IsSupported,
                $"语料类型 '{typeName}' 不在帧长快路径支持档内（{probe.UnsupportedReason}）—— " +
                "帧长通道会整条回落到完整解码，性能改进静默消失");
        }

        /// <summary>同一 (引擎, 类型, 字段) 取到的句柄必须是同一个缓存实例。</summary>
        [Fact]
        public void ProbeHandleIsCachedPerTypeAndField()
        {
            CompiledCorpus engine = CompiledCorpus.FromCodec(new ModbusTcpMSpecCodec());

            Assert.Same(engine.GetFrameLengthProbe("ModbusRtuFraming", FrameLengthField),
                engine.GetFrameLengthProbe("ModbusRtuFraming", FrameLengthField));
            Assert.NotSame(engine.GetFrameLengthProbe("ModbusRtuFraming", FrameLengthField),
                engine.GetFrameLengthProbe("ModbusTcpFraming", FrameLengthField));
        }

        /// <summary>Modbus TCP：读响应 / 异常响应 / 7 字节最小帧。</summary>
        public static TheoryData<string, byte[]> TcpFrames() => new()
        {
            { "ModbusTcpFraming", BuildTcpFrame(256, 250, protocolId: 0x0000) },
            { "ModbusTcpFraming", BuildTcpFrame(9, 3, protocolId: 0x0000) },
            { "ModbusTcpFraming", [0x00, 0x01, 0x00, 0x00, 0x00, 0x00, 0x01] },
            { "ModbusTcpFraming", [0x00, 0x01, 0x00, 0x01, 0x00, 0x02, 0x11, 0x22] },
        };

        /// <summary>Modbus RTU：读响应 / 异常 / 回显 / FC2B 对象表 / 表外功能码。</summary>
        public static TheoryData<string, byte[]> RtuFrames() => new()
        {
            { "ModbusRtuFraming", BuildRtuReadFrame(250) },
            { "ModbusRtuFraming", BuildRtuReadFrame(2) },
            { "ModbusRtuFraming", [0x01, 0x83, 0x02, 0x40, 0xF1] },
            { "ModbusRtuFraming", [0x01, 0x06, 0x00, 0x10, 0x00, 0x64, 0x89, 0x9E] },
            { "ModbusRtuFraming", [0x01, 0x2B, 0x0E, 0x01, 0x00, 0x00, 0x00, 0x02, 0x00, 0x03, 0x41, 0x42, 0x43, 0x04, 0x04, 0x44, 0x45, 0x46, 0x47, 0x00, 0x00] },
            { "ModbusRtuFraming", [0x01, 0x0A, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00] },
        };

        /// <summary>Modbus ASCII：253 字节长帧 / 短帧 / 缺 CR LF / 起始标记不符。</summary>
        public static TheoryData<string, byte[]> AsciiFrames() => new()
        {
            { "ModbusAsciiFraming", Encoding.ASCII.GetBytes(":" + new string('0', 250) + "\r\n") },
            { "ModbusAsciiFraming", Encoding.ASCII.GetBytes(":010300020004FB\r\n") },
            { "ModbusAsciiFraming", Encoding.ASCII.GetBytes(":0103") },
            { "ModbusAsciiFraming", Encoding.ASCII.GetBytes("X10300020004FB\r\n") },
        };

        [Theory]
        [MemberData(nameof(TcpFrames))]
        [MemberData(nameof(RtuFrames))]
        [MemberData(nameof(AsciiFrames))]
        public void ProbeMatchesFullDecodeForEveryPrefix(string typeName, byte[] frame)
        {
            CompiledCorpus engine = CompiledCorpus.FromCodec(new ModbusTcpMSpecCodec());
            CompiledProbe probe = engine.GetFrameLengthProbe(typeName, FrameLengthField);
            Assert.True(probe.IsSupported, $"'{typeName}' 不在快路径支持档内：{probe.UnsupportedReason}");

            Transport.MSpec.MSpecProtocolCodec? product = typeName switch
            {
                "ModbusTcpFraming" => new ModbusTcpMSpecCodec(),
                "ModbusRtuFraming" => new ModbusRtuMSpecCodec(),
                "ModbusAsciiFraming" => new ModbusAsciiMSpecCodec(),
                _ => null,
            };
            for (int available = 1; available <= frame.Length; available++)
            {
                ReadOnlySpan<byte> prefix = frame.AsSpan(0, available);

                CompiledProbeOutcome probeOutcome = probe.TryMeasure(prefix, available, null, out long probeLength);
                if (probeOutcome == CompiledProbeOutcome.Resolved && probeLength <= 0)
                {
                    probeOutcome = CompiledProbeOutcome.Desynchronized;
                    probeLength = 0;
                }

                if (product is not null)
                {
                    int productLength = product.GetFrameLength(prefix, available);
                    int productOutcome = productLength > 0
                        ? 1
                        : productLength == FrameFraming.NeedMoreData ? -1 : 0;
                    int probeCode = probeOutcome switch
                    {
                        CompiledProbeOutcome.Resolved => 1,
                        CompiledProbeOutcome.NeedMoreData => -1,
                        _ => 0,
                    };

                    Assert.True(productOutcome == probeCode,
                        $"{typeName} @{available}B：探针 {probeOutcome}，产品通道 {productLength}");
                    if (probeOutcome == CompiledProbeOutcome.Resolved)
                    {
                        Assert.Equal(productLength, probeLength);
                    }
                }
            }

            int finalLength = probe.Measure(frame, frame.Length, null);
            if (finalLength > 0)
            {
                Assert.Equal(frame.Length, finalLength);
            }
        }


        public static TheoryData<string, string, string> UnsupportedProfiles() => new()
        {
            {
                "optional field",
                "P1",
                """
                [type P1
                  [simple  uint 16 head]
                  [optional uint 16 tail]
                  [virtual uint 16 totalFrameLength 'head + 2']
                ]
                """
            },
            {
                "complex field",
                "P2",
                """
                [type InnerP
                  [simple uint 8 flag]
                ]
                [type P2
                  [simple  uint 16 head]
                  [simple  InnerP inner]
                  [virtual uint 16 totalFrameLength 'head + 2']
                ]
                """
            },
            {
                "field attribute outside the probe whitelist",
                "P3",
                """
                [type P3
                  [simple  uint 32 head encoding='"ASCII"']
                  [virtual uint 16 totalFrameLength 'head + 2']
                ]
                """
            },
            {
                "implicit field",
                "P4",
                """
                [type P4
                  [implicit uint 16 head '1']
                  [virtual  uint 16 totalFrameLength 'head + 2']
                ]
                """
            },
        };

        private static byte[] BuildTcpFrame(int totalLength, int mbapLength, int protocolId)
        {
            byte[] frame = new byte[totalLength];
            frame[0] = 0x00;
            frame[1] = 0x11;
            frame[2] = (byte)(protocolId >> 8);
            frame[3] = (byte)(protocolId & 0xFF);
            frame[4] = (byte)(mbapLength >> 8);
            frame[5] = (byte)(mbapLength & 0xFF);
            for (int i = 6; i < totalLength; i++)
            {
                frame[i] = (byte)(i & 0xFF);
            }

            return frame;
        }

        private static byte[] BuildRtuReadFrame(byte byteCount)
        {
            byte[] frame = new byte[5 + byteCount];
            frame[0] = 0x01;
            frame[1] = 0x03;
            frame[2] = byteCount;
            for (int i = 3; i < frame.Length; i++)
            {
                frame[i] = (byte)(i & 0xFF);
            }

            return frame;
        }
    }
}
