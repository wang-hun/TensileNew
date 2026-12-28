# Dialogs 模块导航

弹窗负责收集输入或展示状态，通过事件 / 返回值交还窗口协调；不在弹窗里建立 PLC 连接、操作采集队列或直接持久化产品状态。

| 工作流 | 文件 | 类 / 事件 | 上游与下游 |
|---|---|---|---|
| 启动等待 | `StartupWaitWindow.xaml.cs` | `StartupWaitWindow`、`BackgroundStartupWaitWindow` | 启动流程见 `../App.xaml.cs`；后台等待窗使用独立 STA Dispatcher |
| 连接失败 | `ConnectionErrorDialog.xaml.cs` | 网络探测请求事件 | 由 `MainWindow.Network` 接手 UAC 与 PLC 重连 |
| 工业相机掉线 | `CameraConnectionErrorDialog.xaml.cs` | 掉线提示与重新连接请求事件 | 由 `MainWindow` 调用 `VisionCameraPanel.ReconnectAsync()`；弹窗不直接创建或操作 SDK |
| PIN / 隐藏入口 | `SettingsPinDialog.xaml.cs`、`SettingsPinWindow.xaml.cs` | PIN 验证与事件透传 | `MainWindow.LogoImage_MouseLeftButtonDown()` 订阅；算法导入只调用离线服务 |
| 曲线设置 / 清理 | `ChartSettingsWindow.xaml.cs`、`CurveFilterWindow.xaml.cs`、`ClearPlotConfirmDialog.xaml.cs` | 设置值、用户确认 | 窗口传入对应 `LoadPlotController`，遵循 `../Services/AGENTS.md` |
| 公式2修正系数 | `../MainWindow.xaml`、`../MainWindow.xaml.cs`、`Reference2CorrectionFactorWindow.xaml(.cs)` | 主窗口“变量”页中的“设置α”按钮打开系数弹窗并返回确认值 | `VariableWindow` 仅显示变量列表；`MainWindow` 更新相机面板并通过设置模型保存到 `Setting.json` |
| 配方确认 / 命名 | `RecipeConfirmDialog.xaml.cs`、`RecipeNameDialog.xaml.cs` | 确认 / 命名结果事件 | MainWindow 交给 `MainViewModel` 执行写入 |
| 位移二段速配方 | `../DisplacementTwoStageSpeedDialog.xaml`、`../DisplacementTwoStageSpeedDialog.xaml.cs` | 配方名称、切换位移、切换后速度输入校验并返回 `RecipeModel` | 只复用当前配方普通参数并设置 `IsTwoStageSpeed`、`TwoStageSwitchDistance`、`SecondStageSpeed`；固定窗口内完整显示三项输入、错误文本和按钮；不操作 PLC、采集队列或直接持久化；旧确认式窗口不进入运行路径 |
| 相机选择 | `CameraSelectionWindow.xaml.cs` | 设备选择事件 | MainWindow 交给 `CameraCaptureService` |
| 回放和数据 | `LoadDataWindow.xaml.cs`、`PlotWindow.xaml.cs`、`VariableWindow.xaml.cs` | 展示 / 用户交互 | 数据源分别由 TrialDataStore、LoadPlotController、DataAqc 提供；变量独立窗与主变量页复用 MainWindow 提供的列表，其中包含只读的相机品牌和型号信息 |

新增或修改弹窗时保留 HandyControl / WPF 方式，不添加装饰性主题边框；布局遵守根 `AGENTS.md` 尺寸核算规则。
