# MainWindow 模块导航

本目录包含 `MainWindow` 的 partial 实现。所有 partial 仍属于同一个 WPF 窗口并共享状态，不代表已解耦成独立服务；新增业务逻辑前优先判断是否可放入 `MainViewModel` 或 `Services/`，不要继续把不相关职责塞进窗口。

## 流程与定位

| 流程 | 文件 | 类 / 函数 | 依赖与边界 |
|---|---|---|---|
| 窗口装配、启动、关闭 | `../MainWindow.xaml.cs` | `MainWindow()`、`Window_Loaded()`、`Window_Closing()`、`RunShutdownCleanup()` | 窗口协调入口；启动前置检查在 `../App.xaml.cs` 的 `Application_Startup()` |
| 形状模板消费接口 | `../ShapeTemplateConsumer/` | `IShapeTemplateConsumer`、`IShapeTemplateSession` | 启动选择/加载由 `App.Application_Startup()` 调用模块接口，主窗口只持有接口及会话并在关闭时释放；工业相机面板在识别周期到达后向 SDK 请求一张原始 MONO8 快照并调用 `DetectGray8`；上次任务未完成时跳过当前周期，不取消、不缓存、不排队，完成后下周期取新快照；模板框动态扩展后，以模板姿态锚定的局部暗边界和宽松椭圆描述测量印章中心/等效外径属于模块内部，面板只消费 `ShapeDetectionResult.Circle`；识别遮罩启用状态和归一化矩形由主窗口保存到 `Setting.json` 并在重启、分辨率变化后恢复，模块内不得持久化；圆环沿用按矩形对角线四区缓存，遮罩关闭时以全画面作为虚拟矩形继续四区沿用，遮罩切换或范围变化必须清缓存；公式2保留默认关闭的临时 `h=0` 测试开关，正常模式使用 `h = 实时拉伸位移 × α`；主窗口“变量”页“设置α”按钮打开窗口读取并保存到 `Setting.json`，默认系数为 `0.6` 且确认后持久化；不得删除实时位移读取路径；相机操作区“模板识别与几何分析”内显示基准、扩大比例（默认 `5%`）和两个目标值；基准取当前 D1/D2 参考值，目标分别为 `基准 × (1 + 比例/100)`；从 `DataCollectionStarted` 到数据重置（`ChartCleared`）为命中周期，D1、D2 可在不同帧分别达到/超过目标并锁存，只有两者都命中过才通过主窗口发送一次 M9“停止”脉冲；左上角参考值1仅设为 UI 隐藏，保留原计算与赋值逻辑；左上角参考值2去掉“参考值2”文案；不得直接依赖检测器/包解析器或复制识别逻辑，边界见 `../ShapeTemplateConsumer/AGENTS.md` |
| 窗口外观 | `../MainWindow.xaml.cs` | `OnSourceInitialized()`、`ConfigureWindowChrome()` | DPI / Win32 chrome；保持自包含发布路径兼容 |
| PLC 状态与启动配方 | `../MainWindow.xaml.cs` | `Plc_PropertyChanged()`、`WaitForPlcConnectionAsync()`、`IsPlcConnected()`、`WriteStartupRecipeAsync()` | 通过 `MainViewModel` 和 `DataAqc`，不要另建 PLC 客户端 |
| 说明书 / 帮助 | `MainWindow.Help.cs` | `LoadHelpDocument()`、`NavigateHelpItemAsync()`、`OpenManualDocumentAsync()`、`HelpSearch*()` | `ManualDocumentService`、`HelpDocumentViewer`；缓存规则见 `../Services/AGENTS.md` |
| 网络探测 / 重连 | `MainWindow.Network.cs` | `RunNetworkProbeAndReconnectAsync()`、`TryConnectWithRetriesAsync()`、`ProbeNetwork*()` | PLC TCP 连接必须由主进程持有；重试、超时和自动重连暂停见 `../Services/AGENTS.md` |
| 数值输入校验 | `MainWindow.InputValidation.cs` | `DecimalBox_*()`、`ShutdownRatioBox_*()`、`TryNormalizeDecimalInput()` | 只负责 UI 规范化和错误样式，不在此处写 PLC |
| 曲线和表格 | `../MainWindow.xaml.cs` | `InitializePlot()`、`ResetPlot()`、`RefreshPlot()`、`OpenPlotWindow()`、`LoadItems_ListChanged()`、`ScrollMainLoadDataToLatest()` | `LoadPlotController` 是绘图状态所有者；禁止主窗体绕过控制器管理曲线系列 |
| 摄像头预览 | `../MainWindow.xaml.cs` | `InitializeCameraPreview()`、`InitializeCameraAfterMainWindowShownAsync()`、`ApplySelectedCameraAsync()`、`ReleaseCameraInBackground()`、`ConfigureVisionCameraPanel()`、`SetAnalysisMode()`、`VisionCameraPanel_ConnectionLost()` | WinRT 与工业 SDK 为两条独立相机服务；工业相机面板顶部左侧为“查找相机”和共用的“连接相机 / 重连相机”按钮，状态灯和状态文字紧跟主按钮，不随面板变宽推到右边缘；按当前选中设备是否已连接或有已保存的连接记录切换主按钮文案与图标，两个状态均复用 `VisionCameraPanel.ReconnectAsync()`；不显示品牌徽标或设备选择框；品牌和型号通过 `CameraIdentityChanged` 显示在变量页列表，并由“新窗口打开”复用同一列表；工业相机掉线由面板每 500ms 后台检查并通过 `CameraConnectionErrorDialog` 提示，重连按钮必须回到 `VisionCameraPanel.ReconnectAsync()`，不得在弹窗内创建 SDK 或持久化状态；曲线 / 相机页签只切换内容显示，不依赖新视觉开关；窗口关闭时释放两条服务；详见 `../Services/AGENTS.md` |
| 试验控制 / 复位 | `../MainWindow.xaml.cs` | `StartTensile_Click()`、`Stop_Click()`、`Reset_Click()`、`PerformDataResetAsync()`、`OnTrialDataCleared()` | PLC 命令交给 `MainViewModel`；二段速状态转换保持在窗口协调层 |
| 位移二段速 | `../MainWindow.xaml.cs` | `TwoStageSpeed_Click()`、`StartTensile_Click()`、`OnDataCollectionStarted()`、`OnTwoStageLoadDataBatchChanged()`、`EnsureDisplacementTwoStageFirstSpeedBeforeNewTrialAsync()`、`SwitchDisplacementTwoStageSpeedAsync()`、`OnTrialDataCleared()` | 新配方只在 `NewVisionProcessingService.IsEnabled` 时执行；开始前写第一段速度；消费既有 50ms `LoadDataBatchChanged` 批次达到位移阈值后写第二段速度；切换后回读配方并刷新 UI；复位清理状态。旧确认式 `SwitchToSecondStageAsync()` 等源码由 `LegacyTwoStageSpeedFlowEnabled = false` 隔离 |
| 配方与设置 | `../MainWindow.xaml.cs` | `WriteRecipe_Click()`、`AddRecipe_Click()`、`DeleteRecipe_Click()`、`SaveSettings_Click()` | 写入和持久化归 `MainViewModel` / `RAM` |
| 实时数据保存和报告 | `../MainWindow.xaml.cs` | `SaveDataAndReportAsync()`、`OnDataCollectionEnded()`、`RunAutomaticSaveAsync()`、`SaveTestReportToFile()` | 快照、后台等待窗、试用次数、算法整合和报告约束见根索引及 `../Services/AGENTS.md` |
| 回放 | `../MainWindow.xaml.cs` | `RefreshPlaybackTrialsAsync()`、`RenderPlayback()`、`SavePlaybackData_Click()`、`SavePlaybackReport_Click()` | 读取 `TrialDataStore`；回放与实时采集不得混用状态 |
| 隐藏入口 / 调试导入 | `../MainWindow.xaml.cs` | `LogoImage_MouseLeftButtonDown()`、`RunDebugAlgorithmDataImportAsync()` | PIN 事件边界见 `../Dialogs/AGENTS.md`；算法规则见根索引 |

