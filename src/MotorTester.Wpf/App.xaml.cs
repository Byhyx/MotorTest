using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using MotorTester.Core.Abstractions;
using MotorTester.Core.Settings;
using MotorTester.Infrastructure;
using MotorTester.Infrastructure.CanOpen;
using MotorTester.Infrastructure.Zlg;
using MotorTester.Wpf.ViewModels;

namespace MotorTester.Wpf;

public partial class App : Application
{
    private readonly ServiceProvider _services;

    public App()
    {
        var sc = new ServiceCollection();

        sc.AddSingleton<ISettingsService, JsonSettingsService>();
        sc.AddSingleton<ICanBus, ZlgCanBus>();
        sc.AddSingleton<ICanOpenRouter, CanOpenRouter>();
        sc.AddSingleton<INmtService, NmtService>();
        sc.AddSingleton<ISdoClient>(sp => new SdoClient(
            sp.GetRequiredService<ICanBus>(),
            sp.GetRequiredService<ICanOpenRouter>()));
        sc.AddSingleton<ITpdoConfigurator>(sp => new TpdoConfigurator(
            sp.GetRequiredService<ISdoClient>()));
        sc.AddSingleton<INodeManager, NodeManager>();
        sc.AddSingleton<IUiDispatcher, WpfDispatcher>();
        sc.AddSingleton<IMotorControllerFactory, MotorControllerFactory>();
        sc.AddSingleton<ConnectionViewModel>();
        sc.AddSingleton<RawFrameMonitorViewModel>();
        sc.AddSingleton<CanOpenDiagViewModel>();
        sc.AddSingleton<MotorControlViewModel>();
        sc.AddSingleton<MainViewModel>();
        sc.AddTransient<MainWindow>();

        _services = sc.BuildServiceProvider();
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var window = _services.GetRequiredService<MainWindow>();
        window.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _services.GetRequiredService<ICanBus>().Close();
        _services.Dispose();
        base.OnExit(e);
    }
}
