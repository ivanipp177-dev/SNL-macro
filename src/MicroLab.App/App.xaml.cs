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
            _services?.GetService<ILogger<App>>()?.LogCritical(args.Exception, "Unhandled UI exception");
            MessageBox.Show(args.Exception.Message, "SNL-macro — ошибка", MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
        };

        var demoAccount = _accessControl.GetAccounts().First(account => account.Role == AccessRole.Demo);
        var identity = _accessControl.Authenticate(demoAccount.Id, password: null);
        if (identity is null)
        {
            var login = new LoginWindow(_accessControl);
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
        services.AddSingleton<IMicroscopeMethod, KohlerIlluminationMethod>();
        services.AddSingleton<IMethodCatalog, MethodCatalog>();
        services.AddSingleton<MainViewModel>();
        services.AddSingleton<MainWindow>();
        _services = services.BuildServiceProvider();

        var window = _services.GetRequiredService<MainWindow>();
        MainWindow = window;
        window.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _services?.Dispose();
        base.OnExit(e);
    }
}
