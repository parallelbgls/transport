using System;
using System.Collections.Generic;
using System.Linq;
using Transport.Modbus;
using Transport.MSpec.Runtime;
using Transport.MSpec.Server;

namespace Transport.Modbus.Server
{
    internal static class ModbusCompositeEffects
    {
        internal const string WriteSingleCoilEffect = "modbus-write-single-coil";

        internal const string WriteSingleRegisterEffect = "modbus-write-single-register";

        internal const string ReadExceptionStatusEffect = "modbus-read-exception-status";

        internal const string DiagnosticsEffect = "modbus-diagnostics";

        internal const string GetCommEventCounterEffect = "modbus-get-comm-event-counter";

        internal const string GetCommEventLogEffect = "modbus-get-comm-event-log";

        internal const string ReportServerIdEffect = "modbus-report-server-id";

        internal const string ReadFileRecordEffect = "modbus-read-file-record";

        internal const string WriteFileRecordEffect = "modbus-write-file-record";

        internal const string MaskWriteRegisterEffect = "modbus-mask-write-register";

        internal const string ReadWriteMultipleRegistersEffect = "modbus-read-write-multiple-registers";

        internal const string ReadFifoQueueEffect = "modbus-read-fifo-queue";

        internal const string ReadDeviceIdentificationEffect = "modbus-read-device-identification";

        private const long CoilOnLevel = 0xFF00;

        private const long MaxDiagnosticSubFunction = 0x0014;

        private const byte RunningIndicator = 0xFF;

