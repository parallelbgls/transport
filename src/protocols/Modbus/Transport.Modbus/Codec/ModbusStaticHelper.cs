using System;
using System.Collections.Generic;
using System.Linq;
using Transport.MSpec.Compiled;
using Transport.MSpec.Runtime;

namespace Transport.Modbus.Codec
{
    internal static class ModbusStaticHelper
    {
        /// <summary>
        /// Create a STATIC_CALL handler plus the binding action that hands it the **compiled**
        /// sub-type encoder.
        /// </summary>
        /// <remarks>
        ///     4c 收口：校验和处理器原先回调运行期引擎（<c>engine.EncodeToBytes("ModbusPDU", …)</c>）
        ///     才能把 PDU 序列化成字节 —— 那是 Modbus 家族内最后一处运行期引擎求值。现在改用生成代码
        ///     自带的 <c>EncodeType</c> 通道（<see cref="MSpecCompiledTypeEncoder" />），处理器不需要引擎。
        ///     <para>
        ///         绑定必须在 codec 构造体内完成（<c>bindEncoder(CompiledCodec?.EncodeType)</c>）：
        ///         处理器在 <c>base(...)</c> 实参里就创建了，那时 <c>this</c> 还不存在，拿不到 descriptor。
        ///         未绑定时算校验**立刻显式失败**，不回落引擎（回落会把两套语义的差异藏起来）。
        ///     </para>
        /// </remarks>
        public static Func<string, object?[], object?> CreateHandler(out Action<MSpecCompiledTypeEncoder?> bindEncoder)
        {
            MSpecCompiledTypeEncoder? encodeType = null;
            bindEncoder = (e) => encodeType = e;

            return (name, args) =>
            {
                return name switch
                {
                    "rtuCrcCheck" => ComputeRtuCrc(encodeType, args),
                    "asciiLrcCheck" => ComputeAsciiLrc(encodeType, args),
                    "modbusAsciiFrameEnd" => IsAsciiFrameEnd(args),
                    "modbusRtuDeviceIdFrameEnd" => IsRtuDeviceIdFrameEnd(args),
                    _ => throw new NotSupportedException($"STATIC_CALL '{name}' not supported")
                };
            };
        }

        /// <summary>
        ///     编译式成帧通道的终止谓词处理器（span 版，零分配）—— 与
        ///     <see cref="CreatePredicateHandler" /> 覆盖**同一套**判定语义，只是不经过
        ///     <see cref="ParseContext" />（那是运行期引擎的每帧分配对象）。
        /// </summary>
        /// <remarks>
        ///     生成代码按 <c>(name, buffer, position, typeStart, arguments)</c> 调用；<c>buffer</c> 的长度
        ///     严格等于 <c>availableBytes</c>（池化缓冲的脏尾不进判定域）。
        /// </remarks>
        public static MSpecCompiledTerminator CreateCompiledTerminator()
        {
            return (name, buffer, position, typeStart, arguments) => name switch
            {
                "modbusAsciiFrameEnd" => IsAsciiFrameEndSpan(buffer, position),
                "modbusRtuDeviceIdFrameEnd" => IsRtuDeviceIdFrameEndSpan(buffer, position, typeStart, arguments),
                _ => throw new NotSupportedException($"STATIC_CALL '{name}' has no compiled terminator")
            };
        }

        /// <summary>
        ///     布尔谓词的免装箱通道（<c>[array … terminated 'STATIC_CALL(…)']</c> 逐元素求值用）。
        /// </summary>
        /// <remarks>
        ///     <para>
        ///         与 <see cref="CreateHandler" /> 覆盖**同一份**判定代码（同两个私有方法），差别只在返回值：
        ///         这条通道返回 <see cref="bool?" />，省掉通用通道 <c>object?</c> 返回值的每元素装箱
        ///         （实测 21.8 B/元素，253B 分隔符帧的轮询形状约 0.8 MB）。
        ///     </para>
        ///     <para>未覆盖的名字返回 <c>null</c> ⇒ 调用方退回通用通道（语义不变，只是装箱）。</para>
        /// </remarks>
        public static Func<string, object?[], bool?> CreatePredicateHandler()
        {
            return (name, args) => name switch
            {
                "modbusAsciiFrameEnd" => IsAsciiFrameEnd(args),
                "modbusRtuDeviceIdFrameEnd" => IsRtuDeviceIdFrameEnd(args),
                _ => null
            };
        }

        private static bool IsAsciiFrameEnd(object?[] args)
        {
            if (args.Length < 1 || args[0] is not ParseContext context)
            {
                throw new ArgumentException(
                    "STATIC_CALL 'modbusAsciiFrameEnd' requires the readBuffer argument");
            }

            ReadOnlySpan<byte> buffer = context.Buffer.Span;
            int position = context.Position;
            return position + 1 < buffer.Length
                && buffer[position] == 0x0D
                && buffer[position + 1] == 0x0A;
        }

