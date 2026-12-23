using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Transport;
using Transport.Modbus.Codec;
using Transport.MSpec;
using Transport.MSpec.Ast;
using Transport.MSpec.Compiled;
using Transport.MSpec.Runtime;
using Transport.MSpec.TestHelpers;
using Xunit;


namespace Transport.Modbus.Tests.Codec
{
    public class CompiledCodecFrozenLegacyTests
    {
        private const string RootType = "ModbusADU";

        private static readonly MSpecCompiledCodecDescriptor Compiled = ResolveCompiled();

        private static readonly Func<string, object?[], object?> StaticCalls = CreateStaticCalls();

        private static MSpecCompiledCodecDescriptor ResolveCompiled()
        {
            Assert.True(
                MSpecCompiledCodecs.TryGetCodec(RootType, out MSpecCompiledCodecDescriptor? descriptor),
                "编译式 codec 未注册：module initializer 没跑或生成通道没生效");
            return descriptor!;
        }

        private static Func<string, object?[], object?> CreateStaticCalls()
        {
            Func<string, object?[], object?> handler = ModbusStaticHelper.CreateHandler(out Action<MSpecCompiledTypeEncoder?> bind);
            bind(Compiled.EncodeType);
            return handler;
        }

        private static Dictionary<string, object> Parameters(string driverType, bool response) => new()
        {
            ["driverType"] = driverType,
            ["response"] = response
        };


        [Fact]
        public void Registry_RegistersModbusRootAndAllThreeFramingProbes()
        {
            Assert.Equal(RootType, Compiled.RootTypeName);
            foreach (string framing in new[] { "ModbusTcpFraming", "ModbusRtuFraming", "ModbusAsciiFraming" })
            {
                Assert.True(MSpecCompiledCodecs.TryGetFrameProbe(framing, out _), $"{framing} 探针未注册");
            }
        }

