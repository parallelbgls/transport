namespace Transport
{

    /// <summary>
    ///     统一错误码枚举
    /// </summary>
    public enum ErrorCode
    {
        /// <summary>操作成功</summary>
        Success = 0,
        /// <summary>未知错误</summary>
        UnknownError = 1,
        /// <summary>参数无效</summary>
        InvalidParameter = 2,
        /// <summary>操作被取消</summary>
        OperationCancelled = 3,
        /// <summary>操作超时</summary>
        Timeout = 4,

        /// <summary>连接失败</summary>
        ConnectionFailed = 100,
        /// <summary>连接丢失</summary>
        ConnectionLost = 101,
        /// <summary>连接被拒绝</summary>
        ConnectionRefused = 102,
        /// <summary>连接池耗尽</summary>
        ConnectionPoolExhausted = 103,

        /// <summary>协议错误</summary>
        ProtocolError = 200,
        /// <summary>帧格式无效</summary>
        InvalidFrame = 201,
        /// <summary>校验和不匹配</summary>
        ChecksumMismatch = 202,
        /// <summary>帧过大</summary>
        FrameTooLarge = 203,
        /// <summary>不支持的功能</summary>
        UnsupportedFunction = 204,

        /// <summary>设备未就绪</summary>
        DeviceNotReady = 300,
        /// <summary>设备忙</summary>
        DeviceBusy = 301,
        /// <summary>地址超出范围</summary>
        AddressOutOfRange = 302,
        /// <summary>不支持的数据类型</summary>
        DataTypeNotSupported = 303,
        /// <summary>不允许写入</summary>
        WriteNotAllowed = 304,

        /// <summary>数据长度不匹配</summary>
        DataLengthMismatch = 400,
        /// <summary>数据转换失败</summary>
        DataConversionFailed = 401,
        /// <summary>部分读取</summary>
        PartialRead = 402,
    }

    /// <summary>
    ///     错误严重级别
    /// </summary>
    public enum ErrorSeverity
    {
        /// <summary>信息（不影响后续操作）</summary>
        Info,
        /// <summary>警告（操作可能受影响）</summary>
        Warning,
        /// <summary>错误（当前操作失败）</summary>
        Error,
        /// <summary>致命（连接需重建）</summary>
        Fatal
    }
}
