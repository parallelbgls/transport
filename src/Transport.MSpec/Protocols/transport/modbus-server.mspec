

[type ModbusTcpServerProfile
    serverProfile='"modbus-tcp"'
    [const string 16  envelope             "binary"]

    [const string 32  requestRootType      "ModbusADU"]
    [const string 32  responseRootType     "ModbusADU"]

    [const string 96  requestTypeParams    "driverType=MODBUS_TCP,response=false"]
    [const string 96  responseTypeParams   "driverType=MODBUS_TCP,response=true"]

    [const string 1024 replyTemplate       "pdu.value=$data"]
    [const string 96  replyCase            "ModbusPDUReadHoldingRegistersResponse"]
    [const string 96  outputPath           "pdu.value"]

    [const string 512 replyEnvelopeFields  "transactionIdentifier=@transactionIdentifier;unitIdentifier=@unitIdentifier"]

    [const string 96  rejectCase           "ModbusPDUError"]
    [const string 1024 rejectTemplate      "pdu.errorFlag=true;pdu.functionFlag=@pdu.functionFlag;pdu.exceptionCode=$data"]

    [const string 96  errorReplyCase       "ModbusPDUError"]
    [const string 96  errorCodePaths       "pdu.exceptionCode"]
    [const string 512 errorReplyFields     "pdu.errorFlag=true;pdu.functionFlag=@pdu.functionFlag"]
    [const string 1024 errorTable          "unknown-command=ILLEGAL_FUNCTION;bad-address=ILLEGAL_DATA_ADDRESS;bad-quantity=ILLEGAL_DATA_VALUE;bad-byte-count=ILLEGAL_DATA_VALUE;bad-value=ILLEGAL_DATA_VALUE;range-unavailable=ILLEGAL_DATA_ADDRESS"]

    [const string 64  commandIdentity      "field-path"]
    [const string 64  commandPath          "pdu.functionFlag"]

    [const string 1024 commandMap          "1=read-coils;2=read-discrete-inputs;3=read-holding-registers;4=read-input-registers;5=write-single-coil;6=write-single-register;7=read-exception-status;8=diagnostics;11=get-comm-event-counter;12=get-comm-event-log;15=write-multiple-coils;16=write-multiple-registers;17=report-server-id;20=read-file-record;21=write-file-record;22=mask-write-register;23=read-write-multiple-registers;24=read-fifo-queue;43=read-device-identification"]

    [const string 16  successCode          "0"]

    [const string 96  expectedOps          "1,2,3,4,5,6,7,8,11,12,15,16,17,20,21,22,23,24,43"]
]

[type ModbusRtuServerProfile
    serverProfile='"modbus-rtu"'
    [const string 16  envelope             "binary"]
    [const string 32  requestRootType      "ModbusADU"]
    [const string 32  responseRootType     "ModbusADU"]
    [const string 96  requestTypeParams    "driverType=MODBUS_RTU,response=false"]
    [const string 96  responseTypeParams   "driverType=MODBUS_RTU,response=true"]
    [const string 1024 replyTemplate       "pdu.value=$data"]
    [const string 96  replyCase            "ModbusPDUReadHoldingRegistersResponse"]
    [const string 96  outputPath           "pdu.value"]

    [const string 512 replyEnvelopeFields  "address=@address"]

    [const string 96  rejectCase           "ModbusPDUError"]
    [const string 1024 rejectTemplate      "pdu.errorFlag=true;pdu.functionFlag=@pdu.functionFlag;pdu.exceptionCode=$data"]
    [const string 96  errorReplyCase       "ModbusPDUError"]
    [const string 96  errorCodePaths       "pdu.exceptionCode"]
    [const string 512 errorReplyFields     "pdu.errorFlag=true;pdu.functionFlag=@pdu.functionFlag"]
    [const string 1024 errorTable          "unknown-command=ILLEGAL_FUNCTION;bad-address=ILLEGAL_DATA_ADDRESS;bad-quantity=ILLEGAL_DATA_VALUE;bad-byte-count=ILLEGAL_DATA_VALUE;bad-value=ILLEGAL_DATA_VALUE;range-unavailable=ILLEGAL_DATA_ADDRESS"]

    [const string 64  commandIdentity      "field-path"]
    [const string 64  commandPath          "pdu.functionFlag"]
    [const string 1024 commandMap          "1=read-coils;2=read-discrete-inputs;3=read-holding-registers;4=read-input-registers;5=write-single-coil;6=write-single-register;7=read-exception-status;8=diagnostics;11=get-comm-event-counter;12=get-comm-event-log;15=write-multiple-coils;16=write-multiple-registers;17=report-server-id;20=read-file-record;21=write-file-record;22=mask-write-register;23=read-write-multiple-registers;24=read-fifo-queue;43=read-device-identification"]
    [const string 16  successCode          "0"]
    [const string 96  expectedOps          "1,2,3,4,5,6,7,8,11,12,15,16,17,20,21,22,23,24,43"]
]

