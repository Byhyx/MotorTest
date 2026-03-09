# PDO配置功能实现总结

## 已完成的工作

### 1. 新增文件
- `src/MotorTester.Core/Abstractions/IRpdoConfigurator.cs` - RPDO配置器接口
- `src/MotorTester.Infrastructure/CanOpen/RpdoConfigurator.cs` - RPDO配置器实现
- `src/MotorTester.Wpf/ViewModels/PdoConfigViewModel.cs` - PDO配置ViewModel
- `src/MotorTester.Wpf/Views/PdoConfigDialog.xaml` - PDO配置对话框UI
- `src/MotorTester.Wpf/Views/PdoConfigDialog.xaml.cs` - 对话框代码后台
- `src/MotorTester.Wpf/pdo_mappable_objects.csv` - 可映射对象字典CSV

### 2. 修改文件
- `src/MotorTester.Wpf/Views/ParameterView.xaml` - 添加"PDO配置"按钮
- `src/MotorTester.Wpf/Views/ParameterView.xaml.cs` - 添加打开对话框事件
- `src/MotorTester.Wpf/ViewModels/ParameterViewModel.cs` - 添加依赖注入和打开命令
- `src/MotorTester.Wpf/ViewModels/NodeWorkspaceManager.cs` - 添加依赖注入
- `src/MotorTester.Wpf/App.xaml.cs` - 注册RPDO配置器
- `src/MotorTester.Wpf/MotorTester.Wpf.csproj` - 添加CSV文件配置

## 功能特性

1. **支持TPDO和RPDO配置**：各4路通道
2. **对话框界面**：左侧显示可映射对象，右侧显示PDO通道配置
3. **传输模式**：支持同步模式（配置帧数）和异步模式（配置时间间隔）
4. **读取当前配置**：可从电机读取当前PDO配置状态
5. **配置失败处理**：失败时清空该路配置并提示用户重新配置
6. **CSV动态加载**：可映射对象从CSV文件加载

## 使用方法

1. 在参数管理Tab中点击"PDO配置"按钮
2. 左侧选择要映射的对象
3. 右侧选择目标PDO通道（TPDO或RPDO）
4. 点击"添加到选中通道"
5. 配置传输模式和参数
6. 点击"应用配置"下发到电机

## 注意事项

- 每个PDO通道最多支持8个映射
- PDO映射总长度不能超过64位
- 需要关闭正在运行的应用程序后重新构建
