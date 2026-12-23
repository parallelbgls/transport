using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using ModScanSharp.Views;

namespace ModScanSharp
{
    public partial class App : Application
    {
        public override void Initialize()
        {
            AvaloniaXamlLoader.Load(this);
        }

        public override void OnFrameworkInitializationCompleted()
        {
            if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            {
                ModScanWindow window = new ModScanWindow();
                desktop.MainWindow = window;

                int documents = DocumentCount(desktop.Args);
                for (int i = 1; i < documents; i++) window.Shell.NewDocumentCommand.Execute(null);

                if (Endpoint(desktop.Args) is { } endpoint && window.Shell.ActiveDocument is { } active)
                {
                    active.UseTcp = true;
                    active.Host = endpoint.host;
                    active.PortText = endpoint.port.ToString();
                    active.QuickConnectCommand.Execute(null);
                }

                if (desktop.Args?.Contains("--connection-details") == true)
                {
                    window.Opened += (_, _) => window.OpenConnectionDetailsForEvidence();
                }
            }

            base.OnFrameworkInitializationCompleted();
        }

        private static int DocumentCount(string[]? args)
        {
            if (args is null) return 1;
            for (int i = 0; i + 1 < args.Length; i++)
                if (args[i] == "--documents" && int.TryParse(args[i + 1], out int count))
                    return Math.Clamp(count, 1, 9);
            return 1;
        }

        private static (string host, int port)? Endpoint(string[]? args)
        {
            if (args is null) return null;
            for (int i = 0; i + 1 < args.Length; i++)
            {
                if (args[i] != "--connect") continue;
                string[] parts = args[i + 1].Split(':');
                if (parts.Length == 2 && int.TryParse(parts[1], out int port)) return (parts[0], port);
            }

            return null;
        }
    }
}
