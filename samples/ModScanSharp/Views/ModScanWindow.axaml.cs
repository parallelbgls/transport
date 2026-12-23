using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using ModCommon.Services;
using ModScanSharp.ViewModels;

namespace ModScanSharp.Views
{
    /// <summary>
    ///     Shell window of the ModScan replica (P3: real MDI). The window owns the menu,
    ///     the toolbar, the MDI client area and the status bar; every open document is a
    ///     child window hosting its own <see cref="ModScanDocumentView"/> and
    ///     <see cref="ModScanViewModel"/>.
    /// </summary>
    public partial class ModScanWindow : Window
    {
        private readonly ModScanShellViewModel _shell;

        private DocumentDragSession? _dragSession;

        private Avalonia.Point _dragOrigin;

        /// <summary>
        ///     Production constructor (XAML-instantiated): uses the per-user settings and
        ///     recent-file locations.
        /// </summary>
        public ModScanWindow()
            : this(recentFilePath: null, settingsPath: null)
        {
        }

        /// <summary>
        ///     Test / embedding constructor: an explicit settings + recent-file location so
        ///     a headless test never reads or writes the real user profile.
        /// </summary>
        public ModScanWindow(string? recentFilePath, string? settingsPath)
        {
            InitializeComponent();
            _shell = new ModScanShellViewModel(recentFilePath, settingsPath);
            DataContext = _shell;

            _shell.AutoStartDocumentSaveFilePicker = suggestedName =>
                PickSaveFileAsync(suggestedName, "modscan", "ModScan document");
            _shell.AutoStartConfigSaveFilePicker = suggestedName =>
                PickSaveFileAsync(suggestedName, "modscanauto", "Auto-Start configuration");
            _shell.AutoStartOpenFilePicker = PickOpenAutoStartFileAsync;
            _shell.PrintFilePicker = PickPrintFileAsync;

            _shell.Documents.CollectionChanged += OnDocumentsChanged;
            _shell.RecentFiles.CollectionChanged += (_, _) => RebuildRecentFileMenu();
            RebuildWindowListMenu();
            RebuildRecentFileMenu();

            Closing += OnWindowClosing;
            SizeChanged += OnWindowSizeChanged;
            Opened += OnWindowOpened;
        }

        private async void OnWindowOpened(object? sender, EventArgs e)
        {
            await _shell.TryAutoStartAsync();
        }

        /// <summary>Exposed for the headless smoke tests and for `--documents N`.</summary>
        public ModScanShellViewModel Shell => _shell;

        private ModScanViewModel? Active => _shell.ActiveDocument;

        private void OnWindowSizeChanged(object? sender, SizeChangedEventArgs e)
        {
            if (MdiHost.Bounds.Width > 0) _shell.HostWidth = MdiHost.Bounds.Width;
            if (MdiHost.Bounds.Height > 0) _shell.HostHeight = MdiHost.Bounds.Height;
        }


        private void OnDocumentsChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            foreach (ModScanViewModel document in e.OldItems ?? System.Array.Empty<ModScanViewModel>())
                document.PropertyChanged -= OnDocumentPropertyChanged;

            foreach (ModScanViewModel document in e.NewItems ?? System.Array.Empty<ModScanViewModel>())
                document.PropertyChanged += OnDocumentPropertyChanged;

            RebuildWindowListMenu();
        }

