using System;
using System.Collections.Generic;
using Transport.MSpec.Compiled;

namespace Transport.Modbus.Codec
{
    internal static class ModbusCompiledChannel
    {
        internal const string AduRootTypeName = "ModbusADU";

        internal const string PduTypeName = "ModbusPDU";

        internal const string TcpAduCaseName = "ModbusTcpADU";

        private static readonly Lazy<MSpecCompiledCodecDescriptor> _codec = new(ResolveCodec);
        private static readonly Lazy<Func<string, object?[], object?>> _staticCallHandler = new(CreateStaticCallHandler);

        internal static MSpecCompiledCodecDescriptor Codec => _codec.Value;

        internal static Func<string, object?[], object?> StaticCallHandler => _staticCallHandler.Value;

        internal static Dictionary<string, object?> DecodeAdu(byte[] frame, string driverType) =>
            Codec.Decode(frame, Parameters(driverType, false), StaticCallHandler)
            ?? throw new NotSupportedException(
                "the compiled modbus codec does not cover ADU decoding for driverType '" + driverType + "'");

        internal static byte[] EncodeAdu(Dictionary<string, object> values, string driverType) =>
            Codec.Encode(values, Parameters(driverType, true), StaticCallHandler)
            ?? throw new NotSupportedException(
                "the compiled modbus codec does not cover ADU encoding for driverType '" + driverType + "'");

        internal static byte[] EncodeRequestAdu(Dictionary<string, object> values, string driverType) =>
            Codec.Encode(values, Parameters(driverType, false), StaticCallHandler)
            ?? throw new NotSupportedException(
                "the compiled modbus codec does not cover ADU request encoding for driverType '" + driverType + "'");

        internal static Dictionary<string, object?> DecodeResponseAdu(byte[] frame, string driverType) =>
            Codec.Decode(frame, Parameters(driverType, true), StaticCallHandler)
            ?? throw new NotSupportedException(
                "the compiled modbus codec does not cover ADU response decoding for driverType '" + driverType + "'");
        internal static Dictionary<string, object?> DecodePdu(byte[] pdu) =>
            Codec.DecodeType(PduTypeName, pdu, Parameters(null, false), StaticCallHandler)
            ?? throw new NotSupportedException("the compiled modbus codec does not cover PDU decoding");

        internal static byte[] EncodePdu(Dictionary<string, object> values) =>
            Codec.EncodeType(PduTypeName, values, Parameters(null, true), StaticCallHandler)
            ?? throw new NotSupportedException("the compiled modbus codec does not cover PDU encoding");

        private static Dictionary<string, object> Parameters(string? driverType, bool response)
        {
            Dictionary<string, object> parameters = new()
            {
                ["response"] = response
            };

            if (driverType is not null)
            {
                parameters["driverType"] = driverType;
            }

            return parameters;
        }

        private static MSpecCompiledCodecDescriptor ResolveCodec()
        {
            if (MSpecCompiledCodecs.TryGetCodec(AduRootTypeName, out MSpecCompiledCodecDescriptor codec))
            {
                return codec;
            }

            throw new NotSupportedException(
                "the compiled modbus codec ('" + AduRootTypeName + "') is not registered: "
                + "this project must reference Transport.MSpec.CodeGen as an analyzer with the "
                + "MSpecCompiledCodec property set (falling back to the runtime engine is not an option)");
        }

        private static Func<string, object?[], object?> CreateStaticCallHandler()
        {
            Func<string, object?[], object?> handler = ModbusStaticHelper.CreateHandler(out Action<MSpecCompiledTypeEncoder?> bindEncoder);
            bindEncoder(Codec.EncodeType);
            return handler;
        }
    }
}
