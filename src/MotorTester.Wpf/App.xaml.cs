using System.IO;
using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using MotorTester.Core.Abstractions;
using MotorTester.Core.Configuration;
using MotorTester.Core.Firmware;
using MotorTester.Core.Mileage;
using MotorTester.Core.MultiNode;
using MotorTester.Core.Parameters;
using MotorTester.Core.Settings;
using MotorTester.Infrastructure;
using MotorTester.Infrastructure.CanOpen;
using MotorTester.Infrastructure.Modbus;
using MotorTester.Infrastructure.Zlg;
using MotorTester.Wpf.Concurrency;
using MotorTester.Wpf.ViewModels;

namespace MotorTester.Wpf;

public partial class App : Application
{
    private readonly ServiceProvider _services;

    public ServiceProvider Services => _services;

    public App()
    {
        var sc = new ServiceCollection();

        sc.AddSingleton<ISettingsService, YamlSettingsService>();
        sc.AddSingleton(sp =>
        {
            var settings = sp.GetRequiredService<ISettingsService>();
            return settings.Current.ProtocolTimings;
        });
        sc.AddSingleton<ICanBus, ZlgCanBus>();
        sc.AddSingleton<IModbusClient, ModbusRtuClient>();
        sc.AddSingleton<ICanOpenRouter, CanOpenRouter>();
        sc.AddSingleton<INmtService, NmtService>();
        sc.AddSingleton<ISdoClient>(sp => new SdoClient(
            sp.GetRequiredService<ICanBus>(),
            sp.GetRequiredService<ICanOpenRouter>()));
        sc.AddSingleton<ITpdoConfigurator>(sp => new TpdoConfigurator(
            sp.GetRequiredService<ISdoClient>()));
        sc.AddSingleton<IRpdoConfigurator>(sp => new RpdoConfigurator(
            sp.GetRequiredService<ISdoClient>()));
        sc.AddSingleton<INodeManager, NodeManager>();
        sc.AddSingleton<IUiDispatcher, WpfDispatcher>();
        sc.AddSingleton<IMotorControllerFactory, MotorControllerFactory>();

        sc.AddSingleton<INodeExecutionPolicy, NodeExecutionPolicy>();
        sc.AddSingleton<INodeCommandBroker, NodeCommandBroker>();

        sc.AddSingleton<IMultiNodeCoordinator, MultiNodeCoordinator>();

        sc.AddSingleton<FirmwareUpdateService>();

        sc.AddSingleton<ParameterService>();
        sc.AddSingleton<MileageRepository>(_ =>
            new MileageRepository(Path.Combine(AppContext.BaseDirectory, "kilometer.csv")));

        sc.AddSingleton<ConnectionViewModel>();
        sc.AddSingleton<CommunicationSettingsViewModel>();
        sc.AddSingleton<RawFrameMonitorViewModel>();
        sc.AddSingleton<CanOpenDiagViewModel>();
        sc.AddSingleton<INodeWorkspaceManager, NodeWorkspaceManager>();
        sc.AddSingleton<MultiNodeLinkageViewModel>();
        sc.AddSingleton<MainViewModel>();
        sc.AddTransient<MainWindow>();

        _services = sc.BuildServiceProvider();
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var csvPath = Path.Combine(AppContext.BaseDirectory, "parameters.csv");
        try
        {
            ParameterRegistry.LoadFromCsv(csvPath);
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                $"无法加载参数表文件，程序将退出。\n\n{ex.Message}",
                "参数表加载失败",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(1);
            return;
        }

        var window = _services.GetRequiredService<MainWindow>();
        window.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _services.GetRequiredService<INodeWorkspaceManager>().SaveAllMileage();
        _services.GetRequiredService<ICanBus>().Close();
        _services.Dispose();
        base.OnExit(e);
    }
}