        private void OnDocumentPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(ModScanViewModel.DocumentName) or nameof(ModScanViewModel.IsActiveDocument))
                RebuildWindowListMenu();
        }

        private void RebuildWindowListMenu()
        {
            WindowListMenu.Items.Clear();
            for (int i = 0; i < _shell.Documents.Count; i++)
            {
                ModScanViewModel document = _shell.Documents[i];
                MenuItem item = new()
                {
                    Header = (i + 1) + " " + document.DocumentName,
                    ToggleType = MenuItemToggleType.Radio,
                    IsChecked = ReferenceEquals(document, _shell.ActiveDocument),
                    Command = _shell.ActivateDocumentCommand,
                    CommandParameter = document,
                };
                WindowListMenu.Items.Add(item);
            }
        }

        private void RebuildRecentFileMenu()
        {
            RecentFileMenu.Items.Clear();
            RecentFileMenu.IsEnabled = _shell.RecentFiles.Count > 0;
            foreach (string path in _shell.RecentFiles)
            {
                MenuItem item = new()
                {
                    Header = path,
                };
                string captured = path;
                item.Click += async (_, _) => await OpenDocumentAsync(captured);
                RecentFileMenu.Items.Add(item);
            }
        }

        private void OnDocumentTitlePressed(object? sender, PointerPressedEventArgs e)
        {
            if (e.Source is Button) return;

            BeginDocumentDrag(sender, e, resize: false);
        }

        private void OnDocumentResizePressed(object? sender, PointerPressedEventArgs e)
        {
            BeginDocumentDrag(sender, e, resize: true);
        }

        private void BeginDocumentDrag(object? sender, PointerPressedEventArgs e, bool resize)
        {
            if (sender is not Control { DataContext: ModScanViewModel document } grip) return;

            _shell.ActiveDocument = document;

            if (!e.GetCurrentPoint(grip).Properties.IsLeftButtonPressed) return;

            _dragSession = _shell.BeginDocumentDrag(document, resize);
            _dragOrigin = e.GetPosition(MdiHost);
            e.Pointer.Capture(grip);
            e.Handled = true;
        }

        private void OnDocumentDragMoved(object? sender, PointerEventArgs e)
        {
            if (_dragSession is null) return;

            Avalonia.Point at = e.GetPosition(MdiHost);
            _dragSession.Track(at.X - _dragOrigin.X, at.Y - _dragOrigin.Y);
            e.Handled = true;
        }

        private void OnDocumentDragReleased(object? sender, PointerReleasedEventArgs e)
        {
            if (_dragSession is null) return;

            _dragSession = null;
            e.Pointer.Capture(null);
            e.Handled = true;
        }

        private void OnDocumentDragCaptureLost(object? sender, PointerCaptureLostEventArgs e)
        {
            _dragSession = null;
        }

        private async void OnDocumentCloseClick(object? sender, RoutedEventArgs e)
        {
            if (sender is not Control { DataContext: ModScanViewModel document }) return;

            if (document.SessionDirty)
            {
                SaveChangesWindow dialog = new(document.DocumentName);
                await dialog.ShowDialog(this);
                if (dialog.Choice is SaveChoice.Cancel) return;
                if (dialog.Choice is SaveChoice.Yes) SaveDocument(document, askPathWhenMissing: false);
                document.SessionDirty = false;
            }

            _shell.CloseDocument(document);
        }

        private async void OnWindowClosing(object? sender, CancelEventArgs e)
        {
            if (e.Cancel) return;

            List<ModScanViewModel> dirty = _shell.Documents.Where(d => d.SessionDirty).ToList();
            if (dirty.Count == 0)
            {
                _shell.PersistSettings();
                return;
            }

            e.Cancel = true;

            foreach (ModScanViewModel document in dirty)
            {
                SaveChangesWindow dialog = new(document.DocumentName);
                await dialog.ShowDialog(this);
                if (dialog.Choice is SaveChoice.Cancel) return;
                if (dialog.Choice is SaveChoice.Yes) SaveDocument(document, askPathWhenMissing: false);
                document.SessionDirty = false;
            }

            _shell.PersistSettings();
            Close();
        }


        private async void OnConnect(object? sender, RoutedEventArgs e)
        {
            if (Active is not { } document) return;

            ConnectionDetailsWindow dialog = new() { DataContext = document };
            await dialog.ShowDialog(this);

            if (!dialog.Confirmed) return;

            await document.ConnectCommand.ExecuteAsync(null);
            if (document.IsConnected) _shell.RememberConnection(document);
        }

        /// <summary>
        ///     Evidence hook for `--connection-details`: opens the Connection Details dialog on
        ///     the active document so a real-window capture can be taken without driving menus
        ///     (synthetic clicks on Avalonia menus do not reliably open owned dialogs).
        /// </summary>
        public void OpenConnectionDetailsForEvidence() => OnConnect(null, new RoutedEventArgs());


        private async void OnFileOpen(object? sender, RoutedEventArgs e) => await OpenDocumentAsync(null);

        private async Task OpenDocumentAsync(string? path)
        {
            if (path is null)
            {
                IReadOnlyList<IStorageFile> files = await StorageProvider.OpenFilePickerAsync(new Avalonia.Platform.Storage.FilePickerOpenOptions
                {
                    Title = ModCommon.Services.MenuConstants.FileOpen,
                    AllowMultiple = false,
                    FileTypeFilter = [ScanFileType()],
                });

                if (files.Count == 0) return;
                path = files[0].Path.LocalPath;
            }

            try
            {
                ScanDocumentState state = ModCommon.Services.DocumentFile.Load(path);
                ModScanViewModel document = _shell.NewDocumentCore();
                document.ApplyDocumentState(state);
                document.DocumentName = state.Name;
                document.FilePath = path;
                _shell.AddRecentFile(path);
                RebuildWindowListMenu();
            }
            catch (Exception ex)
            {
                await ShowError("Open failed", ex.Message);
            }
        }

        private async void OnFileSave(object? sender, RoutedEventArgs e)
        {
            if (Active is { } document) SaveDocument(document, askPathWhenMissing: true);
            await Task.CompletedTask;
        }

        private async void OnFileSaveAs(object? sender, RoutedEventArgs e)
        {
            if (Active is { } document) await SaveDocumentAsAsync(document);
        }

        private void SaveDocument(ModScanViewModel document, bool askPathWhenMissing)
        {
            if (string.IsNullOrWhiteSpace(document.FilePath))
            {
                if (askPathWhenMissing) _ = SaveDocumentAsAsync(document);
                return;
            }

            try
            {
                ModCommon.Services.DocumentFile.Save(document.FilePath, document.ToDocumentState());
                document.SessionDirty = false;
                _shell.AddRecentFile(document.FilePath);
            }
            catch (Exception ex)
            {
                _ = ShowError("Save failed", ex.Message);
            }
        }

        private async Task SaveDocumentAsAsync(ModScanViewModel document)
        {
            IStorageFile? file = await StorageProvider.SaveFilePickerAsync(new Avalonia.Platform.Storage.FilePickerSaveOptions
            {
                Title = ModCommon.Services.MenuConstants.FileSaveAs,
                SuggestedFileName = document.DocumentName,
                DefaultExtension = "modscan",
                FileTypeChoices = [ScanFileType()],
            });

            if (file is null) return;

            try
            {
                string path = file.Path.LocalPath;
                ModCommon.Services.DocumentFile.Save(path, document.ToDocumentState());
                document.FilePath = path;
                document.SessionDirty = false;
                _shell.AddRecentFile(path);
            }
            catch (Exception ex)
            {
                await ShowError("Save failed", ex.Message);
            }
        }


        private async void OnPrint(object? sender, RoutedEventArgs e) =>
            await _shell.PrintActiveDocumentAsync();

        private async void OnPrintSetup(object? sender, RoutedEventArgs e)
        {
            PrintSetupWindow dialog = new(new PrintSetupDialogViewModel(_shell.PrintOutputPath));
            await dialog.ShowDialog(this);
            if (dialog.Confirmed) _shell.SetPrintOutputPath(dialog.ViewModel.OutputPath);
        }

        private async Task<string?> PickPrintFileAsync(string suggestedName)
        {
            IStorageFile? file = await StorageProvider.SaveFilePickerAsync(new Avalonia.Platform.Storage.FilePickerSaveOptions
            {
                Title = MenuConstants.FilePrint,
                SuggestedFileName = suggestedName,
                DefaultExtension = "txt",
                FileTypeChoices =
                [
                    new Avalonia.Platform.Storage.FilePickerFileType("Text snapshot")
                    {
                        Patterns = ["*.txt"],
                    },
                ],
            });

            return file?.Path.LocalPath;
        }


        private async void OnViewConfigBackground(object? sender, RoutedEventArgs e) =>
            await EditColorAsync(MenuConstants.ViewConfigBackground, _shell.Appearance.BackgroundColor, _shell.SetBackgroundColor);

        private async void OnViewConfigForeground(object? sender, RoutedEventArgs e) =>
            await EditColorAsync(MenuConstants.ViewConfigForeground, _shell.Appearance.ForegroundColor, _shell.SetForegroundColor);

        private async void OnViewConfigStatus(object? sender, RoutedEventArgs e) =>
            await EditColorAsync(MenuConstants.ViewConfigStatus, _shell.Appearance.StatusColor, _shell.SetStatusColor);

        private async Task EditColorAsync(string title, string currentHex, Action<string> apply)
        {
            ColorConfigWindow dialog = new(title, currentHex);
            await dialog.ShowDialog(this);
            if (dialog.Confirmed && dialog.ResultColor is not null) apply(dialog.ResultColor);
        }

        private async void OnViewConfigFont(object? sender, RoutedEventArgs e)
        {
            FontConfigWindow dialog = new(_shell.Appearance.FontFamily, _shell.Appearance.FontSize);
            await dialog.ShowDialog(this);
            if (dialog.Confirmed && dialog.ResultFamily is not null)
                _shell.SetFont(dialog.ResultFamily, dialog.ResultSize);
        }


        private async void OnDataDefinition(object? sender, RoutedEventArgs e)
        {
            if (Active is not { } document) return;

            DisplayDefinitionWindow dialog = new(new DisplayDefinitionDialogViewModel(document));
            await dialog.ShowDialog(this);
        }


        private async void OnExtendedForceCoils(object? sender, RoutedEventArgs e)
        {
            if (Active is not { } document) return;

            ForceCoilsWindow dialog = new(new ForceCoilsDialogViewModel(document));
            await dialog.ShowDialog(this);
        }

        private async void OnExtendedPresetRegs(object? sender, RoutedEventArgs e)
        {
            if (Active is not { } document) return;

            PresetRegsWindow dialog = new(new PresetRegsDialogViewModel(document));
            await dialog.ShowDialog(this);
        }

        private async void OnExtendedMaskWrite(object? sender, RoutedEventArgs e)
        {
            if (Active is not { } document) return;

            MaskWriteWindow dialog = new(new MaskWriteDialogViewModel(document));
            await dialog.ShowDialog(this);
        }

        private async void OnExtendedUserMsg(object? sender, RoutedEventArgs e)
        {
            if (Active is not { } document) return;

            UserMsgWindow dialog = new(new UserMsgDialogViewModel(document));
            await dialog.ShowDialog(this);
        }

        private async void OnExtendedRunScript(object? sender, RoutedEventArgs e)
        {
            if (Active is not { } document) return;

            RunScriptWindow dialog = new(new RunScriptDialogViewModel(document));
            await dialog.ShowDialog(this);
        }

        /// <summary>
        ///     Text Capture 的文件选择器（测试注入）；null = 用 StorageProvider 的保存对话框。
        /// </summary>
        public Func<Task<string?>>? TextCaptureFilePicker { get; set; }

        private async void OnTextCapture(object? sender, RoutedEventArgs e)
        {
            if (Active is not { } document || document.TextCapture) return;

            string? path = TextCaptureFilePicker is not null
                ? await TextCaptureFilePicker()
                : await PickTextCaptureFileAsync();
            if (string.IsNullOrWhiteSpace(path)) return;

            document.StartTextCapture(path);
        }

        private void OnCaptureOff(object? sender, RoutedEventArgs e) =>
            Active?.StopTextCapture();

        private async Task<string?> PickTextCaptureFileAsync()
        {
            IStorageFile? file = await StorageProvider.SaveFilePickerAsync(new Avalonia.Platform.Storage.FilePickerSaveOptions
            {
                Title = ModCommon.Services.MenuConstants.SetupTextCapture,
                SuggestedFileName = "capture",
                DefaultExtension = "txt",
            });

            return file?.Path.LocalPath;
        }


        private async void OnAutoStartEnable(object? sender, RoutedEventArgs e) =>
            await _shell.EnableAutoStartCommand.ExecuteAsync(null);

        private void OnAutoStartDisable(object? sender, RoutedEventArgs e) =>
            _shell.DisableAutoStartCommand.Execute(null);

        private async void OnAutoStartSaveConfig(object? sender, RoutedEventArgs e) =>
            await _shell.SaveAutoStartConfigCommand.ExecuteAsync(null);

        private async void OnAutoStartRestoreNow(object? sender, RoutedEventArgs e) =>
            await _shell.RestoreNowCommand.ExecuteAsync(null);

        private async Task<string?> PickSaveFileAsync(string suggestedName, string extension, string typeLabel)
        {
            IStorageFile? file = await StorageProvider.SaveFilePickerAsync(new Avalonia.Platform.Storage.FilePickerSaveOptions
            {
                Title = ModCommon.Services.MenuConstants.AutoStartSaveConfig,
                SuggestedFileName = suggestedName,
                DefaultExtension = extension,
                FileTypeChoices =
                [
                    new Avalonia.Platform.Storage.FilePickerFileType(typeLabel)
                    {
                        Patterns = ["*." + extension],
                    },
                ],
            });

            return file?.Path.LocalPath;
        }

        private async Task<string?> PickOpenAutoStartFileAsync()
        {
            IReadOnlyList<IStorageFile> files = await StorageProvider.OpenFilePickerAsync(new Avalonia.Platform.Storage.FilePickerOpenOptions
            {
                Title = ModCommon.Services.MenuConstants.ConnectionAutoStart,
                AllowMultiple = false,
                FileTypeFilter =
                [
                    new Avalonia.Platform.Storage.FilePickerFileType("Auto-Start configuration")
                    {
                        Patterns = ["*" + ModCommon.Services.AutoStartConfigFile.Extension],
                    },
                ],
            });

            return files.Count == 0 ? null : files[0].Path.LocalPath;
        }

        private static Avalonia.Platform.Storage.FilePickerFileType ScanFileType() => new(
            "ModScan document")
        {
            Patterns = ["*" + ModCommon.Services.DocumentFile.ScanExtension],
        };

        private Task ShowError(string title, string message)
        {
            Window box = new()
            {
                Title = title,
                Width = 420,
                Height = 160,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Content = new TextBlock { Text = message, Margin = new Avalonia.Thickness(16), TextWrapping = Avalonia.Media.TextWrapping.Wrap },
            };
            return box.ShowDialog(this);
        }

        private void OnExit(object? sender, RoutedEventArgs e)
        {
            Close();
        }

        private void OnHelpTopics(object? sender, RoutedEventArgs e)
        {
            HelpTopicsWindow help = new();
            help.ShowDialog(this);
        }

        private void OnAbout(object? sender, RoutedEventArgs e)
        {
            AboutWindow about = new();
            about.ShowDialog(this);
        }
    }
}
