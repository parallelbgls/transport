using System;

namespace Transport.Modbus.Codec
{
    internal static class ModbusAsciiHexFraming
    {
        internal const byte StartMarker = 0x3A;

        internal const byte Cr = 0x0D;

        internal const byte Lf = 0x0A;

        internal static byte[] Encode(ReadOnlySpan<byte> binaryAdu)
        {
            byte[] result = new byte[1 + binaryAdu.Length * 2 + 2];
            result[0] = StartMarker;
            int pos = 1;
            for (int i = 0; i < binaryAdu.Length; i++)
            {
                byte value = binaryAdu[i];
                result[pos++] = ToHexChar((byte)(value >> 4));
                result[pos++] = ToHexChar((byte)(value & 0x0F));
            }

            result[result.Length - 2] = Cr;
            result[result.Length - 1] = Lf;
            return result;
        }

        internal static bool TryDecode(ReadOnlySpan<byte> asciiFrame, out byte[]? binaryAdu)
        {
            binaryAdu = null;
            if (asciiFrame.Length < 4)
            {
                return false;
            }

            int hexLength = asciiFrame.Length - 3;
            if (hexLength % 2 != 0)
            {
                return false;
            }

            byte[] decoded = new byte[hexLength / 2];
            for (int i = 0; i < decoded.Length; i++)
            {
                int hi = FromHexChar(asciiFrame[1 + i * 2]);
                int lo = FromHexChar(asciiFrame[1 + i * 2 + 1]);
                if (hi < 0 || lo < 0)
                {
                    return false;
                }

                decoded[i] = (byte)((hi << 4) | lo);
            }

            binaryAdu = decoded;
            return true;
        }

        private static byte ToHexChar(byte nibble)
        {
            return (byte)(nibble < 10 ? '0' + nibble : 'A' + (nibble - 10));
        }

        private static int FromHexChar(byte value)
        {
            if (value >= (byte)'0' && value <= (byte)'9')
            {
                return value - (byte)'0';
            }

            if (value >= (byte)'A' && value <= (byte)'F')
            {
                return value - (byte)'A' + 10;
            }

            if (value >= (byte)'a' && value <= (byte)'f')
            {
                return value - (byte)'a' + 10;
            }

            return -1;
        }
    }
}
