# MainWindow 模块导航

本目录包含 `MainWindow` 的 partial 实现。所有 partial 仍属于同一个 WPF 窗口并共享状态，不代表已解耦成独立服务；新增业务逻辑前优先判断是否可放入 `MainViewModel` 或 `Services/`，不要继续把不相关职责塞进窗口。

## 流程与定位

| 流程 | 文件 | 类 / 函数 | 依赖与边界 |
|---|---|---|---|
| 窗口装配、启动、关闭 | `../MainWindow.xaml.cs` | `MainWindow()`、`Window_Loaded()`、`Window_Closing()`、`RunShutdownCleanup()` | 窗口协调入口；启动前置检查在 `../App.xaml.cs` 的 `Application_Startup()` |
| 窗口外观 | `../MainWindow.xaml.cs` | `OnSourceInitialized()`、`ConfigureWindowChrome()` | DPI / Win32 chrome；保持自包含发布路径兼容 |
| 识别程序宿主 | `../RingInspectHostWindow.cs`、`../Services/RingInspectHostService.cs` | 新视觉启用时启动隐藏、顶栏识别按钮、最小化隐藏 | 子窗体通过本进程 HWND 容器内嵌外置 WPF HWND；ECS 主窗口 Loaded 后建立 Owner；宿主无任务栏图标、不提供关闭按钮，标题 / 图标取自被托管窗口；首次展示切换到 ECS 所在屏幕后最大化 |
| PLC 状态与启动配方 | `../MainWindow.xaml.cs` | `Plc_PropertyChanged()`、`WaitForPlcConnectionAsync()`、`IsPlcConnected()`、`WriteStartupRecipeAsync()` | 通过 `MainViewModel` 和 `DataAqc`，不要另建 PLC 客户端 |
| 说明书 / 帮助 | `MainWindow.Help.cs` | `LoadHelpDocument()`、`NavigateHelpItemAsync()`、`OpenManualDocumentAsync()`、`HelpSearch*()` | `ManualDocumentService`、`HelpDocumentViewer`；缓存规则见 `../Services/AGENTS.md` |
| 网络探测 / 重连 | `MainWindow.Network.cs` | `RunNetworkProbeAndReconnectAsync()`、`TryConnectWithRetriesAsync()`、`ProbeNetwork*()` | PLC TCP 连接必须由主进程持有；重试、超时和自动重连暂停见 `../Services/AGENTS.md` |
| 数值输入校验 | `MainWindow.InputValidation.cs` | `DecimalBox_*()`、`ShutdownRatioBox_*()`、`TryNormalizeDecimalInput()` | 只负责 UI 规范化和错误样式，不在此处写 PLC |
| 曲线和表格 | `../MainWindow.xaml.cs` | `InitializePlot()`、`ResetPlot()`、`RefreshPlot()`、`OpenPlotWindow()`、`LoadItems_ListChanged()`、`ScrollMainLoadDataToLatest()` | `LoadPlotController` 是绘图状态所有者；禁止主窗体绕过控制器管理曲线系列 |
| 现有摄像头预览 | `../MainWindow.xaml.cs` | `InitializeCameraPreview()`、`InitializeCameraAfterMainWindowShownAsync()`、`ApplySelectedCameraAsync()`、`ReleaseCameraInBackground()` | 独立于视觉处理 SDK 相机；生命周期由 `CameraCaptureService` 管理 |
| 视觉处理相机视图 | `../MainWindow.xaml`、`../Controls/VisionCameraPanel.xaml` | `ChartMode_Click()`、`CameraMode_Click()`、`VisionCameraPanel` | 同区域切换曲线/SDK相机；按钮显示与二段速一致，受 `NewVisionProcessingService.IsEnabled` 控制；面板中文显示并持久化上次设备，模块启用时自动枚举并重连；顶栏依次排列查找与连接／重连、实时采集切换和曝光增益设置，状态紧跟对应按钮；手动连接入口始终复用强制重连；面板每 500ms 异步读取服务连接状态，大恒状态由 SDK 掉线回调或明确掉线错误更新，周期检查不枚举设备；掉线事件由主窗展示连接失败弹窗；手动按钮与弹窗都调用面板 `ReconnectAsync()`，PLC 重连仍为独立顶栏操作 |
| 视觉缺陷结果 | `../Dialogs/VisionDefectWindow.xaml`、`VisionDefectWindow.ShowResult()`、`UpdateVisionPhysicalDimensionsAsync()` | `VisionDefectAnnotation`、`RingPhysicalCalibration` | 缺陷窗展示传入图片、原图像素坐标框及同一行、统一字号的圆环内直径、圆环外直径、厚度三项，数值保留两位小数并使用 mm 单位，不执行检测或 PLC 操作；主窗解析并复用 TCP stop 位移，在 PLC 停止确认后展示窗体并查询一次 `radius`；保留原公式1计算和 `RingPhysicalCalibration.CalculateCorrectedRingInnerDiameter()` 的 `Do-t*K` 修正，其中 `t=(Do-Di)/2`、`K=VisionRingOuterDiameterCorrectionCoefficientK`。参考值2仍以原位移加基础厚度带入公式1。主窗将内推内径系数S传入 `CalculateDefectWindowMeasurements()`，由服务沿用原输出外径，缩放原输出厚度并反算最终内径；参考值2和原计算厚度仅用于后台运算，不显示。公式编号和求得量见 `../Services/AGENTS.md`；查询/计算失败不影响停机或已有结果 |
| 试验控制 / 复位 | `../MainWindow.xaml.cs` | `StartTensile_Click()`、`Stop_Click()`、`Reset_Click()`、`PerformDataResetAsync()`、`OnTrialDataCleared()` | PLC 命令交给 `MainViewModel`；数据重置 / 完全复位只建立新二段速试验边界，不在复位事件中写速度 |
| 二段速 | `../MainWindow.xaml.cs` | `TwoStageSpeed_Click()`、`EnsureDisplacementTwoStageFirstSpeedBeforeNewTrialAsync()`、`OnDataCollectionStarted()`、`OnTwoStageLoadDataBatchChanged()`、`SwitchDisplacementTwoStageSpeedAsync()` | 一套配方参数；开始新试验时先写第一速度再发送拉伸命令，位移达到阈值只写第二速度并启动视觉检测；同一次复位边界内只切换一次。旧 `SwitchToSecondStageAsync()` 等源码由固定关闭开关隔离 |
| 配方与设置 | `../MainWindow.xaml.cs` | `WriteRecipe_Click()`、`AddRecipe_Click()`、`DeleteRecipe_Click()`、`SaveSettings_Click()` | 写入和持久化归 `MainViewModel` / `RAM` |
| 变量页新视觉设置 | `../MainWindow.xaml`、`../MainWindow.xaml.cs` | `OpenVisionSettings_Click()`、`ShowVisionDebugSettings()`、`ApplyVisionCenterDebugSettingAsync()` | 入口在主变量页标题栏“新窗口打开”左侧；主变量页和独立变量窗口共用只读展示列表，末尾显示相机品牌和型号；通过弹窗修改并持久化视觉设置；圆心调试独立按拍照间隔覆盖固定 BMP 并请求孔圆心 / 外圆环 HTTP 圆心，不改变连续保存状态；叠加十字与预览图共享缩放和平移变换，差值以外圆环圆心减孔圆心计算 |
| 设置页测量校准 | `../MainWindow.xaml`、`../MainWindow.xaml.cs`、`../Dialogs/MeasurementCalibrationWindow.xaml`、`../Dialogs/MeasurementCalibrationWindow.xaml.cs` | `OpenMeasurementCalibration_Click()` | “测量校准”位于设置页试验参数区“写入配置参数”左侧；试验参数操作共用 ButtonPrimary 样式、图标规格和按钮尺寸，二段速按钮隐藏时仍居中排列；弹窗通过手填参数和显示 / 实际内外径反算 K/S，由主窗口在“应用”时保存 |
| 实时数据保存和报告 | `../MainWindow.xaml.cs` | `SaveDataAndReportAsync()`、`OnDataCollectionEnded()`、`RunAutomaticSaveAsync()`、`SaveTestReportToFile()` | 快照、后台等待窗、试用次数、算法整合和报告约束见根索引及 `../Services/AGENTS.md` |
| 回放 | `../MainWindow.xaml.cs` | `RefreshPlaybackTrialsAsync()`、`RenderPlayback()`、`SavePlaybackData_Click()`、`SavePlaybackReport_Click()` | 读取 `TrialDataStore`；回放与实时采集不得混用状态 |
| 隐藏入口 / 调试导入 | `../MainWindow.xaml.cs` | `LogoImage_MouseLeftButtonDown()`、`RunDebugAlgorithmDataImportAsync()` | PIN 事件边界见 `../Dialogs/AGENTS.md`；算法规则见根索引 |

