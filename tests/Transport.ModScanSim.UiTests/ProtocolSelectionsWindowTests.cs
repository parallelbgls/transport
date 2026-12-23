using System.Linq;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using ModCommon.Models;
using ModCommon.Services;
using ModScanSharp.ViewModels;
using ModScanSharp.Views;
using Xunit;

namespace Transport.ModScanSim.UiTests
{
    /// <summary>
    ///     `Modbus Protocol Selections` 二级对话框（parity §4.6b）：版面控件齐全、
    ///     默认值 2000 / 250 / RTU、OK 写回文档 VM、Cancel 不写回。
    /// </summary>
    public class ProtocolSelectionsWindowTests
    {
        private const string StandardGroup = "Standard";
        private const string DanielGroup = "DanielEnronOmni";

        [AvaloniaFact]
        public void Dialog_RendersTheReferenceLayoutAndDefaults()
        {
            ModScanViewModel document = new();
            ProtocolSelectionsWindow dialog = new(new ProtocolSelectionsDialogViewModel(document));
            UiWindow.Show(dialog);
            try
            {
                Dispatcher.UIThread.RunJobs();

                Assert.Equal(MenuConstants.ProtocolSelectionsTitle, dialog.Title);

                List<string> texts = Texts(dialog);
                Assert.Contains(MenuConstants.TransmissionMode, texts);
                Assert.Contains(MenuConstants.TransmissionStandard, texts);
                Assert.Contains(MenuConstants.TransmissionDanielEnronOmni, texts);
                Assert.Contains(MenuConstants.SlaveResponseTimeout, texts);
                Assert.Contains(MenuConstants.DelayBetweenPolls, texts);
                Assert.Contains(MenuConstants.ForceMultipleWrite, texts);
                Assert.Contains(MenuConstants.ForceMultipleWriteHint, texts);
                Assert.Equal(2, texts.Count(t => t == MenuConstants.MillisecondsSuffix));

                List<RadioButton> radios = Radios(dialog);
                Assert.Equal(4, radios.Count);
                Assert.True(Radio(radios, StandardGroup, MenuConstants.TransmissionRtu).IsChecked);
                Assert.False(Radio(radios, StandardGroup, MenuConstants.TransmissionAscii).IsChecked);
                Assert.False(Radio(radios, DanielGroup, MenuConstants.TransmissionRtu).IsChecked);
                Assert.False(Radio(radios, DanielGroup, MenuConstants.TransmissionAscii).IsChecked);

                List<string> boxTexts = Boxes(dialog).Select(b => b.Text ?? string.Empty).ToList();
                Assert.Contains("2000", boxTexts);
                Assert.Contains("250", boxTexts);

                CheckBox force = PixelAssert.Flatten(dialog).OfType<CheckBox>()
                    .Single(c => c.Content as string == MenuConstants.ForceMultipleWrite);
                Assert.False(force.IsChecked);
            }
            finally
            {
                dialog.Close();
                Dispatcher.UIThread.RunJobs();
            }
        }

        [AvaloniaFact]
        public void Ok_WritesTheEditedValuesBackToTheDocument()
        {
            ModScanViewModel document = new();
            ProtocolSelectionsWindow dialog = new(new ProtocolSelectionsDialogViewModel(document));
            UiWindow.Show(dialog);
            try
            {
                Dispatcher.UIThread.RunJobs();

                Assert.Same(document, dialog.ViewModel.Document);

                Boxes(dialog).Single(b => b.Text == "2000").Text = "3000";
                Boxes(dialog).Single(b => b.Text == "250").Text = "100";

                List<RadioButton> radios = Radios(dialog);
                Radio(radios, DanielGroup, MenuConstants.TransmissionAscii).IsChecked = true;

                PixelAssert.Flatten(dialog).OfType<CheckBox>()
                    .Single(c => c.Content as string == MenuConstants.ForceMultipleWrite).IsChecked = true;

                Dispatcher.UIThread.RunJobs();
                Click(dialog, ClassicText.OkButton);

                Assert.True(dialog.Confirmed);
                Assert.Equal(3000, document.Protocol.ResponseTimeoutMs);
                Assert.Equal(100, document.Protocol.DelayBetweenPollsMs);
                Assert.Equal(ModbusTransmissionMode.Ascii, document.Protocol.Mode);
                Assert.Equal(ModbusProtocolDialect.DanielEnronOmni, document.Protocol.Dialect);
                Assert.True(document.Protocol.ForceMultipleWrite);
            }
            finally
            {
                dialog.Close();
                Dispatcher.UIThread.RunJobs();
            }
        }