[type ModbusAsciiServerProfile
    serverProfile='"modbus-ascii"'
    [const string 16  envelope             "binary"]
    [const string 32  requestRootType      "ModbusADU"]
    [const string 32  responseRootType     "ModbusADU"]
    [const string 96  requestTypeParams    "driverType=MODBUS_ASCII,response=false"]
    [const string 96  responseTypeParams   "driverType=MODBUS_ASCII,response=true"]
    [const string 1024 replyTemplate       "pdu.value=$data"]
    [const string 96  replyCase            "ModbusPDUReadHoldingRegistersResponse"]
    [const string 96  outputPath           "pdu.value"]

    [const string 512 replyEnvelopeFields  "address=@address"]

    [const string 96  rejectCase           "ModbusPDUError"]
    [const string 1024 rejectTemplate      "pdu.errorFlag=true;pdu.functionFlag=@pdu.functionFlag;pdu.exceptionCode=$data"]
    [const string 96  errorReplyCase       "ModbusPDUError"]
    [const string 96  errorCodePaths       "pdu.exceptionCode"]
    [const string 512 errorReplyFields     "pdu.errorFlag=true;pdu.functionFlag=@pdu.functionFlag"]
    [const string 1024 errorTable          "unknown-command=ILLEGAL_FUNCTION;bad-address=ILLEGAL_DATA_ADDRESS;bad-quantity=ILLEGAL_DATA_VALUE;bad-byte-count=ILLEGAL_DATA_VALUE;bad-value=ILLEGAL_DATA_VALUE;range-unavailable=ILLEGAL_DATA_ADDRESS"]

    [const string 64  commandIdentity      "field-path"]
    [const string 64  commandPath          "pdu.functionFlag"]
    [const string 1024 commandMap          "1=read-coils;2=read-discrete-inputs;3=read-holding-registers;4=read-input-registers;5=write-single-coil;6=write-single-register;7=read-exception-status;8=diagnostics;11=get-comm-event-counter;12=get-comm-event-log;15=write-multiple-coils;16=write-multiple-registers;17=report-server-id;20=read-file-record;21=write-file-record;22=mask-write-register;23=read-write-multiple-registers;24=read-fifo-queue;43=read-device-identification"]
    [const string 16  successCode          "0"]
    [const string 96  expectedOps          "1,2,3,4,5,6,7,8,11,12,15,16,17,20,21,22,23,24,43"]
]


[type ModbusServerOpReadCoils
    serverOp='"read-coils"'
    [const string 16  requestCn       "1"]
    [const string 32  effect          "range-read"]
    [const string 32  space           "coil"]
    [const string 96  addressPath     "pdu.startingAddress"]
    [const string 96  quantityPath    "pdu.quantity"]
    [const string 16  elementPacking  "bit-lsb"]
    [const string 16  elementWidth    "1"]
    [const string 32  minCount        "1"]
    [const string 32  maxCount        "2000"]
    [const string 32  violationCode   "ILLEGAL_DATA_VALUE"]
    [const string 96  replyCase       "ModbusPDUReadCoilsResponse"]
    [const string 1024 replyTemplate  "pdu.value=$data"]
]

[type ModbusServerOpReadDiscreteInputs
    serverOp='"read-discrete-inputs"'
    [const string 16  requestCn       "2"]
    [const string 32  effect          "range-read"]
    [const string 32  space           "discrete-input"]
    [const string 96  addressPath     "pdu.startingAddress"]
    [const string 96  quantityPath    "pdu.quantity"]
    [const string 16  elementPacking  "bit-lsb"]
    [const string 16  elementWidth    "1"]
    [const string 32  minCount        "1"]
    [const string 32  maxCount        "2000"]
    [const string 32  violationCode   "ILLEGAL_DATA_VALUE"]
    [const string 96  replyCase       "ModbusPDUReadDiscreteInputsResponse"]
    [const string 1024 replyTemplate  "pdu.value=$data"]
]

[type ModbusServerOpReadHoldingRegisters
    serverOp='"read-holding-registers"'
    [const string 16  requestCn       "3"]
    [const string 32  effect          "range-read"]
    [const string 32  space           "holding-register"]
    [const string 96  addressPath     "pdu.startingAddress"]
    [const string 96  quantityPath    "pdu.quantity"]
    [const string 16  elementPacking  "byte"]
    [const string 16  elementWidth    "2"]
    [const string 32  minCount        "1"]
    [const string 32  maxCount        "125"]
    [const string 32  violationCode   "ILLEGAL_DATA_VALUE"]
    [const string 96  replyCase       "ModbusPDUReadHoldingRegistersResponse"]
    [const string 1024 replyTemplate  "pdu.value=$data"]
]

