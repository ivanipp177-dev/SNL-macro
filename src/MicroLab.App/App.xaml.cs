using System.IO;
using System.Windows;
using MicroLab.Camera.Simulated;
using MicroLab.Camera.ToupTek;
using MicroLab.Capture;
using MicroLab.Calibration;
using MicroLab.Core;
using MicroLab.Recording;
using MicroLab.Session;
using MicroLab.Methods.Abstractions;
using MicroLab.Methods.Demo;
using MicroLab.Hardware.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace MicroLab.App;

public partial class App : Application
{
    private ServiceProvider? _services;
    private AccessControlStore? _accessControl;
    private AuthenticatedIdentity? _currentIdentity;
    private bool _simulatedCamera;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        _simulatedCamera = e.Args.Any(a => a.Equals("--sim", StringComparison.OrdinalIgnoreCase));
        ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown;
        _accessControl = new AccessControlStore();
        DispatcherUnhandledException += (_, args) =>
        {
            LogGlobalError("Unhandled UI exception", args.Exception);
            MessageBox.Show(args.Exception.Message, "nView-macro — ошибка", MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            LogGlobalError("Unhandled process exception", args.ExceptionObject as Exception
                ?? new InvalidOperationException(args.ExceptionObject?.ToString() ?? "Unknown fatal exception"));
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            LogGlobalError("Unobserved task exception", args.Exception);
            args.SetObserved();
        };

        IReadOnlyList<AccountSummary> accounts = _accessControl.GetAccounts();
        AccountSummary demoAccount = accounts.First(account => account.Role == AccessRole.Demo);
        string? lastAccountId = LastLoginStore.Load();
        AccountSummary? lastAccount = accounts.FirstOrDefault(account =>
            string.Equals(account.Id, lastAccountId, StringComparison.OrdinalIgnoreCase));

        AuthenticatedIdentity? identity = null;
        if (lastAccount is null || lastAccount.Role == AccessRole.Demo)
        {
            // Preserve the current one-click Demo startup unless a non-Demo account was last used.
            identity = _accessControl.Authenticate(lastAccount?.Id ?? demoAccount.Id, password: null);
        }
        if (identity is null)
        {
            // A regular account is remembered only as the selected account. Its password is
            // still required, and no credential/token is persisted.
            var login = new LoginWindow(_accessControl, lastAccount?.Id ?? demoAccount.Id);
            if (login.ShowDialog() != true || login.Identity is not { } selectedIdentity)
            {
                Shutdown();
                return;
            }
            identity = selectedIdentity;
        }
        OpenMainWindow(identity);
        ShutdownMode = System.Windows.ShutdownMode.OnMainWindowClose;
    }

    internal void SwitchUser(Window owner)
    {
        if (_accessControl is null) return;
        var login = new LoginWindow(_accessControl, _currentIdentity?.Id) { Owner = owner };
        if (login.ShowDialog() != true || login.Identity is not { } identity) return;
        if (string.Equals(identity.Id, _currentIdentity?.Id, StringComparison.OrdinalIgnoreCase)) return;

        ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown;
        owner.Close();
        _services?.Dispose();
        _services = null;
        OpenMainWindow(identity);
        ShutdownMode = System.Windows.ShutdownMode.OnMainWindowClose;
    }

    private void OpenMainWindow(AuthenticatedIdentity identity)
    {
        _currentIdentity = identity;
        LastLoginStore.Save(identity.Id);
        var services = new ServiceCollection();
        services.AddLogging(builder =>
        {
            builder.SetMinimumLevel(LogLevel.Information);
            builder.AddProvider(new FileLoggerProvider(Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SNL-macro", "Logs")));
        });
        // Подключение модулей. Новый функционал = новая библиотека + строка здесь.
        services.AddModule<ToupTekCameraModule>();
        if (_simulatedCamera) services.AddModule<SimulatedCameraModule>();
        services.AddModule<RecordingModule>();
        services.AddModule<CaptureModule>();
        services.AddModule<CalibrationModule>();
        services.AddSingleton<SessionService>();
        services.AddSingleton(_accessControl!);
        services.AddSingleton(identity);
        services.AddSingleton<IHardwareActionAdapter, ManualHardwareActionAdapter>();
        services.AddSingleton<IMethodCatalog, MethodCatalog>();
        services.AddSingleton<MainViewModel>();
        services.AddSingleton<MainWindow>();
        _services = services.BuildServiceProvider();

        var window = _services.GetRequiredService<MainWindow>();
        MainWindow = window;
        window.Show();
    }

    private void LogGlobalError(string context, Exception exception)
    {
        try { _services?.GetService<ILogger<App>>()?.LogCritical(exception, "{ErrorContext}", context); }
        catch { }
        try
        {
            string directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "SNL-macro", "Logs");
            Directory.CreateDirectory(directory);
            File.AppendAllText(Path.Combine(directory, "unhandled-errors.log"),
                $"[{DateTimeOffset.Now:O}] {context}{Environment.NewLine}{exception}{Environment.NewLine}{Environment.NewLine}");
        }
        catch { }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _services?.Dispose();
        base.OnExit(e);
    }
}
