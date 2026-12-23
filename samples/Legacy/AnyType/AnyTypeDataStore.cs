using Transport.Modbus.Server;

namespace AnyType
{

    /// <summary>
    /// AnyType 专用 Modbus 数据存储器
    /// 预填充多种数据类型用于演示
    /// </summary>
    public class AnyTypeDataStore : DataStore
    {
        public AnyTypeDataStore()
        {
            InitializeMockData();
        }

        private void InitializeMockData()
        {
            SetInputRegisters(1, new ushort[] { 1234, 5678 });
            WriteHoldingRegisters(1, new ushort[] { 1234, 5678 });

            WriteHoldingRegisters(3, new ushort[] { unchecked((ushort)(short)-100), unchecked((ushort)(short)200) });

            uint uint32Val = 123456789;
            WriteHoldingRegisters(5, new ushort[] { (ushort)(uint32Val >> 16), (ushort)(uint32Val & 0xFFFF) });

            int int32Val = -987654;
            uint int32Bits = (uint)int32Val;
            WriteHoldingRegisters(7, new ushort[] { (ushort)(int32Bits >> 16), (ushort)(int32Bits & 0xFFFF) });

            float floatVal = 3.14159f;
            byte[] floatBytes = BitConverter.GetBytes(floatVal);
            if (BitConverter.IsLittleEndian)
            {
                Array.Reverse(floatBytes);
            }
            ushort floatHi = (ushort)((floatBytes[0] << 8) | floatBytes[1]);
            ushort floatLo = (ushort)((floatBytes[2] << 8) | floatBytes[3]);
            WriteHoldingRegisters(9, new ushort[] { floatHi, floatLo });

            WriteCoils(1, new bool[] { true, false });

            WriteHoldingRegisters(11, new ushort[] { 0xAB, 0xCD });
        }
    }
}