[type ModbusServerOpReadInputRegisters
    serverOp='"read-input-registers"'
    [const string 16  requestCn       "4"]
    [const string 32  effect          "range-read"]
    [const string 32  space           "input-register"]
    [const string 96  addressPath     "pdu.startingAddress"]
    [const string 96  quantityPath    "pdu.quantity"]
    [const string 16  elementPacking  "byte"]
    [const string 16  elementWidth    "2"]
    [const string 32  minCount        "1"]
    [const string 32  maxCount        "125"]
    [const string 32  violationCode   "ILLEGAL_DATA_VALUE"]
    [const string 96  replyCase       "ModbusPDUReadInputRegistersResponse"]
    [const string 1024 replyTemplate  "pdu.value=$data"]
]

[type ModbusServerOpWriteSingleCoil
    serverOp='"write-single-coil"'
    [const string 16  requestCn       "5"]
    [const string 32  effect          "custom"]
    [const string 64  customEffect    "modbus-write-single-coil"]
    [const string 96  requireEnum     "pdu.value=0xFF00|0x0000"]
    [const string 32  violationCode   "ILLEGAL_DATA_VALUE"]
    [const string 96  replyCase       "ModbusPDUWriteSingleCoilResponse"]
    [const string 1024 replyTemplate  "pdu.address=@pdu.address;pdu.value=@pdu.value"]
]

[type ModbusServerOpWriteSingleRegister
    serverOp='"write-single-register"'
    [const string 16  requestCn       "6"]
    [const string 32  effect          "custom"]
    [const string 64  customEffect    "modbus-write-single-register"]
    [const string 96  replyCase       "ModbusPDUWriteSingleRegisterResponse"]
    [const string 1024 replyTemplate  "pdu.address=@pdu.address;pdu.value=@pdu.value"]
]

[type ModbusServerOpWriteMultipleCoils
    serverOp='"write-multiple-coils"'
    [const string 16  requestCn       "15"]
    [const string 32  effect          "range-write"]
    [const string 32  space           "coil"]
    [const string 96  addressPath     "pdu.startingAddress"]
    [const string 96  quantityPath    "pdu.quantity"]
    [const string 96  valuePath       "pdu.value"]
    [const string 96  byteCountPath   "pdu.byteCount"]
    [const string 16  elementPacking  "bit-lsb"]
    [const string 16  elementWidth    "1"]
    [const string 32  minCount        "1"]
    [const string 32  maxCount        "1968"]
    [const string 32  violationCode   "ILLEGAL_DATA_VALUE"]
    [const string 96  replyCase       "ModbusPDUWriteMultipleCoilsResponse"]
    [const string 1024 replyTemplate  "pdu.startingAddress=@pdu.startingAddress;pdu.quantity=@pdu.quantity"]
]

[type ModbusServerOpWriteMultipleRegisters
    serverOp='"write-multiple-registers"'
    [const string 16  requestCn       "16"]
    [const string 32  effect          "range-write"]
    [const string 32  space           "holding-register"]
    [const string 96  addressPath     "pdu.startingAddress"]
    [const string 96  quantityPath    "pdu.quantity"]
    [const string 96  valuePath       "pdu.value"]
    [const string 96  byteCountPath   "pdu.byteCount"]
    [const string 16  elementPacking  "byte"]
    [const string 16  elementWidth    "2"]
    [const string 32  minCount        "1"]
    [const string 32  maxCount        "123"]
    [const string 32  violationCode   "ILLEGAL_DATA_VALUE"]
    [const string 96  replyCase       "ModbusPDUWriteMultipleHoldingRegistersResponse"]
    [const string 1024 replyTemplate  "pdu.startingAddress=@pdu.startingAddress;pdu.quantity=@pdu.quantity"]
]


[type ModbusServerOpReadExceptionStatus
    serverOp='"read-exception-status"'
    [const string 16  requestCn       "7"]
    [const string 32  effect          "custom"]
    [const string 64  customEffect    "modbus-read-exception-status"]
    [const string 96  replyCase       "ModbusPDUReadExceptionStatusResponse"]
    [const string 96  outputPath      "pdu.value"]
    [const string 1024 replyTemplate  "pdu.value=$data"]
]

[type ModbusServerOpDiagnostics
    serverOp='"diagnostics"'
    [const string 16  requestCn       "8"]
    [const string 32  effect          "custom"]
    [const string 64  customEffect    "modbus-diagnostics"]
    [const string 96  replyCase       "ModbusPDUDiagnosticResponse"]
    [const string 96  outputPath      "pdu.data"]
    [const string 1024 replyTemplate  "pdu.subFunction=@pdu.subFunction;pdu.data=$data"]
]

