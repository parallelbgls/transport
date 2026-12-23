using System.Globalization;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using ModSimSharp.Views;

namespace ModSimSharp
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
                ModSimWindow window = new ModSimWindow();
                desktop.MainWindow = window;

                int documents = DocumentCount(desktop.Args);
                for (int i = 1; i < documents; i++) window.Shell.NewDocumentCommand.Execute(null);

                if (FlagInt(desktop.Args, "--address") is { } address)
                    window.Shell.Documents[0].AddressText = address.ToString("D4", CultureInfo.InvariantCulture);
                if (FlagInt(desktop.Args, "--length") is { } length)
                    window.Shell.Documents[0].LengthText = length.ToString(CultureInfo.InvariantCulture);

                if (ListenPort(desktop.Args) is { } port) _ = window.Shell.StartServerAsync(port);
            }

            base.OnFrameworkInitializationCompleted();
        }

        private static int DocumentCount(string[]? args) => FlagInt(args, "--documents") is { } count
            ? Math.Clamp(count, 1, 9)
            : 1;

        private static int? FlagInt(string[]? args, string flag)
        {
            if (args is null) return null;
            for (int i = 0; i + 1 < args.Length; i++)
                if (args[i] == flag && int.TryParse(args[i + 1], out int value))
                    return value;
            return null;
        }

        private static int? ListenPort(string[]? args)
        {
            if (args is null) return null;
            for (int i = 0; i + 1 < args.Length; i++)
                if (args[i] == "--listen" && int.TryParse(args[i + 1], out int port))
                    return port;
            return null;
        }
    }
}