        internal static MSpecServerCustomEffects Build(IModbusDataStore store) =>
            MSpecServerCustomEffects.Empty
                .Add(WriteSingleCoilEffect, (_, tree) =>
                {
                    int address = ReadAddress(tree, "pdu.address");
                    store.WriteCoil(address, ReadInteger(tree, "pdu.value") == CoilOnLevel);
                    return null;
                })
                .Add(WriteSingleRegisterEffect, (_, tree) =>
                {
                    int address = ReadAddress(tree, "pdu.address");
                    store.WriteHoldingRegister(address, (ushort)ReadInteger(tree, "pdu.value"));
                    return null;
                })
                .Add(ReadExceptionStatusEffect, (_, _) => (int)store.ReadExceptionStatus())
                .Add(DiagnosticsEffect, (_, tree) =>
                {
                    long subFunction = ReadInteger(tree, "pdu.subFunction");
                    if (subFunction > MaxDiagnosticSubFunction)
                    {
                        throw new MSpecServerRangeViolationException(
                            "诊断子功能 0x" + subFunction.ToString("X4", System.Globalization.CultureInfo.InvariantCulture)
                            + " 超出支持范围（≤ 0x0014）。",
                            MSpecServerErrorKeys.UnknownCommand);
                    }

                    ushort result = store.ExecuteDiagnostic(
                        (ushort)subFunction,
                        (ushort)ReadInteger(tree, "pdu.data"));
                    return (int)result;
                })
                .Add(GetCommEventCounterEffect, (_, _) => new Dictionary<string, object?>
                {
                    ["status"] = (int)store.GetCommEventStatus(),
                    ["eventCount"] = (int)store.GetCommEventCount()
                })
                .Add(GetCommEventLogEffect, (_, _) => new Dictionary<string, object?>
                {
                    ["status"] = (int)store.GetCommEventLogStatus(),
                    ["eventCount"] = (int)store.GetCommEventLogEventCount(),
                    ["messageCount"] = (int)store.GetCommEventLogMessageCount(),
                    ["events"] = store.GetCommEventLogEvents()
                })
                .Add(ReportServerIdEffect, (_, _) =>
                {
                    byte[] value = [.. store.GetSlaveIdData(), RunningIndicator];
                    return value;
                })
                .Add(ReadFileRecordEffect, (_, tree) =>
                {
                    List<Dictionary<string, object?>> items = ToDictList(ReadValue(tree, "pdu.items"));
                    if (items.Count == 0 || ReadInteger(tree, "pdu.byteCount") != items.Count * 7)
                    {
                        throw new MSpecServerRangeViolationException(
                            "文件记录请求的 byteCount 与记录项数不符（项数 " + items.Count + "）。",
                            MSpecServerErrorKeys.BadValue);
                    }

                    List<object> responseItems = [];
                    foreach (Dictionary<string, object?> item in items)
                    {
                        int referenceType = (int)ReadInteger(item, "referenceType");
                        ushort fileNumber = (ushort)ReadInteger(item, "fileNumber");
                        ushort recordNumber = (ushort)ReadInteger(item, "recordNumber");
                        ushort recordLength = (ushort)ReadInteger(item, "recordLength");

                        byte[]? recordData = store.ReadFileRecord(fileNumber, recordNumber, recordLength);
                        if (recordData is null)
                        {
                            throw new MSpecServerRangeViolationException(
                                "文件 " + fileNumber + " 的记录 " + recordNumber + " 不存在。",
                                MSpecServerErrorKeys.BadAddress);
                        }

                        responseItems.Add(new Dictionary<string, object?>
                        {
                            ["referenceType"] = referenceType,
                            ["data"] = recordData
                        });
                    }

                    return responseItems;
                })
                .Add(WriteFileRecordEffect, (_, tree) =>
                {
                    List<Dictionary<string, object?>> items = ToDictList(ReadValue(tree, "pdu.items"));
                    if (items.Count == 0)
                    {
                        throw new MSpecServerRangeViolationException(
                            "写文件记录请求没有记录项。",
                            MSpecServerErrorKeys.BadValue);
                    }

                    List<object> responseItems = [];
                    foreach (Dictionary<string, object?> item in items)
                    {
                        int referenceType = (int)ReadInteger(item, "referenceType");
                        ushort fileNumber = (ushort)ReadInteger(item, "fileNumber");
                        ushort recordNumber = (ushort)ReadInteger(item, "recordNumber");
                        byte[] recordData = ToByteArray(item.GetValueOrDefault("recordData"));

                        if (!store.WriteFileRecord(fileNumber, recordNumber, recordData))
                        {
                            throw new MSpecServerRangeViolationException(
                                "文件 " + fileNumber + " 的记录 " + recordNumber + " 写不进去。",
                                MSpecServerErrorKeys.BadAddress);
                        }

                        responseItems.Add(new Dictionary<string, object?>
                        {
                            ["referenceType"] = referenceType,
                            ["fileNumber"] = (int)fileNumber,
                            ["recordNumber"] = (int)recordNumber,
                            ["recordData"] = recordData
                        });
                    }

                    return responseItems;
                })
                .Add(MaskWriteRegisterEffect, (_, tree) =>
                {
                    int address = ReadAddress(tree, "pdu.referenceAddress");
                    ushort andMask = (ushort)ReadInteger(tree, "pdu.andMask");
                    ushort orMask = (ushort)ReadInteger(tree, "pdu.orMask");
                    ushort currentValue = store.ReadHoldingRegisterForMask(address);
                    ushort newValue = (ushort)((currentValue & andMask) | (orMask & ~andMask));
                    store.WriteHoldingRegister(address, newValue);
                    return null;
                })
                .Add(ReadWriteMultipleRegistersEffect, (_, tree) =>
                {
                    long readQuantity = ReadInteger(tree, "pdu.readQuantity");
                    long writeQuantity = ReadInteger(tree, "pdu.writeQuantity");
                    long declaredByteCount = ReadInteger(tree, "pdu.byteCount");
                    if (readQuantity < 1 || readQuantity > ModbusProtocolLimits.MaxRegisterReadQuantity)
                    {
                        throw new MSpecServerRangeViolationException(
                            "读数量 " + readQuantity + " 超出 [1, " + ModbusProtocolLimits.MaxRegisterReadQuantity + "]。",
                            MSpecServerErrorKeys.BadValue);
                    }

                    if (writeQuantity < 1 || writeQuantity > 121)
                    {
                        throw new MSpecServerRangeViolationException(
                            "写数量 " + writeQuantity + " 超出 [1, 121]。",
                            MSpecServerErrorKeys.BadValue);
                    }

                    if (declaredByteCount != writeQuantity * 2)
                    {
                        throw new MSpecServerRangeViolationException(
                            "byteCount " + declaredByteCount + " 与写数量 " + writeQuantity + " 不符。",
                            MSpecServerErrorKeys.BadValue);
                    }

                    byte[] data = ToByteArray(ReadValue(tree, "pdu.value"));
                    if (data.Length < declaredByteCount)
                    {
                        throw new MSpecServerRangeViolationException(
                            "值区只有 " + data.Length + " 字节，按 byteCount 需要 " + declaredByteCount + "。",
                            MSpecServerErrorKeys.BadValue);
                    }

                    int writeStartAddress = ReadAddress(tree, "pdu.writeStartingAddress");
                    int readStartAddress = ReadAddress(tree, "pdu.readStartingAddress");
                    store.WriteHoldingRegisters(writeStartAddress, BytesToRegisters(data));
                    ushort[] readValues = store.ReadHoldingRegisters(readStartAddress, (int)readQuantity);
                    return RegistersToBytes(readValues);
                })
                .Add(ReadFifoQueueEffect, (_, tree) =>
                {
                    int fifoAddress = ReadAddress(tree, "pdu.fifoPointerAddress");
                    return store.ReadFifo(fifoAddress);
                })
                .Add(ReadDeviceIdentificationEffect, (_, tree) =>
                {
                    string levelName = ReadText(tree, "pdu.level");
                    ModbusDeviceInformationLevel level = levelName switch
                    {
                        "BASIC" => ModbusDeviceInformationLevel.Basic,
                        "REGULAR" => ModbusDeviceInformationLevel.Regular,
                        "EXTENDED" => ModbusDeviceInformationLevel.Extended,
                        "INDIVIDUAL" => ModbusDeviceInformationLevel.Individual,
                        _ => throw new MSpecServerRangeViolationException(
                            "设备标识级别 '" + levelName + "' 不是已知成员。",
                            MSpecServerErrorKeys.BadValue)
                    };

                    byte objectId = (byte)ReadInteger(tree, "pdu.objectId");
                    IReadOnlyList<ModbusDeviceIdentificationObject> objects = store.ReadDeviceIdentification(level, objectId);

                    List<object> objectDicts = [];
                    foreach (ModbusDeviceIdentificationObject obj in objects)
                    {
                        objectDicts.Add(new Dictionary<string, object?>
                        {
                            ["objectId"] = (int)obj.ObjectId,
                            ["data"] = obj.Data
                        });
                    }

                    return new Dictionary<string, object?>
                    {
                        ["conformityLevel"] = "BASIC_STREAM_ONLY",
                        ["moreFollows"] = "NO_MORE_OBJECTS_AVAILABLE",
                        ["objects"] = objectDicts
                    };
                });

