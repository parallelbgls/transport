using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using ModCommon.Services;
using ModSimSharp.ViewModels;

namespace ModSimSharp.Views
{
    /// <summary>
    ///     Shell window of the ModSim replica (P3/P4: multiple documents, ONE slave server).
    ///     Menu + MDI client area + status bar live here; each open document is a child
    ///     window hosting its own <see cref="ModSimDocumentView"/>.
    /// </summary>
    public partial class ModSimWindow : Window
    {
        private readonly ModSimShellViewModel _shell;
        private readonly Dictionary<ModSimViewModel, string> _documentPaths = [];

        public ModSimWindow()
        {
            InitializeComponent();
            _shell = new ModSimShellViewModel();
            DataContext = _shell;

            _shell.Documents.CollectionChanged += OnDocumentsChanged;
            RebuildWindowListMenu();

            Closing += OnWindowClosing;
            SizeChanged += OnWindowSizeChanged;

            _shell.TestConfigSaveFilePicker = PickSaveTestConfigAsync;
            _shell.TestConfigOpenFilePicker = PickOpenTestConfigAsync;
            _shell.PrintFilePicker = PickPrintFileAsync;
        }

        /// <summary>Exposed for the headless smoke tests (they drive the shell).</summary>
        public ModSimShellViewModel Shell => _shell;

        private ModSimViewModel? Active => _shell.ActiveDocument;

        private void OnWindowSizeChanged(object? sender, SizeChangedEventArgs e)
        {
            if (MdiHost.Bounds.Width > 0) _shell.HostWidth = MdiHost.Bounds.Width;
            if (MdiHost.Bounds.Height > 0) _shell.HostHeight = MdiHost.Bounds.Height;
        }


        private void OnDocumentsChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            foreach (ModSimViewModel document in e.OldItems ?? System.Array.Empty<ModSimViewModel>())
                document.PropertyChanged -= OnDocumentPropertyChanged;

            foreach (ModSimViewModel document in e.NewItems ?? System.Array.Empty<ModSimViewModel>())
                document.PropertyChanged += OnDocumentPropertyChanged;

            RebuildWindowListMenu();
        }

