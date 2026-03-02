using System.IO;
using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using MotorTester.Core.Abstractions;
using MotorTester.Core.Mileage;
using MotorTester.Core.Parameters;
using MotorTester.Core.Settings;
using MotorTester.Infrastructure;
using MotorTester.Infrastructure.CanOpen;
using MotorTester.Infrastructure.Modbus;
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
        sc.AddSingleton<IModbusClient, ModbusRtuClient>();
        // PowerCycleViewModel 使用独立的 Modbus 实例，避免与测功机设置共用串口
        sc.AddSingleton<PowerCycleViewModel>(sp => new PowerCycleViewModel(
            sp.GetRequiredService<IMotorControllerFactory>(),
            sp.GetRequiredService<ICanOpenRouter>(),
            new ModbusRtuClient(),
            sp.GetRequiredService<IUiDispatcher>()));
        sc.AddSingleton<ConnectionViewModel>();
        sc.AddSingleton<RawFrameMonitorViewModel>();
        sc.AddSingleton<CanOpenDiagViewModel>();
        sc.AddSingleton<MotorControlViewModel>();
        sc.AddSingleton<ParameterService>();
        sc.AddSingleton<ParameterViewModel>();
        sc.AddSingleton<MileageRepository>(sp =>
            new MileageRepository(Path.Combine(AppContext.BaseDirectory, "kilometer.csv")));
        sc.AddSingleton<TrendChartViewModel>();
        sc.AddSingleton<ModbusViewModel>();
        sc.AddSingleton<TestSequenceViewModel>();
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
        _services.GetRequiredService<TrendChartViewModel>().SaveMileage();
        _services.GetRequiredService<ICanBus>().Close();
        _services.Dispose();
        base.OnExit(e);
    }
}