        /// <summary>
        ///     接线锁：三个变体的 <c>GetFrameLength</c> 必须走**生成代码**（不是引擎探针）。
        /// </summary>
        [Theory]
        [InlineData("Tcp")]
        [InlineData("Rtu")]
        [InlineData("Ascii")]
        public void Codec_IsWiredToTheCompiledProbe(string variant)
        {
            MSpecProtocolCodec codec = variant switch
            {
                "Tcp" => new ModbusTcpMSpecCodec(),
                "Rtu" => new ModbusRtuMSpecCodec(),
                _ => new ModbusAsciiMSpecCodec()
            };

            FieldInfo? field = typeof(MSpecProtocolCodec).GetField("_compiledFrameProbe", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.NotNull(field);

            byte[] probeInput = variant switch
            {
                "Tcp" => Connector_TcpFrame(),
                "Rtu" => Hex(LegacyFrozenData.RtuFramingProbe[0].Frame),
                _ => System.Text.Encoding.ASCII.GetBytes(":01030200 2A")
            };

            _ = codec.GetFrameLength(probeInput, probeInput.Length);
            Assert.NotNull(field!.GetValue(codec));
            Assert.IsType<MSpecCompiledFrameProbe>(field.GetValue(codec));
        }


        public static IEnumerable<object[]> TcpFramingRows() => RowIndexes(LegacyFrozenData.TcpFramingProbe.Length);

        public static IEnumerable<object[]> TcpFramingNonZeroProtocolRows() => RowIndexes(LegacyFrozenData.TcpFramingProbeNonZeroProtocol.Length);

        public static IEnumerable<object[]> RtuFramingRows() => RowIndexes(LegacyFrozenData.RtuFramingProbe.Length);

        public static IEnumerable<object[]> AsciiFramingRows() => RowIndexes(LegacyFrozenData.AsciiFramingProbe.Length);

        public static IEnumerable<object[]> TcpAduRows() => RowIndexes(LegacyFrozenData.TcpAdu.Length);

        public static IEnumerable<object[]> RtuAduRows() => RowIndexes(LegacyFrozenData.RtuAdu.Length);

        public static IEnumerable<object[]> AsciiAduRows() => RowIndexes(LegacyFrozenData.AsciiAdu.Length);

        public static IEnumerable<object[]> ErrorPduRows() => RowIndexes(LegacyFrozenData.ErrorPduTcpAdu.Length);

        private static IEnumerable<object[]> RowIndexes(int count) => Enumerable.Range(0, count).Select(i => new object[] { i });

        [Theory]
        [MemberData(nameof(TcpFramingRows))]
        public void TcpFramingProbe_Row_MatchesFrozenLegacy(int index)
        {
            (int available, int declaredLength, int expected) = LegacyFrozenData.TcpFramingProbe[index];
            Assert.True(MSpecCompiledCodecs.TryGetFrameProbe("ModbusTcpFraming", out MSpecCompiledFrameProbe probe));
            byte[] frame = Connector_TcpFrame(declaredLength);
            int effective = Math.Min(available, frame.Length);
            int actual = probe(frame.AsSpan(0, effective), effective, null, null, null);
            Assert.True(expected == actual,
                $"available={available} declaredLength={declaredLength}: 冻结 {expected}, 实际 {actual}");
        }

        [Theory]
        [MemberData(nameof(TcpFramingNonZeroProtocolRows))]
        public void TcpFramingProbeNonZeroProtocol_Row_MatchesFrozenLegacy(int index)
        {
            (int available, int expected) = LegacyFrozenData.TcpFramingProbeNonZeroProtocol[index];
            Assert.True(MSpecCompiledCodecs.TryGetFrameProbe("ModbusTcpFraming", out MSpecCompiledFrameProbe probe));
            byte[] frame = Connector_TcpFrame();
            frame[2] = 0x00;
            frame[3] = 0x01;
            int effective = Math.Min(available, frame.Length);
            int actual = probe(frame.AsSpan(0, effective), effective, null, null, null);
            Assert.True(expected == actual, $"available={available}: 冻结 {expected}, 实际 {actual}");
        }

        [Theory]
        [MemberData(nameof(RtuFramingRows))]
        public void RtuFramingProbe_Row_MatchesFrozenLegacy(int index)
        {
            (string frameHex, int available, int expected, string pduCase) = LegacyFrozenData.RtuFramingProbe[index];
            Assert.True(MSpecCompiledCodecs.TryGetFrameProbe("ModbusRtuFraming", out MSpecCompiledFrameProbe probe));
            byte[] frame = Hex(frameHex);
            int effective = Math.Min(available, frame.Length);
            int actual = probe(frame.AsSpan(0, effective), effective, ModbusStaticHelper.CreateCompiledTerminator(), null, null);
            Assert.True(expected == actual,
                $"{pduCase} available={available}: 冻结 {expected}, 实际 {actual}");
        }

        [Theory]
        [MemberData(nameof(AsciiFramingRows))]
        public void AsciiFramingProbe_Row_MatchesFrozenLegacy(int index)
        {
            (string frameHex, int available, int expected, string pduCase) = LegacyFrozenData.AsciiFramingProbe[index];
            Assert.True(MSpecCompiledCodecs.TryGetFrameProbe("ModbusAsciiFraming", out MSpecCompiledFrameProbe probe));
            byte[] frame = Hex(frameHex);
            int effective = Math.Min(available, frame.Length);
            int actual = probe(frame.AsSpan(0, effective), effective, ModbusStaticHelper.CreateCompiledTerminator(), null, null);
            Assert.True(expected == actual,
                $"{pduCase} available={available}: 冻结 {expected}, 实际 {actual}");
        }


        [Fact]
        public void TcpAdu_MatchesFrozenLegacy()
        {
            AssertAduTable(LegacyFrozenData.TcpAdu, "MODBUS_TCP", "ModbusTcpADU");
        }

        [Fact]
        public void RtuAdu_MatchesFrozenLegacy()
        {
            AssertAduTable(LegacyFrozenData.RtuAdu, "MODBUS_RTU", "ModbusRtuADU");
        }

        [Fact]
        public void AsciiAdu_MatchesFrozenLegacy()
        {
            AssertAduTable(LegacyFrozenData.AsciiAdu, "MODBUS_ASCII", "ModbusAsciiADU");
        }

        [Fact]
        public void ErrorPdu_MatchesFrozenLegacy()
        {
            AssertAduTable(LegacyFrozenData.ErrorPduTcpAdu, "MODBUS_TCP", "ModbusTcpADU", BuildErrorPdu);
        }

        private static void AssertAduTable(
            (string Case, string Hex, string Dump)[] table,
            string driverType,
            string aduCase,
            Func<string, Dictionary<string, object>>? pduBuilder = null)
        {
            Assert.NotEmpty(table);
            foreach ((string caseName, string frozenHex, string frozenDump) in table)
            {
                object[] fixture = ModbusPduCaseFixtures.PduCases().FirstOrDefault(r => (string)r[0] == caseName)
                    ?? new object[] { caseName, "empty", 0x03 };
                bool isResponse = caseName.Contains("Response", StringComparison.Ordinal);

                Dictionary<string, object> values = new()
                {
                    ["_type"] = aduCase,
                    ["pdu"] = pduBuilder is null
                        ? BuildPduValues(caseName, (string)fixture[1], (int)fixture[2])
                        : pduBuilder(caseName)
                };
                if (aduCase == "ModbusTcpADU")
                {
                    values["transactionIdentifier"] = (ushort)0x1234;
                    values["unitIdentifier"] = (byte)1;
                }
                else
                {
                    values["address"] = (byte)1;
                }

                Dictionary<string, object> parameters = Parameters(driverType, isResponse);

                byte[]? encoded = Compiled.Encode(values, parameters, StaticCalls);
                Assert.NotNull(encoded);
                Assert.True(
                    string.Equals(frozenHex, Convert.ToHexString(encoded!), StringComparison.Ordinal),
                    $"{caseName}: 编码字节与冻结副本不符\n  冻结 {frozenHex}\n  实际 {Convert.ToHexString(encoded!)}");

                Dictionary<string, object?>? decoded = Compiled.Decode(new ReadOnlyMemory<byte>(Hex(frozenHex)), parameters, StaticCalls);
                Assert.NotNull(decoded);
                Assert.True(
                    string.Equals(LegacyFrozen.Normalize(frozenDump), LegacyFrozen.Normalize(LegacyFrozen.Dump(decoded!)), StringComparison.Ordinal),
                    $"{caseName}: 解码字典与冻结副本不符\n{frozenDump}\n---\n{LegacyFrozen.Dump(decoded!)}");
            }
        }

        /// <summary>
        ///     冻结表覆盖锁：三张 ADU 表 + 错误 PDU 必须覆盖语料 <c>ModbusPDU</c> 的**每一个** case。
        /// </summary>
        [Fact]
        public void FrozenTable_CoversEveryCorpusPduCase()
        {
            MSpecFile file = new ModbusTcpMSpecCodec().GetMSpecFile();
            DiscriminatedTypeDefinition pdu = file.Types
                .OfType<DiscriminatedTypeDefinition>()
                .Single(t => t.Name == "ModbusPDU");
            TypeSwitchField typeSwitch = pdu.Fields.OfType<TypeSwitchField>().Single();

            List<string> corpusCases = typeSwitch.Cases.Select(c => c.Name).OrderBy(n => n, StringComparer.Ordinal).ToList();
            List<string> covered = LegacyFrozenData.TcpAdu
                .Concat(LegacyFrozenData.RtuAdu)
                .Concat(LegacyFrozenData.AsciiAdu)
                .Select(row => row.Case)
                .Concat(LegacyFrozenData.ErrorPduTcpAdu.Select(row => row.Case))
                .Distinct(StringComparer.Ordinal)
                .OrderBy(n => n, StringComparer.Ordinal)
                .ToList();

            Assert.Equal(corpusCases, covered);
        }

        /// <summary>
        ///     4c 第 1 段的验收面：三个 codec 走完「编码（含 CRC/LRC 校验和）→ 解码 → 成帧三态」后，
        ///     基类的懒建引擎字段仍然是**未物化**状态 —— 本家族内没有任何路径回落引擎。
        /// </summary>
        [Theory]
        [InlineData("Tcp")]
        [InlineData("Rtu")]
        [InlineData("Ascii")]
        public void Codec_DoesNotMaterializeTheRuntimeEngine(string variant)
        {
            MSpecProtocolCodec codec = variant switch
            {
                "Tcp" => new ModbusTcpMSpecCodec(),
                "Rtu" => new ModbusRtuMSpecCodec(),
                _ => new ModbusAsciiMSpecCodec()
            };

            ProtocolRequest request = new()
            {
                FunctionCode = 0x03,
                SlaveAddress = 0x11,
                StartAddress = 0x0010,
                Quantity = 2
            };

            byte[] frame = codec.Encode(request);
            Assert.NotEmpty(frame);
            _ = codec.Decode(frame);
            _ = codec.GetFrameLength(frame, frame.Length);

            Assert.Null(typeof(MSpecProtocolCodec).GetField("_engine", BindingFlags.Instance | BindingFlags.NonPublic));  // 终态锁：引擎已删除，字段不得复活
        }

        /// <summary>
        ///     错误码静态表与语料 <c>ModbusErrorCode</c> 逐成员相等（引擎删除后这张表是唯一来源）。
        /// </summary>
        [Fact]
        public void ErrorCodeTable_MatchesCorpus()
        {
            MSpecFile file = new ModbusTcpMSpecCodec().GetMSpecFile();
            EnumDefinition errorCode = file.Types.OfType<EnumDefinition>().Single(e => e.Name == "ModbusErrorCode");

            Assert.NotEmpty(errorCode.Values);
            MSpecExpressionEvaluator evaluator = new(new Dictionary<string, object>());
            foreach (EnumValue value in errorCode.Values)
            {
                Assert.NotNull(value.ValueExpression);
                long expected = MSpecExpressionEvaluator.ToLong(evaluator.Evaluate(value.ValueExpression!));
                Assert.True(expected > 0, $"{value.Name}: 语料值不是正整数");

                byte actual = ModbusPduHelper.ResolveErrorCode(value.Name);
                Assert.True((byte)expected == actual, $"{value.Name}: 语料 {expected}, 静态表 {actual}");
            }
        }


        [Fact]
        public void UnsupportedDriverType_ReturnsNull()
        {
            Dictionary<string, object> values = new()
            {
                ["_type"] = "ModbusRtuADU",
                ["address"] = (byte)1,
                ["pdu"] = new Dictionary<string, object>
                {
                    ["_type"] = "ModbusPDUReadHoldingRegistersRequest",
                    ["errorFlag"] = false,
                    ["functionFlag"] = 0x03L,
                    ["startingAddress"] = (ushort)0,
                    ["quantity"] = (ushort)2
                }
            };

            Dictionary<string, object> parameters = new() { ["driverType"] = "MODBUS_UNKNOWN", ["response"] = false };
            Assert.Null(Compiled.Encode(values, parameters, null));
            Assert.Null(Compiled.Decode(new ReadOnlyMemory<byte>(new byte[10]), parameters, null));
        }


        private static Dictionary<string, object> BuildPduValues(string caseName, string shape, int functionCode) =>
            ModbusPduCaseFixtures.BuildPduValues(caseName, shape, functionCode);

        private static Dictionary<string, object> BuildErrorPdu(string caseName) => new()
        {
            ["_type"] = "ModbusPDUError",
            ["errorFlag"] = true,
            ["functionFlag"] = 0x03L,
            ["exceptionCode"] = "ILLEGAL_DATA_ADDRESS"
        };

        private static byte[] Connector_TcpFrame(int declaredLength = 6) => Connector_TcpFrameCore(declaredLength);

        private static byte[] Connector_TcpFrameCore(int declaredLength)
        {
            byte[] frame = new byte[306];
            frame[0] = 0x00;
            frame[1] = 0x01;
            frame[2] = 0x00;
            frame[3] = 0x00;
            frame[4] = (byte)(declaredLength >> 8);
            frame[5] = (byte)(declaredLength & 0xFF);
            return frame;
        }

        private static byte[] Hex(string hex)
        {
            byte[] bytes = new byte[hex.Length / 2];
            for (int i = 0; i < bytes.Length; i++)
            {
                bytes[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
            }

            return bytes;
        }
    }
}