## 结构改动规则

- 工业相机底部只保留一个保存操作区：路径、浏览、打开目录和单张保存相邻，连续保存间隔与唯一的切换按钮同组，文案按状态使用“开始连续保存”或“停止连续保存”。顶部切换按钮使用“开始实时预览”或“停止实时预览”。两个切换按钮的开始动作复用主按钮蓝色样式，停止动作复用危险按钮红色样式。空间足够时同一行，窄时整组换行；状态只在有内容时占行。预览占用全部剩余高度，「重置视图」和「重看试验结果」分别在预览内的左下角和右下角。不得引入另一分支的模板识别和几何分析区。

- `MainWindow.xaml` 的事件名必须仍能在任意 `MainWindow` partial 中找到；移动事件处理器时核验 XAML 绑定。
- partial 之间共享字段会形成隐式耦合。只有同一 UI 生命周期 / 状态域才放在同一个 partial；跨域协作优先提取 `Services/` 服务并通过参数、事件或接口连接。
- 不要把 PLC 通信、采样循环、持久化算法复制进 code-behind。责任分别属于 `MainViewModel`、`DataAqc`、`TrialDataStore` 和对应服务。
- 窄范围验证：`dotnet build .\TensileNeW.csproj`。网络、试验控制、采集结束与自动保存变更逐项核对对应模块约束。
