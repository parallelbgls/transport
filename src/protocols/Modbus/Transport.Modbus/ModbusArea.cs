namespace Transport.Modbus
{

    internal static class ModbusArea
    {
        internal const string Coil = "0X";

        internal const string DiscreteInput = "1X";

        internal const string InputRegister = "3X";

        internal const string HoldingRegister = "4X";

        internal static string Normalize(string? area)
        {
            string normalized = (area ?? string.Empty).Trim().ToUpperInvariant();

            if (normalized is Coil or DiscreteInput or InputRegister or HoldingRegister)
            {
                return normalized;
            }

            throw new TransportException(ErrorCode.InvalidParameter,
                $"Unsupported Modbus area '{area}'. Supported areas: {Coil} (coils), {DiscreteInput} (discrete inputs), " +
                $"{InputRegister} (input registers), {HoldingRegister} (holding registers). Aliases are not accepted.");
        }

        internal static bool IsRegister(string? area)
        {
            string normalized = Normalize(area);
            return normalized is InputRegister or HoldingRegister;
        }

        internal static bool IsBitArea(string? area)
        {
            string normalized = Normalize(area);
            return normalized is Coil or DiscreteInput;
        }

        internal static bool IsWritable(string? area)
        {
            string normalized = Normalize(area);
            return normalized is Coil or HoldingRegister;
        }

        internal static byte ReadFunctionCode(string? area)
        {
            return Normalize(area) switch
            {
                Coil => 0x01,
                DiscreteInput => 0x02,
                InputRegister => 0x04,
                HoldingRegister => 0x03,
                _ => throw new TransportException(ErrorCode.InvalidParameter,
                    $"Unsupported Modbus area '{area}'.")
            };
        }
    }
}
