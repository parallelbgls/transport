using System;
using System.Collections.Generic;
using System.Linq;
using Transport.Modbus.Codec;
using Transport.MSpec.Compiled;
using Transport.MSpec.TestHelpers.Plc4x;
using Xunit;

namespace Transport.Modbus.Tests.Codec
{
    /// <summary>
    ///     plc4x 官方 parser/serializer 测试套件（Modbus 串行侧：ASCII 2 例 + RTU 2 例）——
    ///     编译式通道的第三方独立参照。
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         套件 XML 原样取自 <c>plc4go/assets/testing/protocols/modbus/{ascii,rtu}/ParserSerializerTestsuite.xml</c>，
    ///         与 <see cref="Plc4xXmlTestsuiteTests" />（TCP 6 例）共用 <c>ModbusADU</c> 根与 <c>ModbusPDU</c>
    ///         嵌套判别类型；本套件补的是串行侧的两件线上事实 —— CRC16（RTU）/ LRC（ASCII）校验和字段，
    ///         以及由 <c>driverType</c> 判别值分派的 ADU 外壳形状。
    ///     </para>
    ///     <para>
    ///         🔴 判定口径（拿上游 XML 当仲裁，不猜）：同一帧同时走编译式通道与 plc4x 期望值
    ///         <see cref="MSpecCompiledCodecDescriptor" /> —— ① 引擎 ≠ 编译式 ⇒ <b>编译式缺陷</b>，锁成
    ///         known-gap，不得用白名单掩盖；② 引擎 = 编译式、但与 plc4x 期望树不同 ⇒ <b>固有差异</b>，
    ///         在 <see cref="CompareOptions" /> 里逐路径登记；③ 三者一致 ⇒ 通过。
    ///     </para>
    /// </remarks>
    public class Plc4xXmlModbusSerialTestsuiteTests
    {
        private const string AsciiSuitePath = "modbus/ascii/ParserSerializerTestsuite.xml";
        private const string RtuSuitePath = "modbus/rtu/ParserSerializerTestsuite.xml";
        private const string RootType = "ModbusADU";
        private const int ExpectedCasesPerSuite = 2;

        private static readonly Plc4xTestsuite AsciiSuite = Plc4xTestsuiteRepository.Load(AsciiSuitePath);
        private static readonly Plc4xTestsuite RtuSuite = Plc4xTestsuiteRepository.Load(RtuSuitePath);

        private static readonly Plc4xTestsuite[] Suites = [AsciiSuite, RtuSuite];

        private static readonly Plc4xCompareOptions CompareOptions = new();

        /// <summary>两个套件合计 4 例（ASCII 2 + RTU 2）。</summary>
        public static IEnumerable<object[]> Testcases =>
            Suites.SelectMany(suite => suite.Testcases).Select(testcase => new object[] { testcase });

        private static readonly IReadOnlyDictionary<string, string> KnownCompiledGaps =
            new Dictionary<string, string>(StringComparer.Ordinal);

        [Fact]
        public void Suites_AreParserSerializerKindWithTwoCasesEach()
        {
            Assert.Equal(2, Suites.Length);
            foreach (Plc4xTestsuite suite in Suites)
            {
                Assert.Equal(Plc4xTestsuiteKind.ParserSerializer, suite.Kind);
                Assert.Equal("modbus", suite.ProtocolName);
                Assert.Equal(ExpectedCasesPerSuite, suite.Testcases.Count);
                Assert.All(suite.Testcases, testcase => Assert.Equal(RootType, testcase.RootType));
            }

            Assert.Equal("MODBUS_ASCII", DriverTypeOf(AsciiSuite));
            Assert.Equal("MODBUS_RTU", DriverTypeOf(RtuSuite));
            Assert.Equal(ExpectedCasesPerSuite * 2, Testcases.Count());
        }

        [Theory]
        [MemberData(nameof(Testcases))]
        public void Decode_MatchesPlc4xExpectedTree(Plc4xTestcase testcase)
        {
            Dictionary<string, object?>? decoded = DecodeCompiled(testcase);

            Plc4xTestsuiteComparer.AssertDecode(
                testcase, Plc4xValueTree.FromTestcase(testcase), decoded, CompareOptions);
        }

        [Theory]
        [MemberData(nameof(Testcases))]
        public void Encode_MatchesPlc4xRawBytes(Plc4xTestcase testcase)
        {
            Dictionary<string, object> values =
                Plc4xTestsuiteComparer.ToValues(Plc4xValueTree.FromTestcase(testcase));
            Plc4xTestsuiteComparer.ReconcileFlattenedArrays(values, DecodeCompiled(testcase));

            byte[]? encoded = ModbusCompiledChannel.Codec.Encode(
                values,
                testcase.ToEngineParameters(),
                ModbusCompiledChannel.StaticCallHandler,
                ByteOrderOf(testcase));

            Plc4xTestsuiteComparer.AssertEncode(testcase, encoded);
        }

