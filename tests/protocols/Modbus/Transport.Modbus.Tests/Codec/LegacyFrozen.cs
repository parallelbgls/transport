using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Transport.MSpec.Runtime;
using Transport.MSpec.TestHelpers;


namespace Transport.Modbus.Tests.Codec
{
    internal static class LegacyFrozen
    {
        /// <summary>
        ///     把字段字典压成确定性文本：路径排序、键排序、逐值带 CLR 类型名。
        /// </summary>
        /// <remarks>
        ///     类型名必须进文本：引擎与编译式通道的值类型要是漂了（<c>byte</c> 变 <c>long</c>），
        ///     协议层虽然大多能容忍，但那已经是语义差异，历史锁必须拦住。
        /// </remarks>
        /// <summary>
        ///     行尾归一（CRLF 归 LF）。冻结副本是历史采集件（含 CRLF），dump 侧只产 LF；
        ///     行尾不是协议语义，字节级断言仍锁在十六进制上，这里只把换行差异抹平。
        /// </summary>
        public static string Normalize(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal);

        public static string Dump(Dictionary<string, object?> root)
        {
            StringBuilder sb = new StringBuilder();
            DumpDict(root, "$", sb);
            return sb.ToString().TrimEnd('\r', '\n');
        }

        private static void DumpDict(Dictionary<string, object?> dict, string path, StringBuilder sb)
        {
            List<string> keys = new List<string>(dict.Keys);
            keys.Sort(StringComparer.Ordinal);
            foreach (string key in keys)
            {
                DumpValue(dict[key], path + "." + key, sb);
            }
        }

        private static void DumpValue(object? value, string path, StringBuilder sb)
        {
            switch (value)
            {
                case null:
                    sb.Append(path).Append(" = <null>\n");
                    return;

                case Dictionary<string, object?> nested:
                    DumpDict(nested, path, sb);
                    return;

                case byte[] bytes:
                    sb.Append(path).Append(" = ").Append(Convert.ToHexString(bytes)).Append(" (byte[])\n");
                    return;

                case IList list:
                {
                    sb.Append(path).Append(".Count = ")
                      .Append(list.Count.ToString(CultureInfo.InvariantCulture))
                      .Append(" (Int32)\n");
                    for (int i = 0; i < list.Count; i++)
                    {
                        DumpValue(list[i], path + "[" + i.ToString(CultureInfo.InvariantCulture) + "]", sb);
                    }

                    return;
                }

                default:
                    sb.Append(path).Append(" = ").Append(FormatScalar(value))
                      .Append(" (").Append(value.GetType().Name).Append(")\n");
                    return;
            }
        }

        private static string FormatScalar(object value) => value switch
        {
            bool b => b ? "true" : "false",
            string s => "\"" + s + "\"",
            IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString() ?? "<null>"
        };

        /// <summary>引擎语料探针的三态归一口径（与 <see cref="FrameFraming" /> 同值域）。</summary>
        public static int MeasureEngineProbe(CompiledProbe probe, byte[] frame, int available)
        {
            int effective = Math.Min(available, frame.Length);
            CompiledProbeOutcome outcome = probe.TryMeasure(frame.AsSpan(0, effective), effective, null, out long length);
            return outcome switch
            {
                CompiledProbeOutcome.Resolved => length > 0 && length <= int.MaxValue ? (int)length : FrameFraming.Desynchronized,
                CompiledProbeOutcome.NeedMoreData => FrameFraming.NeedMoreData,
                _ => FrameFraming.Desynchronized
            };
        }
    }
}