## 结构改动规则

- 工业相机面板 `Controls/VisionCameraPanel` 的“开始实时采集 / 结束实时采集”共用顶栏主按钮，文案与独立采集灯以 SDK 实际采集状态为准；启动或结束在途时显示进度，禁止重复触发。顶栏不加分组标题、不缩放字号；短状态文字和指示灯与对应按钮成组，完整设备与状态说明放在提示中。`CameraToolbarLayout` 按组的实际所需宽度决定换行，余量按组分配，按钮和数字框有最大伸展宽度；始终显示“开机自动设置”全称，贴齐参数所在行右侧的统一内边距。宽度不足时优先把曝光、增益、应用和开机自动设置一起移到下一行，不隐藏状态或裁切参数。连接后自动采集和结束采集时的连续保存清理沿用原有链路。
- 工业相机底部操作区左侧按保存路径、单张保存与反馈、连续保存参数与启停排列；右侧先设置识别间隔与区域，再操作几何运算、记录基准和扩大比例。只读对照表以 D1、D2 为列，基准、目标为行，单位 mm。「重置视图」只归预览区，不属于识别分区。左右两区以细线分隔，窄时上下排列，高度不足时纵向滚动，不缩放文字或按钮。
- `MainWindow.xaml` 的事件名必须仍能在任意 `MainWindow` partial 中找到；移动事件处理器时核验 XAML 绑定。
- partial 之间共享字段会形成隐式耦合。只有同一 UI 生命周期 / 状态域才放在同一个 partial；跨域协作优先提取 `Services/` 服务并通过参数、事件或接口连接。
- 不要把 PLC 通信、采样循环、持久化算法复制进 code-behind。责任分别属于 `MainViewModel`、`DataAqc`、`TrialDataStore` 和对应服务。
- 位移二段速状态机属于窗口协调层：`StartTensile_Click()` 先调用 `MainViewModel.WriteSpeedAsync()` 写第一段；`OnDataCollectionStarted()` 建立当前试验边界；`OnTwoStageLoadDataBatchChanged()` 只消费既有 UI 批次并在位移达到阈值后触发一次切换；`OnTrialDataCleared()` 使旧异步任务失效并恢复第一段显示。不得在 `DataAqc` 采样循环加入二段速逻辑。
- 第二段速度写入成功后必须调用 `MainViewModel.RefreshRecipeParametersAsync()` 回读 PLC，并调用 `DisplayRecipeSpeed()` 刷新试验参数栏一次；写入失败不得重复切换。
- `LoadDataBatchChanged` 必须先于同批次 `DataCollectionEnded` 发布；没有 `ChartCleared` 的 M37 停止 / 再启动不创建新快照、不重写第一段速度。复位时 generation 使旧异步结果失效，在途第二段写入结束后下一次开始必须先等待它再写第一段。
- 窄范围验证：`dotnet build .\TensileNeW.csproj`。网络、试验控制、采集结束与自动保存变更逐项核对对应模块约束。
