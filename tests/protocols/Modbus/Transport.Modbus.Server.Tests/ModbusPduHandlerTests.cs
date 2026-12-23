namespace Transport.Modbus.Server.Tests
{

    /// <summary>
    ///     测试新增功能码的 PDU 处理器
    /// </summary>
    public class ModbusPduHandlerTests
    {
        private readonly DataStore _dataStore = new();
        private readonly ModbusPduHandler _handler;

        public ModbusPduHandlerTests()
        {
            _handler = new ModbusPduHandler(_dataStore);
        }


        [Fact]
        public void ReadExceptionStatus_ReturnsStatusByte()
        {
            byte[] request = new byte[] { 0x07 };

            byte[] response = _handler.HandlePdu(request);

            Assert.NotNull(response);
            Assert.Equal(2, response.Length);
            Assert.Equal(0x07, response[0]);
        }


        [Fact]
        public void Diagnostics_ReturnQueryData_EchoesData()
        {
            byte[] request = new byte[] { 0x08, 0x00, 0x00, 0x12, 0x34 };

            byte[] response = _handler.HandlePdu(request);

            Assert.NotNull(response);
            Assert.Equal(5, response.Length);
            Assert.Equal(0x08, response[0]);
            Assert.Equal(0x00, response[1]);
            Assert.Equal(0x00, response[2]);
            Assert.Equal(0x12, response[3]);
            Assert.Equal(0x34, response[4]);
        }

        [Fact]
        public void Diagnostics_InvalidSubFunction_ReturnsError()
        {
            byte[] request = new byte[] { 0x08, 0x00, 0xFF, 0x00, 0x00 };

            byte[] response = _handler.HandlePdu(request);

            Assert.NotNull(response);
            Assert.Equal(2, response.Length);
            Assert.Equal(0x88, response[0]);
            Assert.Equal(0x01, response[1]);
        }


        [Fact]
        public void GetCommEventCounter_ReturnsStatusAndCount()
        {
            byte[] request = new byte[] { 0x0B };

            byte[] response = _handler.HandlePdu(request);

            Assert.NotNull(response);
            Assert.Equal(5, response.Length);
            Assert.Equal(0x0B, response[0]);
        }


        [Fact]
        public void GetCommEventLog_ReturnsLogData()
        {
            byte[] request = new byte[] { 0x0C };

            byte[] response = _handler.HandlePdu(request);

            Assert.NotNull(response);
            Assert.True(response.Length >= 2);
            Assert.Equal(0x0C, response[0]);
            byte byteCount = response[1];
            Assert.Equal(response.Length - 2, byteCount);
        }


        [Fact]
        public void ReportSlaveId_ReturnsSlaveData()
        {
            byte[] request = new byte[] { 0x11 };

            byte[] response = _handler.HandlePdu(request);

            Assert.NotNull(response);
            Assert.True(response.Length >= 2);
            Assert.Equal(0x11, response[0]);
            byte byteCount = response[1];
            Assert.True(byteCount > 0);
        }


        [Fact]
        public void MaskWriteRegister_AppliesMaskCorrectly()
        {
            _dataStore.WriteHoldingRegister(10, 0x00FF);

            byte[] request = new byte[] { 0x16, 0x00, 0x0A, 0x00, 0xF0, 0x00, 0x0F };

            byte[] response = _handler.HandlePdu(request);

            Assert.NotNull(response);
            Assert.Equal(7, response.Length);
            Assert.Equal(0x16, response[0]);

            ushort[] values = _dataStore.ReadHoldingRegisters(10, 1);
            Assert.Equal((ushort)0x00FF, values[0]);
        }

        [Fact]
        public void MaskWriteRegister_ClearsBitsWithAndMask()
        {
            _dataStore.WriteHoldingRegister(5, 0xFFFF);

            byte[] request = new byte[] { 0x16, 0x00, 0x05, 0xFF, 0x00, 0x00, 0x00 };

            byte[] response = _handler.HandlePdu(request);

            Assert.NotNull(response);
            ushort[] values = _dataStore.ReadHoldingRegisters(5, 1);
            Assert.Equal((ushort)0xFF00, values[0]);
        }

        [Fact]
        public void MaskWriteRegister_SetsBitsWithOrMask()
        {
            _dataStore.WriteHoldingRegister(3, 0x0000);

            byte[] request = new byte[] { 0x16, 0x00, 0x03, 0x00, 0x00, 0x00, 0xFF };

            byte[] response = _handler.HandlePdu(request);

            Assert.NotNull(response);
            ushort[] values = _dataStore.ReadHoldingRegisters(3, 1);
            Assert.Equal((ushort)0x00FF, values[0]);
        }


        [Fact]
        public void ReadWriteMultipleRegisters_WritesThenReads()
        {
            _dataStore.WriteHoldingRegisters(0, [100, 200, 300]);

            byte[] request = new byte[]
            {
            0x17,
            0x00, 0x00,
            0x00, 0x03,
            0x00, 0x0A,
            0x00, 0x02,
            0x04,
            0x00, 0x0A,
            0x00, 0x14
            };

            byte[] response = _handler.HandlePdu(request);

            Assert.NotNull(response);
            Assert.Equal(0x17, response[0]);
            byte byteCount = response[1];
            Assert.Equal(6, byteCount);

            ushort[] writtenValues = _dataStore.ReadHoldingRegisters(10, 2);
            Assert.Equal((ushort)10, writtenValues[0]);
            Assert.Equal((ushort)20, writtenValues[1]);

            ushort reg0 = (ushort)((response[2] << 8) | response[3]);
            ushort reg1 = (ushort)((response[4] << 8) | response[5]);
            ushort reg2 = (ushort)((response[6] << 8) | response[7]);
            Assert.Equal((ushort)100, reg0);
            Assert.Equal((ushort)200, reg1);
            Assert.Equal((ushort)300, reg2);
        }

        [Fact]
        public void ReadWriteMultipleRegisters_InvalidReadQuantity_ReturnsError()
        {
            byte[] request = new byte[]
            {
            0x17,
            0x00, 0x00,
            0x00, 0x7E,
            0x00, 0x00,
            0x00, 0x01,
            0x02,
            0x00, 0x01
            };

            byte[] response = _handler.HandlePdu(request);

            Assert.Equal(0x97, response[0]);
            Assert.Equal(0x03, response[1]);
        }


        [Fact]
        public void ReadFifoQueue_ReturnsFifoData()
        {
            _dataStore.SetFifo(100, [111, 222, 333]);

            byte[] request = new byte[] { 0x18, 0x00, 0x64 };

            byte[] response = _handler.HandlePdu(request);

            Assert.NotNull(response);
            Assert.Equal(0x18, response[0]);

            ushort fifoByteCount = (ushort)((response[1] << 8) | response[2]);
            ushort fifoCount = (ushort)((response[3] << 8) | response[4]);

            Assert.Equal(3, fifoCount);
            Assert.Equal(8, fifoByteCount);

            ushort val0 = (ushort)((response[5] << 8) | response[6]);
            ushort val1 = (ushort)((response[7] << 8) | response[8]);
            ushort val2 = (ushort)((response[9] << 8) | response[10]);

            Assert.Equal((ushort)111, val0);
            Assert.Equal((ushort)222, val1);
            Assert.Equal((ushort)333, val2);
        }

        [Fact]
        public void ReadFifoQueue_EmptyFifo_ReturnsZeroCount()
        {
            byte[] request = new byte[] { 0x18, 0x00, 0x00 };

            byte[] response = _handler.HandlePdu(request);

            Assert.NotNull(response);
            Assert.Equal(0x18, response[0]);
            ushort fifoCount = (ushort)((response[3] << 8) | response[4]);
            Assert.Equal(0, fifoCount);
        }


        [Fact]
        public void ReadFileRecord_ReturnsRecordData()
        {
            byte[] data = new byte[] { 0x00, 0x01, 0x00, 0x02 };
            _dataStore.WriteFileRecord(1, 0, data);

            byte[] request = new byte[]
            {
            0x14,
            0x07,
            0x06,
            0x00, 0x01,
            0x00, 0x00,
            0x00, 0x02
            };

            byte[] response = _handler.HandlePdu(request);

            Assert.NotNull(response);
            Assert.Equal(0x14, response[0]);
            byte respByteCount = response[1];
            Assert.True(respByteCount > 0);
        }

        [Fact]
        public void ReadFileRecord_NonExistentFile_ReturnsError()
        {
            byte[] request = new byte[]
            {
            0x14,
            0x07,
            0x06,
            0x00, 0xFF,
            0x00, 0x00,
            0x00, 0x01
            };

            byte[] response = _handler.HandlePdu(request);

            Assert.Equal(0x94, response[0]);
            Assert.Equal(0x02, response[1]);
        }


        [Fact]
        public void WriteFileRecord_WritesDataSuccessfully()
        {
            byte[] request = new byte[]
            {
            0x15,
            0x0B,
            0x06,
            0x00, 0x01,
            0x00, 0x00,
            0x00, 0x02,
            0x00, 0x0A,
            0x00, 0x14
            };

            byte[] response = _handler.HandlePdu(request);

            Assert.NotNull(response);
            Assert.Equal(0x15, response[0]);

            byte[]? readData = _dataStore.ReadFileRecord(1, 0, 2);
            Assert.NotNull(readData);
            Assert.Equal(4, readData.Length);
            Assert.Equal(0x00, readData[0]);
            Assert.Equal(0x0A, readData[1]);
            Assert.Equal(0x00, readData[2]);
            Assert.Equal(0x14, readData[3]);
        }


        [Fact]
        public void ReadDeviceIdentification_BasicLevel_ReturnsBasicInfo()
        {
            _dataStore.SetDeviceIdentificationObject(0x00, "TestVendor"u8.ToArray());
            _dataStore.SetDeviceIdentificationObject(0x01, "TestProduct"u8.ToArray());

            byte[] request = new byte[]
            {
            0x2B,
            0x0E,
            0x01,
            0x00
            };

            byte[] response = _handler.HandlePdu(request);

            Assert.NotNull(response);
            Assert.Equal(0x2B, response[0]);
            Assert.Equal(0x0E, response[1]);
            Assert.Equal(0x01, response[2]);
        }

        [Fact]
        public void ReadDeviceIdentification_InvalidLevel_ReturnsError()
        {
            byte[] request = new byte[]
            {
            0x2B,
            0x0E,
            0xFF,
            0x00
            };

            byte[] response = _handler.HandlePdu(request);

            Assert.Equal(0xAB, response[0]);
            Assert.Equal(0x03, response[1]);
        }

        [Fact]
        public void ReadDeviceIdentification_InvalidMeiType_ReturnsError()
        {
            byte[] request = new byte[]
            {
            0x2B,
            0xFF,
            0x01,
            0x00
            };

            byte[] response = _handler.HandlePdu(request);

            Assert.Equal(0xAB, response[0]);
            Assert.Equal(0x04, response[1]);
        }


        [Fact]
        public void HandlePdu_EmptyRequest_ReturnsIllegalFunction()
        {
            byte[] request = Array.Empty<byte>();

            byte[] response = _handler.HandlePdu(request);

            Assert.Equal(2, response.Length);
            Assert.Equal(0x80, response[0]);
            Assert.Equal(0x01, response[1]);
        }

        [Fact]
        public void HandlePdu_UnsupportedFunctionCode_ReturnsIllegalFunction()
        {
            byte[] request = new byte[] { 0x7F };

            byte[] response = _handler.HandlePdu(request);

            Assert.Equal(2, response.Length);
            Assert.Equal(0xFF, response[0]);
            Assert.Equal(0x01, response[1]);
        }

        [Fact]
        public void HandleReadCoils_ReadsCoilsCorrectly()
        {
            _dataStore.WriteCoils(0, [true, false, true, false]);
            byte[] request = new byte[] { 0x01, 0x00, 0x00, 0x00, 0x04 };
            byte[] response = _handler.HandlePdu(request);
            Assert.Equal(0x01, response[0]);
            Assert.Equal(1, response[1]);
            Assert.Equal(0x05, response[2]);
        }

        [Fact]
        public void HandleReadDiscreteInputs_ReadsInputsCorrectly()
        {
            _dataStore.SetDiscreteInput(0, true);
            _dataStore.SetDiscreteInput(2, true);
            byte[] request = new byte[] { 0x02, 0x00, 0x00, 0x00, 0x04 };
            byte[] response = _handler.HandlePdu(request);
            Assert.Equal(0x02, response[0]);
            Assert.Equal(1, response[1]);
            Assert.Equal(0x05, response[2]);
        }

        [Fact]
        public void HandleReadHoldingRegisters_ReadsRegistersCorrectly()
        {
            _dataStore.WriteHoldingRegisters(10, [100, 200]);
            byte[] request = new byte[] { 0x03, 0x00, 0x0A, 0x00, 0x02 };
            byte[] response = _handler.HandlePdu(request);
            Assert.Equal(0x03, response[0]);
            Assert.Equal(4, response[1]);
            Assert.Equal(0x00, response[2]); Assert.Equal(0x64, response[3]);
            Assert.Equal(0x00, response[4]); Assert.Equal(0xC8, response[5]);
        }

        [Fact]
        public void HandleReadInputRegisters_ReadsRegistersCorrectly()
        {
            _dataStore.SetInputRegister(5, 54321);
            byte[] request = new byte[] { 0x04, 0x00, 0x05, 0x00, 0x01 };
            byte[] response = _handler.HandlePdu(request);
            Assert.Equal(0x04, response[0]);
            Assert.Equal(2, response[1]);
            Assert.Equal(0xD4, response[2]); Assert.Equal(0x31, response[3]);
        }

        [Fact]
        public void HandleWriteSingleCoil_WritesOn()
        {
            byte[] request = new byte[] { 0x05, 0x00, 0x0A, 0xFF, 0x00 };
            byte[] response = _handler.HandlePdu(request);
            Assert.Equal(0x05, response[0]);
            bool[] values = _dataStore.ReadCoils(10, 1);
            Assert.True(values[0]);
        }

        [Fact]
        public void HandleWriteSingleCoil_WritesOff()
        {
            _dataStore.WriteCoil(10, true);
            byte[] request = new byte[] { 0x05, 0x00, 0x0A, 0x00, 0x00 };
            byte[] response = _handler.HandlePdu(request);
            Assert.Equal(0x05, response[0]);
            bool[] values = _dataStore.ReadCoils(10, 1);
            Assert.False(values[0]);
        }

        [Fact]
        public void HandleWriteSingleRegister_WritesValue()
        {
            byte[] request = new byte[] { 0x06, 0x00, 0x05, 0x12, 0x34 };
            byte[] response = _handler.HandlePdu(request);
            Assert.Equal(0x06, response[0]);
            ushort[] values = _dataStore.ReadHoldingRegisters(5, 1);
            Assert.Equal((ushort)0x1234, values[0]);
        }

        [Fact]
        public void HandleWriteMultipleCoils_WritesMultipleCoils()
        {
            byte[] request = new byte[] { 0x0F, 0x00, 0x00, 0x00, 0x05, 0x01, 0x15 };
            byte[] response = _handler.HandlePdu(request);
            Assert.Equal(0x0F, response[0]);
            bool[] values = _dataStore.ReadCoils(0, 5);
            Assert.Equal([true, false, true, false, true], values);
        }

        [Fact]
        public void HandleWriteMultipleRegisters_WritesMultipleRegisters()
        {
            byte[] request = new byte[] { 0x10, 0x00, 0x00, 0x00, 0x02, 0x04, 0x00, 0x64, 0x00, 0xC8 };
            byte[] response = _handler.HandlePdu(request);
            Assert.Equal(0x10, response[0]);
            ushort[] values = _dataStore.ReadHoldingRegisters(0, 2);
            Assert.Equal((ushort)100, values[0]);
            Assert.Equal((ushort)200, values[1]);
        }

        [Fact]
        public void HandleReadCoils_QuantityZero_ReturnsError()
        {
            byte[] request = new byte[] { 0x01, 0x00, 0x00, 0x00, 0x00 };
            byte[] response = _handler.HandlePdu(request);
            Assert.Equal(0x81, response[0]);
            Assert.Equal(0x03, response[1]);
        }

        [Fact]
        public void HandleReadCoils_QuantityExceedsMax_ReturnsError()
        {
            byte[] request = new byte[] { 0x01, 0x00, 0x00, 0x07, 0xD1 };
            byte[] response = _handler.HandlePdu(request);
            Assert.Equal(0x81, response[0]);
            Assert.Equal(0x03, response[1]);
        }

        [Fact]
        public void HandleReadCoils_QuantityAtMax_ReturnsSuccess()
        {
            byte[] request = new byte[] { 0x01, 0x00, 0x00, 0x07, 0xD0 };
            byte[] response = _handler.HandlePdu(request);
            Assert.Equal(0x01, response[0]);
        }

        [Fact]
        public void HandleReadHoldingRegisters_QuantityExceedsMax_ReturnsError()
        {
            byte[] request = new byte[] { 0x03, 0x00, 0x00, 0x00, 0x7E };
            byte[] response = _handler.HandlePdu(request);
            Assert.Equal(0x83, response[0]);
            Assert.Equal(0x03, response[1]);
        }

        [Fact]
        public void HandleWriteSingleCoil_InvalidValue_ReturnsError()
        {
            byte[] request = new byte[] { 0x05, 0x00, 0x00, 0x00, 0x01 };
            byte[] response = _handler.HandlePdu(request);
            Assert.Equal(0x85, response[0]);
            Assert.Equal(0x03, response[1]);
        }

        [Fact]
        public void HandleWriteMultipleCoils_QuantityExceedsMax_ReturnsError()
        {
            byte[] request = new byte[] { 0x0F, 0x00, 0x00, 0x07, 0xB1, 0x01, 0x00 };
            byte[] response = _handler.HandlePdu(request);
            Assert.Equal(0x8F, response[0]);
            Assert.Equal(0x03, response[1]);
        }

        [Fact]
        public void HandleWriteMultipleCoils_ByteCountMismatch_ReturnsError()
        {
            byte[] request = new byte[] { 0x0F, 0x00, 0x00, 0x00, 0x05, 0x02, 0x15, 0x00 };
            byte[] response = _handler.HandlePdu(request);
            Assert.Equal(0x8F, response[0]);
            Assert.Equal(0x03, response[1]);
        }

        [Fact]
        public void HandleWriteMultipleRegisters_QuantityExceedsMax_ReturnsError()
        {
            byte[] request = new byte[] { 0x10, 0x00, 0x00, 0x00, 0x7C, 0x02, 0x00, 0x00 };
            byte[] response = _handler.HandlePdu(request);
            Assert.Equal(0x90, response[0]);
            Assert.Equal(0x03, response[1]);
        }

        [Fact]
        public void HandleWriteMultipleRegisters_ByteCountMismatch_ReturnsError()
        {
            byte[] request = new byte[] { 0x10, 0x00, 0x00, 0x00, 0x02, 0x03, 0x00, 0x01, 0x02 };
            byte[] response = _handler.HandlePdu(request);
            Assert.Equal(0x90, response[0]);
            Assert.Equal(0x03, response[1]);
        }

        [Fact]
        public void Diagnostics_SubFunctionBoundary_ValidatesCorrectly()
        {
            byte[] request = new byte[] { 0x08, 0x00, 0x14, 0x00, 0x00 };
            byte[] response = _handler.HandlePdu(request);
            Assert.Equal(0x08, response[0]);

            byte[] request2 = new byte[] { 0x08, 0x00, 0x15, 0x00, 0x00 };
            byte[] response2 = _handler.HandlePdu(request2);
            Assert.Equal(0x88, response2[0]);
            Assert.Equal(0x01, response2[1]);
        }


        [Fact]
        public void ReadCoils_AtMaxQuantity_ReturnsData()
        {
            byte[] request = new byte[]
            {
                0x01,
                0x00, 0x00,
                0x07, 0xD0
            };

            byte[] response = _handler.HandlePdu(request);

            Assert.Equal(0x01, response[0]);
            Assert.Equal(250, response[1]);
        }

        [Fact]
        public void ReadCoils_QuantityExceedsMax_ReturnsIllegalDataValue()
        {
            byte[] request = new byte[]
            {
                0x01,
                0x00, 0x00,
                0x07, 0xD1
            };

            byte[] response = _handler.HandlePdu(request);

            Assert.Equal(0x81, response[0]);
            Assert.Equal(0x03, response[1]);
        }

        [Fact]
        public void ReadHoldingRegisters_QuantityExceedsMax_ReturnsIllegalDataValue()
        {
            byte[] request = new byte[]
            {
                0x03,
                0x00, 0x00,
                0x00, 0x7E
            };

            byte[] response = _handler.HandlePdu(request);

            Assert.Equal(0x83, response[0]);
            Assert.Equal(0x03, response[1]);
        }
    }
}