        [AvaloniaFact]
        public void Cancel_LeavesTheDocumentUntouched()
        {
            ModScanViewModel document = new();
            ProtocolSelectionsWindow dialog = new(new ProtocolSelectionsDialogViewModel(document));
            UiWindow.Show(dialog);
            try
            {
                Dispatcher.UIThread.RunJobs();

                Boxes(dialog).Single(b => b.Text == "2000").Text = "9999";
                Radio(Radios(dialog), StandardGroup, MenuConstants.TransmissionAscii).IsChecked = true;
                Dispatcher.UIThread.RunJobs();

                Click(dialog, ClassicText.CancelButton);

                Assert.False(dialog.Confirmed);
                Assert.Equal(2000, document.Protocol.ResponseTimeoutMs);
                Assert.Equal(ModbusTransmissionMode.Rtu, document.Protocol.Mode);
                Assert.Equal(ModbusProtocolDialect.Standard, document.Protocol.Dialect);
            }
            finally
            {
                dialog.Close();
                Dispatcher.UIThread.RunJobs();
            }
        }

        [AvaloniaFact]
        public void Dialog_ReopensWithTheDocumentValues()
        {
            ModScanViewModel document = new();
            document.ApplyProtocolSelections(new ProtocolSelections
            {
                Mode = ModbusTransmissionMode.Ascii,
                Dialect = ModbusProtocolDialect.DanielEnronOmni,
                ResponseTimeoutMs = 4500,
                DelayBetweenPollsMs = 60,
                ForceMultipleWrite = true,
            });

            ProtocolSelectionsWindow dialog = new(new ProtocolSelectionsDialogViewModel(document));
            UiWindow.Show(dialog);
            try
            {
                Dispatcher.UIThread.RunJobs();

                Assert.Contains("4500", Boxes(dialog).Select(b => b.Text ?? string.Empty));
                Assert.Contains("60", Boxes(dialog).Select(b => b.Text ?? string.Empty));
                Assert.True(Radio(Radios(dialog), DanielGroup, MenuConstants.TransmissionAscii).IsChecked);
                Assert.False(Radio(Radios(dialog), StandardGroup, MenuConstants.TransmissionRtu).IsChecked);
            }
            finally
            {
                dialog.Close();
                Dispatcher.UIThread.RunJobs();
            }
        }

        /// <summary>
        ///     Connection Details ▸ `Protocol Selections...` 真正打开二级对话框，且绑定的是
        ///     同一个文档 VM（不是副本）。
        /// </summary>
        [AvaloniaFact]
        public void ConnectionDetailsButton_OpensTheDialogOnTheSameDocument()
        {
            ModScanViewModel document = new();
            ConnectionDetailsWindow details = new() { DataContext = document };
            UiWindow.Show(details);
            try
            {
                Dispatcher.UIThread.RunJobs();

                Button button = PixelAssert.Flatten(details).OfType<Button>()
                    .Single(b => b.Content as string == MenuConstants.ProtocolSelections);
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

                Assert.True(SmokeUi.PumpUntil(() => details.OwnedWindows.OfType<ProtocolSelectionsWindow>().Any()),
                    "Protocol Selections 对话框没有打开");

                ProtocolSelectionsWindow dialog = details.OwnedWindows.OfType<ProtocolSelectionsWindow>().Single();
                Assert.Same(document, dialog.ViewModel.Document);

                dialog.Close();
                Assert.True(SmokeUi.PumpUntil(() => !details.OwnedWindows.OfType<ProtocolSelectionsWindow>().Any()));
            }
            finally
            {
                details.Close();
                Dispatcher.UIThread.RunJobs();
            }
        }

        private static List<string> Texts(Window dialog) =>
            PixelAssert.Flatten(dialog).OfType<TextBlock>()
                .Where(t => t.Text is not null)
                .Select(t => t.Text!)
                .ToList();

        private static List<RadioButton> Radios(Window dialog) =>
            PixelAssert.Flatten(dialog).OfType<RadioButton>().ToList();

        private static List<TextBox> Boxes(Window dialog) =>
            PixelAssert.Flatten(dialog).OfType<TextBox>().ToList();

        private static RadioButton Radio(List<RadioButton> radios, string group, string content) =>
            radios.Single(r => r.GroupName == group && r.Content as string == content);

        private static void Click(Window dialog, string content)
        {
            Button button = PixelAssert.Flatten(dialog).OfType<Button>()
                .Single(b => b.Content as string == content);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
        }
    }
}