        /// <summary>
        ///     仲裁锁：4 例里引擎与编译式的解码结果逐例完全一致（零分歧）。
        /// </summary>
        /// <remarks>
        ///     这是「拿引擎当仲裁」结论的守卫 —— 任何新的引擎/编译式分歧都会点名到字段路径，
        ///     不会被比对白名单悄悄吸收。校验和字段（RTU <c>crc</c> uint 16 / ASCII <c>crc</c> uint 8）
        ///     两侧同走 <c>STATIC_CALL</c> 处理器，故分歧会直接落在 <c>crc</c> 路径上。
        /// </remarks>
        [Fact]
        public void EngineAndCompiledChannels_AgreeOnEveryCase()
        {
            List<string> unexpected = [];

            foreach (Plc4xTestcase testcase in Suites.SelectMany(suite => suite.Testcases))
            {
                if (KnownCompiledGaps.ContainsKey(testcase.Name))
                {
                    continue;
                }

                Dictionary<string, object?> engineDecoded = DecodeEngine(testcase);
                Dictionary<string, object?>? compiled = DecodeCompiled(testcase);
                Plc4xCompareResult difference = Plc4xTestsuiteComparer.CompareTrees(
                    engineDecoded, compiled, RootType);

                if (difference.Success)
                {
                    continue;
                }

                unexpected.Add(testcase.Name + ": " + string.Join(
                    "; ", difference.Mismatches.Select(m => m.Path + " (" + m.Detail + ")")));
            }

            Assert.True(
                unexpected.Count == 0,
                "engine and compiled channels diverged:\n" + string.Join("\n", unexpected));
        }

        /// <summary>
        ///     known-gap 锁：登记在 <see cref="KnownCompiledGaps" /> 的例，缺陷**仍未修** ⇒ 引擎与编译式
        ///     依旧不一致（本断言通过）；缺陷修好 ⇒ 两侧一致 ⇒ 本断言转红，提示把该例移出缺口表。
        /// </summary>
        /// <remarks>
        ///     没有登记项时本测试直接通过（4 例零分歧），存在分号意义的变更时才有约束力。
        /// </remarks>
        [Fact]
        public void CompiledChannelKnownGapLock()
        {
            List<string> repaired = [];

            foreach (string caseName in KnownCompiledGaps.Keys)
            {
                Plc4xTestcase testcase = Suites.SelectMany(suite => suite.Testcases)
                    .Single(candidate => string.Equals(candidate.Name, caseName, StringComparison.Ordinal));

                Plc4xCompareResult difference = Plc4xTestsuiteComparer.CompareTrees(
                    DecodeEngine(testcase), DecodeCompiled(testcase), RootType);

                if (difference.Success)
                {
                    repaired.Add(caseName + " (" + KnownCompiledGaps[caseName] + ")");
                }
            }

            Assert.True(
                repaired.Count == 0,
                "compiled-channel gap(s) no longer reproduce — move them back into the normal comparison:\n"
                + string.Join("\n", repaired));
        }

        private static string DriverTypeOf(Plc4xTestsuite suite) =>
            suite.Testcases.Select(testcase => testcase.ToEngineParameters()["driverType"])
                .OfType<string>()
                .Distinct(StringComparer.Ordinal)
                .Single();

        private static Plc4xTestsuite SuiteOf(Plc4xTestcase testcase) =>
            Suites.Single(suite => string.Equals(suite.SourcePath, testcase.SourcePath, StringComparison.Ordinal));

        private static Transport.MSpec.Runtime.ByteOrder ByteOrderOf(Plc4xTestcase testcase) =>
            Plc4xByteOrders.ToEngine(SuiteOf(testcase).ByteOrder);

        private static Dictionary<string, object?>? DecodeCompiled(Plc4xTestcase testcase) =>
            ModbusCompiledChannel.Codec.Decode(
                testcase.Raw!,
                testcase.ToEngineParameters(),
                ModbusCompiledChannel.StaticCallHandler,
                ByteOrderOf(testcase));

        private static Dictionary<string, object?> DecodeEngine(Plc4xTestcase testcase) =>
            ModbusCompiledChannel.Codec.Decode(
                testcase.Raw!,
                testcase.ToEngineParameters(),
                ModbusCompiledChannel.StaticCallHandler,
                ByteOrderOf(testcase))
            ?? throw new InvalidOperationException(
                "compiled decode returned null for '" + testcase.Name + "'");

        /// <summary>
        ///     仲裁守卫自检：把引擎树里的一处值扰动后，<see cref="Plc4xTestsuiteComparer.CompareTrees" />
        ///     必须点名到该字段路径 —— 证明 <see cref="EngineAndCompiledChannels_AgreeOnEveryCase" />
        ///     不是空跑（否则「两侧一致」可能只是比较器什么都没看）。
        /// </summary>
        [Fact]
        public void ArbitrationGuard_DetectsPerturbedTree()
        {
            Plc4xTestcase testcase = RtuSuite.Testcases[0];
            Dictionary<string, object?> engineDecoded = DecodeEngine(testcase);
            Dictionary<string, object?> perturbed = new(StringComparer.Ordinal);
            foreach (KeyValuePair<string, object?> entry in engineDecoded)
            {
                perturbed[entry.Key] = string.Equals(entry.Key, "crc", StringComparison.Ordinal)
                    ? Convert.ToUInt16(0, System.Globalization.CultureInfo.InvariantCulture)
                    : entry.Value;
            }

            Plc4xCompareResult difference = Plc4xTestsuiteComparer.CompareTrees(engineDecoded, perturbed, RootType);

            Assert.False(difference.Success, "a perturbed crc must be reported as a divergence");
            Assert.Contains(difference.Mismatches, mismatch =>
                string.Equals(mismatch.Path, RootType + ".crc", StringComparison.Ordinal));
        }
    }
}
