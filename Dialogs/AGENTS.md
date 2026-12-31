# Dialogs 模块导航

弹窗负责收集输入或展示状态，通过事件 / 返回值交还窗口协调；不在弹窗里建立 PLC 连接、操作采集队列或直接持久化产品状态。

| 工作流 | 文件 | 类 / 事件 | 上游与下游 |
|---|---|---|---|
| 启动等待 | `StartupWaitWindow.xaml.cs` | `StartupWaitWindow`、`BackgroundStartupWaitWindow` | 启动流程见 `../App.xaml.cs`；后台等待窗使用独立 STA Dispatcher |
| 连接失败 | `ConnectionErrorDialog.xaml.cs` | 网络探测请求事件 | 由 `MainWindow.Network` 接手 UAC 与 PLC 重连 |
| 工业相机掉线 | `VisionCameraConnectionErrorDialog.xaml.cs` | 掉线提示与重新连接请求 | MainWindow 展示；按钮只请求主窗调用 `VisionCameraPanel.ReconnectAsync()`，弹窗不直接操作 SDK |
| PIN / 隐藏入口 | `SettingsPinDialog.xaml.cs`、`SettingsPinWindow.xaml.cs` | PIN 验证与事件透传 | `MainWindow.LogoImage_MouseLeftButtonDown()` 订阅；算法导入只调用离线服务 |
| 曲线设置 / 清理 | `ChartSettingsWindow.xaml.cs`、`CurveFilterWindow.xaml.cs`、`ClearPlotConfirmDialog.xaml.cs` | 设置值、用户确认 | 窗口传入对应 `LoadPlotController`，遵循 `../Services/AGENTS.md` |
| 配方确认 / 命名 | `RecipeConfirmDialog.xaml.cs`、`RecipeNameDialog.xaml.cs` | 确认 / 命名结果事件 | MainWindow 交给 `MainViewModel` 执行写入 |
| 位移触发二段速 | `../DisplacementTwoStageSpeedDialog.xaml`、`.xaml.cs` | 配方名称、切换位移、切换后速度 | 复用当前配方的一套共享参数；窗口内中文校验并返回新格式配方，不操作 PLC。旧 `../TwoStageSpeedDialog` 与 `../TwoStageConfirmationWindow` 仅保留源码，不进入运行路径 |
| 相机选择 | `CameraSelectionWindow.xaml.cs` | 设备选择事件 | MainWindow 交给 `CameraCaptureService` |
| 视觉缺陷结果 | `VisionDefectWindow.xaml`、`VisionDefectWindow.xaml.cs` | `ShowResult(imagePath, annotations)`、`SetRingInnerDiameter()`、`SetRingMeasurements()` | 显示指定 BMP 并叠加原图像素坐标框；尺寸区只在同一行以统一字号显示圆环内直径、圆环外直径、厚度，数值保留两位小数并使用 mm 单位；厚度为显示外径与显示内径之差的一半，中间计算量不在弹窗显示；滚轮缩放、拖动和平移由 `ZoomableImageViewport` 处理；窗口不调用检测 API 或 PLC，当前 TCP stop 消息不能提供标注框 |
| 回放和数据 | `LoadDataWindow.xaml.cs`、`PlotWindow.xaml.cs`、`VariableWindow.xaml.cs` | 展示 / 用户交互 | 数据源分别由 TrialDataStore、LoadPlotController、DataAqc 提供；主变量页与独立变量窗口共用 `VariableDisplayItems`，其中附加只读相机品牌和型号行，不修改 PLC 变量集合 |
| 视觉设置 | `VisionDebugSettingsWindow.cs`、`VariableWindow.xaml.cs` | `ShowVisionDebugSettings()` | 主变量页 / 独立变量窗口打开；弹窗收集配置，包括“外推外径系数K”和“内推内径系数S”，主窗口负责持久化、识别软件重连及应用圆心调试状态 |
| 测量校准 | `MeasurementCalibrationWindow.xaml`、`MeasurementCalibrationWindow.xaml.cs` | `GetCoefficients_Click()`、`Calculate_Click()`、`Apply_Click()` | 设置页打开；内径、外径列的表头、输入值和只读结果共用右对齐基准，表格使用主题色及横向分隔线；获取按钮只填当前参数，直径由用户输入；错误提示按需占一行；获取和应用按钮右边缘对齐，计算和应用同高；修改输入后需重新计算，只有应用才把调整后的 K/S 交给主窗口持久化 |

新增或修改弹窗时保留 HandyControl / WPF 方式，不添加装饰性主题边框；布局遵守根 `AGENTS.md` 尺寸核算规则。