        private static object? ReadValue(IReadOnlyDictionary<string, object?> tree, string pathText)
        {
            MSpecServerPath path = MSpecServerPath.Parse(pathText);
            if (!MSpecServerPath.TryResolveValue(tree, path, out object? value, out string? error))
            {
                throw new InvalidOperationException("请求树里取不到 '" + pathText + "'：" + (error ?? "值为 null"));
            }

            return value;
        }

        private static long ReadInteger(IReadOnlyDictionary<string, object?> tree, string pathText)
        {
            MSpecServerPath path = MSpecServerPath.Parse(pathText);
            if (!MSpecServerPath.TryResolveValue(tree, path, out object? value, out string? error) || value is null)
            {
                throw new InvalidOperationException("请求树里取不到 '" + pathText + "'：" + (error ?? "值为 null"));
            }

            return MSpecExpressionEvaluator.ToLong(value);
        }

        private static string ReadText(IReadOnlyDictionary<string, object?> tree, string pathText)
        {
            MSpecServerPath path = MSpecServerPath.Parse(pathText);
            if (!MSpecServerPath.TryResolveValue(tree, path, out object? value, out string? error) || value is null)
            {
                throw new InvalidOperationException("请求树里取不到 '" + pathText + "'：" + (error ?? "值为 null"));
            }

            return MSpecServerPath.NormalizeValue(value) ?? string.Empty;
        }

        private static int ReadAddress(IReadOnlyDictionary<string, object?> tree, string pathText)
        {
            long address = ReadInteger(tree, pathText);
            if (address < 0 || address > ushort.MaxValue)
            {
                throw new MSpecServerRangeViolationException(
                    "'" + pathText + "' = " + address + " 超出 Modbus 的 16 位地址域。",
                    MSpecServerErrorKeys.BadAddress);
            }

            return (int)address;
        }

        private static byte[] ToByteArray(object? value)
        {
            return value switch
            {
                byte[] bytes => bytes,
                List<object?> list => list.Select(item => (byte)MSpecExpressionEvaluator.ToLong(item)).ToArray(),
                _ => []
            };
        }

        private static List<Dictionary<string, object?>> ToDictList(object? value)
        {
            List<Dictionary<string, object?>> result = [];
            if (value is List<object?> list)
            {
                foreach (object? item in list)
                {
                    if (item is Dictionary<string, object?> dict)
                    {
                        result.Add(dict);
                    }
                }
            }

            return result;
        }

        private static byte[] RegistersToBytes(ushort[] registers)
        {
            byte[] bytes = new byte[registers.Length * 2]; // 非报文拼装：寄存器 → 大端字节串（值转换）
            for (int i = 0; i < registers.Length; i++)
            {
                bytes[i * 2] = (byte)(registers[i] >> 8);
                bytes[i * 2 + 1] = (byte)(registers[i] & 0xFF);
            }

            return bytes;
        }

        private static ushort[] BytesToRegisters(byte[] data)
        {
            int count = data.Length / 2;
            ushort[] registers = new ushort[count];
            for (int i = 0; i < count; i++)
            {
                registers[i] = (ushort)((data[i * 2] << 8) | data[i * 2 + 1]);
            }

            return registers;
        }
    }
}
