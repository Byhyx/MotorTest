# 日志功能说明

## 日志配置

- **框架**: Serilog + Microsoft.Extensions.Logging
- **日志目录**: `logs/`
- **文件命名**: `motor-tester-{Date}.log`（按日期滚动）
- **保留期限**: 30天
- **控制台输出**: Debug模式启用

## 日志级别

- **Debug**: 调试信息（RPDO配置详情、任务获取/释放）
- **Information**: 关键操作（CAN连接/断开、PDO配置成功、任务强制释放）
- **Warning**: 警告信息（PDO配置超时）
- **Error**: 错误信息（连接失败、SDO超时、发送失败、异常捕获）

## 已记录的关键点

### CAN总线层 (ZlgCanBus)
- 设备打开/关闭
- 发送失败
- 分发异常

### SDO通信 (SdoClient)
- 读写超时

### PDO配置 (RpdoConfigurator)
- COB-ID读取
- 禁用/使能操作

### 节点管理 (NodeWorkspaceManager)
- PDO配置流程（超时、重试、成功/失败）

### 并发控制 (NodeCommandBroker)
- 任务获取成功/失败（含冲突来源）
- 任务释放
- 强制释放所有任务

### 连接管理 (ConnectionViewModel)
- CAN总线连接操作

### UI层 (TrendChartView)
- 图表刷新异常

## 日志格式

```
2026-03-17 14:21:35.123 [INF] MotorTester.Infrastructure.Zlg.ZlgCanBus - 正在打开CAN设备 DevIndex=0 Channel=0 BaudRate=Baud500K
2026-03-17 14:21:35.456 [INF] MotorTester.Infrastructure.Zlg.ZlgCanBus - CAN设备已成功打开 DevIndex=0 Channel=0
2026-03-17 14:21:36.789 [DBG] MotorTester.Wpf.Concurrency.NodeCommandBroker - 任务获取成功 NodeId=0x01 Owner=MotorControl Kind=Write
2026-03-17 14:21:37.012 [ERR] MotorTester.Infrastructure.CanOpen.SdoClient - SDO读取超时 NodeId=0x01 Index=0x6040 SubIndex=0x00
```

## 查看日志

日志文件位于应用程序目录的 `logs/` 子目录下，可使用任何文本编辑器查看。
