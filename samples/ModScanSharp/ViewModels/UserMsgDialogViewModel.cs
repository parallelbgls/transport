using CommunityToolkit.Mvvm.ComponentModel;
using ModCommon.Services;

namespace ModScanSharp.ViewModels
{
    /// <summary>
    ///     Setup ▸ Extended ▸ User Msg 对话框的 ViewModel：命令串输入、发送、结果显示在编辑框；
    ///     **不计入消息计数器**（结果走 <see cref="ModScanViewModel.SendUserMessageAsync" /> 的独立通道）。
    /// </summary>
    public partial class UserMsgDialogViewModel : ObservableObject
    {
        private readonly ModScanViewModel? _document;

        /// <summary>参数化构造：绑定文档 VM。</summary>
        public UserMsgDialogViewModel(ModScanViewModel document)
        {
            ArgumentNullException.ThrowIfNull(document);
            _document = document;
        }

        /// <summary>Parameterless ctor for the Avalonia XAML runtime loader.</summary>
        public UserMsgDialogViewModel()
        {
        }

        /// <summary>绑定的文档 VM；脱离文档时为 null（预览器）。</summary>
        public ModScanViewModel? Document => _document;

        [ObservableProperty]
        private string _commandText = string.Empty;

        [ObservableProperty]
        private string _responseText = string.Empty;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(HasError))]
        private string _errorText = string.Empty;

        /// <summary>是否有错误提示要显示（空串 = 无错误）。</summary>
        public bool HasError => ErrorText.Length > 0;

        [ObservableProperty]
        private bool _isSending;

        /// <summary>Send：发自定义命令串并把结果填进 <see cref="ResponseText" />（失败写 <see cref="ErrorText" />）。</summary>
        public async Task<bool> SendAsync(CancellationToken ct = default)
        {
            if (_document is null)
            {
                ErrorText = "Not connected";
                return false;
            }

            ErrorText = string.Empty;
            IsSending = true;
            try
            {
                UserMsgResult result = await _document.SendUserMessageAsync(CommandText, ct);
                if (!result.Success)
                {
                    ResponseText = string.Empty;
                    ErrorText = result.Error ?? "Send failed";
                    return false;
                }

                ResponseText = result.ResponseText;
                return true;
            }
            finally
            {
                IsSending = false;
            }
        }
    }
}