[type ModbusServerOpGetCommEventCounter
    serverOp='"get-comm-event-counter"'
    [const string 16  requestCn       "11"]
    [const string 32  effect          "custom"]
    [const string 64  customEffect    "modbus-get-comm-event-counter"]
    [const string 96  replyCase       "ModbusPDUGetComEventCounterResponse"]
    [const string 1024 replyTemplate  "pdu.status=$data.status;pdu.eventCount=$data.eventCount"]
]

[type ModbusServerOpGetCommEventLog
    serverOp='"get-comm-event-log"'
    [const string 16  requestCn       "12"]
    [const string 32  effect          "custom"]
    [const string 64  customEffect    "modbus-get-comm-event-log"]
    [const string 96  replyCase       "ModbusPDUGetComEventLogResponse"]
    [const string 1024 replyTemplate  "pdu.status=$data.status;pdu.eventCount=$data.eventCount;pdu.messageCount=$data.messageCount;pdu.events=$data.events"]
]

[type ModbusServerOpReportServerId
    serverOp='"report-server-id"'
    [const string 16  requestCn       "17"]
    [const string 32  effect          "custom"]
    [const string 64  customEffect    "modbus-report-server-id"]
    [const string 96  replyCase       "ModbusPDUReportServerIdResponse"]
    [const string 96  outputPath      "pdu.value"]
    [const string 1024 replyTemplate  "pdu.value=$data"]
]

[type ModbusServerOpReadFileRecord
    serverOp='"read-file-record"'
    [const string 16  requestCn       "20"]
    [const string 32  effect          "custom"]
    [const string 64  customEffect    "modbus-read-file-record"]
    [const string 96  replyCase       "ModbusPDUReadFileRecordResponse"]
    [const string 96  outputPath      "pdu.items"]
    [const string 1024 replyTemplate  "pdu.items=$data"]
]

[type ModbusServerOpWriteFileRecord
    serverOp='"write-file-record"'
    [const string 16  requestCn       "21"]
    [const string 32  effect          "custom"]
    [const string 64  customEffect    "modbus-write-file-record"]
    [const string 96  replyCase       "ModbusPDUWriteFileRecordResponse"]
    [const string 96  outputPath      "pdu.items"]
    [const string 1024 replyTemplate  "pdu.items=$data"]
]

[type ModbusServerOpMaskWriteRegister
    serverOp='"mask-write-register"'
    [const string 16  requestCn       "22"]
    [const string 32  effect          "custom"]
    [const string 64  customEffect    "modbus-mask-write-register"]
    [const string 96  replyCase       "ModbusPDUMaskWriteHoldingRegisterResponse"]
    [const string 1024 replyTemplate  "pdu.referenceAddress=@pdu.referenceAddress;pdu.andMask=@pdu.andMask;pdu.orMask=@pdu.orMask"]
]

[type ModbusServerOpReadWriteMultipleRegisters
    serverOp='"read-write-multiple-registers"'
    [const string 16  requestCn       "23"]
    [const string 32  effect          "custom"]
    [const string 64  customEffect    "modbus-read-write-multiple-registers"]
    [const string 96  replyCase       "ModbusPDUReadWriteMultipleHoldingRegistersResponse"]
    [const string 96  outputPath      "pdu.value"]
    [const string 1024 replyTemplate  "pdu.value=$data"]
]

[type ModbusServerOpReadFifoQueue
    serverOp='"read-fifo-queue"'
    [const string 16  requestCn       "24"]
    [const string 32  effect          "custom"]
    [const string 64  customEffect    "modbus-read-fifo-queue"]
    [const string 96  replyCase       "ModbusPDUReadFifoQueueResponse"]
    [const string 96  outputPath      "pdu.fifoValue"]
    [const string 1024 replyTemplate  "pdu.fifoValue=$data"]
]

[type ModbusServerOpReadDeviceIdentification
    serverOp='"read-device-identification"'
    [const string 16  requestCn       "43"]
    [const string 32  effect          "custom"]
    [const string 64  customEffect    "modbus-read-device-identification"]
    [const string 96  requireEnum     "pdu.level=BASIC|REGULAR|EXTENDED|INDIVIDUAL"]
    [const string 32  violationCode   "ILLEGAL_DATA_VALUE"]
    [const string 96  replyCase       "ModbusPDUReadDeviceIdentificationResponse"]
    [const string 96  outputPath      "pdu.objects"]
    [const string 1024 replyTemplate  "pdu.level=@pdu.level;pdu.individualAccess=false;pdu.conformityLevel=$data.conformityLevel;pdu.moreFollows=$data.moreFollows;pdu.nextObjectId=0;pdu.objects=$data.objects"]
]