        private void OnDocumentPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(ModSimViewModel.DocumentName) or nameof(ModSimViewModel.IsActiveDocument))
                RebuildWindowListMenu();
        }

        private void RebuildWindowListMenu()
        {
            WindowListMenu.Items.Clear();
            for (int i = 0; i < _shell.Documents.Count; i++)
            {
                ModSimViewModel document = _shell.Documents[i];
                WindowListMenu.Items.Add(new MenuItem
                {
                    Header = (i + 1) + " " + document.DocumentName,
                    ToggleType = MenuItemToggleType.Radio,
                    IsChecked = ReferenceEquals(document, _shell.ActiveDocument),
                    Command = _shell.ActivateDocumentCommand,
                    CommandParameter = document,
                });
            }
        }

        private void OnDocumentTitlePressed(object? sender, PointerPressedEventArgs e)
        {
            if (sender is Control { DataContext: ModSimViewModel document })
                _shell.ActiveDocument = document;
        }

        private void OnDocumentCloseClick(object? sender, RoutedEventArgs e)
        {
            if (sender is not Control { DataContext: ModSimViewModel document }) return;
            _shell.CloseDocument(document);
        }

        private void OnWindowClosing(object? sender, CancelEventArgs e)
        {
            if (e.Cancel) return;
            if (_shell.IsRunning) _ = _shell.StopServerAsync();
        }


        private async void OnConnectTcpServer(object? sender, RoutedEventArgs e)
        {
            if (_shell.IsRunning) return;

            SelectServicePortWindow dialog = new SelectServicePortWindow();
            await dialog.ShowDialog(this);

            if (dialog.Confirmed)
            {
                bool started = await _shell.StartServerAsync(dialog.Port);
                RebuildWindowListMenu();
                if (!started)
                {
                    await ShowMessage(ClassicText.ModSimTitle, _shell.StatusText);
                }
            }
        }

        private void OnStatus(object? sender, RoutedEventArgs e)
        {
            ConnectionStatusCountersWindow dialog = new(new ConnectionStatusCountersViewModel(_shell.Engine));
            dialog.ShowDialog(this);
        }

        private Task ShowMessage(string title, string message)
        {
            Window box = new()
            {
                Title = title,
                Width = 380,
                Height = 150,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                CanResize = false,
                Content = new TextBlock
                {
                    Text = message,
                    Margin = new Avalonia.Thickness(16),
                    TextWrapping = Avalonia.Media.TextWrapping.Wrap,
                },
            };
            return box.ShowDialog(this);
        }


        private async void OnFileOpen(object? sender, RoutedEventArgs e)
        {
            IReadOnlyList<IStorageFile> files = await StorageProvider.OpenFilePickerAsync(new Avalonia.Platform.Storage.FilePickerOpenOptions
            {
                Title = MenuConstants.FileOpen,
                AllowMultiple = false,
                FileTypeFilter = [SimFileType()],
            });
            if (files.Count == 0) return;

            try
            {
                string path = files[0].Path.LocalPath;
                ScanDocumentState state = DocumentFile.Load(path);
                ModSimViewModel document = _shell.NewDocumentCore();
                document.ApplyDocumentState(state);
                document.DocumentName = state.Name;
                _documentPaths[document] = path;
            }
            catch (Exception ex)
            {
                await ShowMessage("Open failed", ex.Message);
            }
        }

        private async void OnFileSave(object? sender, RoutedEventArgs e)
        {
            if (Active is not { } document) return;
            if (!_documentPaths.TryGetValue(document, out string? path))
            {
                await SaveDocumentAsAsync(document);
                return;
            }

            try
            {
                DocumentFile.Save(path, document.ToDocumentState());
            }
            catch (Exception ex)
            {
                await ShowMessage("Save failed", ex.Message);
            }
        }

        private async void OnFileSaveAs(object? sender, RoutedEventArgs e)
        {
            if (Active is { } document) await SaveDocumentAsAsync(document);
        }

        private async Task SaveDocumentAsAsync(ModSimViewModel document)
        {
            IStorageFile? file = await StorageProvider.SaveFilePickerAsync(new Avalonia.Platform.Storage.FilePickerSaveOptions
            {
                Title = MenuConstants.FileSaveAs,
                SuggestedFileName = document.DocumentName,
                DefaultExtension = "modsim",
                FileTypeChoices = [SimFileType()],
            });
            if (file is null) return;

            try
            {
                string path = file.Path.LocalPath;
                DocumentFile.Save(path, document.ToDocumentState());
                _documentPaths[document] = path;
            }
            catch (Exception ex)
            {
                await ShowMessage("Save failed", ex.Message);
            }
        }

        private static Avalonia.Platform.Storage.FilePickerFileType SimFileType() => new("ModSim document")
        {
            Patterns = ["*" + DocumentFile.SimExtension],
        };

        private void OnExit(object? sender, RoutedEventArgs e) => Close();


        private async void OnPrintPreview(object? sender, RoutedEventArgs e)
        {
            if (Active is not { } document) return;

            PrintPreviewWindow preview = new(document.RenderPrintPreviewText());
            await preview.ShowDialog(this);
        }


        private async void OnPrint(object? sender, RoutedEventArgs e) =>
            await _shell.PrintActiveDocumentAsync();

        private void OnPrintSetup(object? sender, RoutedEventArgs e)
        {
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


        private async void OnSaveTestConfig(object? sender, RoutedEventArgs e)
        {
            bool saved = await _shell.SaveTestConfigAsync();
            if (!saved && _shell.LastTestConfigError is not null)
                await ShowMessage(MenuConstants.TestConfigSaveFailedTitle, _shell.LastTestConfigError);
        }

        private async void OnRestoreTestConfig(object? sender, RoutedEventArgs e)
        {
            bool restored = await _shell.RestoreTestConfigAsync();
            if (!restored && _shell.LastTestConfigError is not null)
                await ShowMessage(MenuConstants.TestConfigRestoreFailedTitle, _shell.LastTestConfigError);
        }

        private async Task<string?> PickSaveTestConfigAsync(string suggestedName)
        {
            IStorageFile? file = await StorageProvider.SaveFilePickerAsync(new Avalonia.Platform.Storage.FilePickerSaveOptions
            {
                Title = MenuConstants.TestConfigDialogTitle,
                SuggestedFileName = suggestedName,
                DefaultExtension = "modsimtest",
                FileTypeChoices = [TestConfigFileType()],
            });
            return file?.Path.LocalPath;
        }

        private async Task<string?> PickOpenTestConfigAsync()
        {
            IReadOnlyList<IStorageFile> files = await StorageProvider.OpenFilePickerAsync(new Avalonia.Platform.Storage.FilePickerOpenOptions
            {
                Title = MenuConstants.TestConfigDialogTitle,
                AllowMultiple = false,
                FileTypeFilter = [TestConfigFileType()],
            });
            return files.Count == 0 ? null : files[0].Path.LocalPath;
        }

        private static Avalonia.Platform.Storage.FilePickerFileType TestConfigFileType() => new("ModSim test configuration")
        {
            Patterns = ["*" + TestConfigFile.Extension],
        };

        private void OnHelpTopics(object? sender, RoutedEventArgs e)
        {
            HelpLaunchFailedWindow dialog = new();
            dialog.ShowDialog(this);
        }

        private void OnAbout(object? sender, RoutedEventArgs e)
        {
            AboutWindow about = new();
            about.ShowDialog(this);
        }
    }
}