        private static bool IsRtuDeviceIdFrameEnd(object?[] args)
        {
            if (args.Length < 2 || args[0] is not ParseContext context)
            {
                throw new ArgumentException(
                    "STATIC_CALL 'modbusRtuDeviceIdFrameEnd' requires (readBuffer, numberOfObjects)");
            }

            const int ObjectTableOffset = 8;
            int objectCount = (int)MSpecExpressionEvaluator.ToLong(args[1]);
            ReadOnlySpan<byte> buffer = context.Buffer.Span;
            int offset = context.CurrentTypeStart + ObjectTableOffset;

            for (int i = 0; i < objectCount; i++)
            {
                if (offset + 2 > buffer.Length)
                {
                    return false;
                }

                offset += 2 + buffer[offset + 1];
                if (offset + 2 > ModbusRawFrame.MaxAduSize)
                {
                    throw new InvalidOperationException(
                        $"Modbus RTU FC2B object table declares {offset + 2} bytes, above the {ModbusRawFrame.MaxAduSize}-byte ADU cap");
                }
            }

            return context.Position == offset;
        }

        private static bool IsAsciiFrameEndSpan(ReadOnlySpan<byte> buffer, int position)
        {
            return position + 1 < buffer.Length
                && buffer[position] == 0x0D
                && buffer[position + 1] == 0x0A;
        }

        private static bool IsRtuDeviceIdFrameEndSpan(
            ReadOnlySpan<byte> buffer,
            int position,
            int typeStart,
            ReadOnlySpan<long> arguments)
        {
            if (arguments.Length < 1)
            {
                throw new ArgumentException(
                    "STATIC_CALL 'modbusRtuDeviceIdFrameEnd' requires (readBuffer, numberOfObjects)");
            }

            const int ObjectTableOffset = 8;
            int objectCount = (int)arguments[0];
            int offset = typeStart + ObjectTableOffset;

            for (int i = 0; i < objectCount; i++)
            {
                if (offset + 2 > buffer.Length)
                {
                    return false;
                }

                offset += 2 + buffer[offset + 1];
                if (offset + 2 > ModbusRawFrame.MaxAduSize)
                {
                    throw new InvalidOperationException(
                        $"Modbus RTU FC2B object table declares {offset + 2} bytes, above the {ModbusRawFrame.MaxAduSize}-byte ADU cap");
                }
            }

            return position == offset;
        }

        private static ushort ComputeRtuCrc(MSpecCompiledTypeEncoder? encodeType, object?[] args)
        {
            byte address = (byte)MSpecExpressionEvaluator.ToLong(args[0]);
            byte[] raw = SerializeAddressAndPdu(encodeType, address, args[1]);
            ushort canonical = Crc16Helper.Calculate(raw, 0, raw.Length);
            return (ushort)((canonical >> 8) | ((canonical & 0xFF) << 8));
        }

        private static byte ComputeAsciiLrc(MSpecCompiledTypeEncoder? encodeType, object?[] args)
        {
            byte address = (byte)MSpecExpressionEvaluator.ToLong(args[0]);
            byte[] raw = SerializeAddressAndPdu(encodeType, address, args[1]);
            byte lrc = 0;
            foreach (byte b in raw) lrc += b;
            return (byte)(-(sbyte)lrc);
        }

        private static byte[] SerializeAddressAndPdu(MSpecCompiledTypeEncoder? encodeType, byte address, object? pduValue)
        {
            if (encodeType is null)
            {
                throw new InvalidOperationException(
                    "Modbus RTU/ASCII checksum requires the compiled codec's EncodeType channel, but no compiled " +
                    "codec is registered for 'ModbusADU'. The 4c收口 removed the runtime-engine fallback on purpose: " +
                    "a silent fallback would hide semantic drift between the two paths.");
            }

            Dictionary<string, object> pduDict = NormalizeToEncodeDict(pduValue);
            Dictionary<string, object> pduParams = new Dictionary<string, object> { ["response"] = true };
            byte[]? pduBytes = encodeType("ModbusPDU", pduDict, pduParams, null);
            if (pduBytes is null)
            {
                throw new InvalidOperationException(
                    "the compiled codec does not cover type 'ModbusPDU' for this parameter combination");
            }

            byte[] raw = new byte[1 + pduBytes.Length];
            raw[0] = address;
            Array.Copy(pduBytes, 0, raw, 1, pduBytes.Length);
            return raw;
        }

        private static Dictionary<string, object> NormalizeToEncodeDict(object? value)
        {
            if (value is Dictionary<string, object?> dict)
            {
                Dictionary<string, object> copy = new Dictionary<string, object>();
                foreach (KeyValuePair<string, object?> kvp in dict)
                {
                    if (kvp.Value is not null)
                    {
                        copy[kvp.Key] = NormalizeValue(kvp.Value);
                    }
                }
                return copy;
            }

            throw new ArgumentException(
                $"STATIC_CALL checksum argument must be a decoded PDU dictionary, got {value?.GetType().Name ?? "null"}");
        }

        private static object NormalizeValue(object value)
        {
            return value switch
            {
                Dictionary<string, object?> nested => NormalizeToEncodeDict(nested),
                List<object?> list => NormalizeList(list),
                _ => value
            };
        }

        private static object NormalizeList(List<object?> list)
        {
            if (list.Count > 0 && list.All(e => e is byte or int or long))
            {
                byte[] bytes = new byte[list.Count];
                for (int i = 0; i < list.Count; i++)
                {
                    bytes[i] = (byte)MSpecExpressionEvaluator.ToLong(list[i]);
                }
                return bytes;
            }

            List<object> result = new List<object>();
            foreach (object? item in list)
            {
                if (item is not null)
                {
                    result.Add(NormalizeValue(item));
                }
            }
            return result;
        }
    }
}
