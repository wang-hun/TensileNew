# Services 模块导航

服务负责可独立验证的业务流程；窗口只协调 UI。修改前沿下表确定所有者和不可越过的边界。

| 流程 | 文件 / 类 | 关键入口 | 约束 |
|---|---|---|---|
| 曲线 | `LoadPlotController.cs` / `LoadPlotController` | 初始化、`Refresh()`、`Reset()`、`AutoScaleWhileCollecting()` | 主窗与独立曲线窗沿现有事件链；不从调试代码手动 AutoScale |
| 网络地址探测 | `NetworkAdapterProbeService.cs` / `NetworkAdapterProbeService` | 候选有线网卡地址添加 / 回滚 | 提权进程只管理临时 IP，不连接 PLC；只移除本次新增地址；跳过 Wi-Fi |
| 普通摄像头 | `CameraCaptureService.cs` / `CameraCaptureService` | WinRT 设备枚举、启动、帧回调、释放 | 异步释放；主窗口只订阅帧与错误并显示；遵守根指南帧管线性能和自适应分辨率契约 |
| 工业相机 SDK | `VisionCameraContracts.cs`、`VisionCameraSdkSelection.cs`、`MvsCameraSdkService.cs`、`DahengCameraSdkService.cs`、`VisionImageSaveQueue.cs` | SDK 选择、设备连接、参数、帧回调、人工图片保存、释放 | 独立于 WinRT 相机、新视觉软件通信和 PLC；主窗口持有唯一服务实例并负责异步释放；服务唯一采集线程直接从 SDK 取得原始 MONO8 帧并立即释放 SDK 缓冲区。工业相机连接状态由面板后台任务每 500ms 异步检查：华睿使用 SDK `IMV_IsOpen()`（SDK 明确以 false 表示掉线），大恒使用 SDK 设备枚举中已连接序列号是否仍存在；检查在服务自己的 SDK worker 线程执行，掉线后释放失效句柄/数据流并通过面板事件交给 MainWindow 弹窗，禁止只依赖最后一帧判断。实时识别由周期发出一次性快照请求，仅该帧复制原始灰度字节至池化内存；无请求的帧不分配识别缓冲区，不转像素格式、不经 WPF 预览、不编码/写盘；识别在途时周期直接跳过，不取消当前计算、不排队，完成后下一个周期再请求新帧。识别遮罩启用状态与归一化范围由面板经主窗口持久化到 `Setting.json`，相机分辨率变化后按比例恢复；圆环沿用按对角线四区缓存，遮罩关闭时改用全画面虚拟四区，不得退回只接受当前帧恰好四圆。几何 D1/D2 基准和目标显示位于相机操作区“间隔/开始连续保存”行下方右侧；扩大比例默认 `5%` 并持久化；本次命中周期从 `DataCollectionStarted` 延续至数据重置，D1/D2 各自首次达到目标即锁存，二者均命中才由 MainWindow 发一次 M9“停止”脉冲；左上角参考值1只隐藏 UI、仍保留其几何计算和赋值，参考值2文案去掉但测量数据保留。 |
| 新视觉 / 位移二段速门控 | `NewVisionProcessingService.cs`、`MainWindow.xaml.cs`、`MainViewModel.cs` | `IsEnabled`、窗口状态机、`WriteSpeedAsync()`、`RefreshRecipeParametersAsync()` | 二段速仅由 `NewVisionProcessingService.IsEnabled` 门控；状态机留在 MainWindow，PLC 速度写入和回读留在 MainViewModel；`DataAqc` 只发布既有采集批次，不在采样线程执行二段速业务；切换后必须由窗口刷新配方 UI |
| 实时 / 回放数据 | `TrialDataStore.cs` / `TrialDataStore` | 入队、试验分组、回放、临时库清理 | `DataAqc.Enqueue()` 是实时持久化接入点；调试辅助不得另写数据库 |
| 形状模板消费 | `../ShapeTemplateConsumer/` | `IShapeTemplateConsumer` / `IShapeTemplateSession` | 主程序仅通过接口接入；会话暴露已校验的物理宽度、`d` / `f` / `k0` 业务元数据（不参与识别）及独立 `RecognitionOptions` 快照；识别 JSON 仅在模块内解析，角度/倍率不补造姿态，最低相似度与去重阈值作为默认检测选项，旧包保持 `60` / `0.3`；Debug 外部选择、发布目录定位、native 模型还原、模板框四向各扩 10 px 后并行复用 DICE EDCircles 的白底黑圆后处理和检测逻辑全部留在模块目录；`ShapeDetectionResult.Circle` 暴露圆心和像素直径，失败为 `null` 且几何计算不得回退模板框；工业相机实时帧通过 `DetectGray8` 将按周期从 SDK 请求的原始 MONO8 快照传入 native match，周期不是计算 deadline：在途任务不因耗时取消，周期忙时跳过且不排队。不得在 Services 复制算法。native 部署随包包含所需 app-local MSVC CRT。模块约束见 `../ShapeTemplateConsumer/AGENTS.md` |
| 报告 | `TestReportService.cs` / `TestReportService` | 报告文档生成 | 算法整合导出不得替换报告原始曲线截图 |
| 位移重采样 | `DisplacementResamplingService.cs` / `DisplacementResamplingService` | `SaveResampledDataToFile()` | 步长=速度/20，解析失败回退 0.05mm；覆盖外侧整间隔边界并线性外推；保存前快照，后台生成 |
| 离线算法验证 | `DebugAlgorithmExcelService.cs` | 读取首表、复用重采样导出 | 仅 PIN 隐藏入口，不读写实时队列 |
| 说明书缓存 | `ManualDocumentService.cs` | 导航、格式判断、XPS 缓存 / 转换 | Word/PPT 权威缓存 `%LocalAppData%\ECS\manual-cache`；保持单文件发布路径兼容 |

## 网络探测主流程（跨层）

UI 入口和重试实现在 `../MainWindow/MainWindow.Network.cs`：`RunNetworkProbeAndReconnectAsync()`、`TryConnectWithRetriesAsync()`。探测前暂停 `DataAqc.AutoReconnectSuspended`，结束时 `finally` 恢复；主进程独占 PLC TCP 连接。提权进程、单次 `netsh` 和单次连接均须有超时；候选 IP 保持多次有限重试及约 1 秒间隔。

## 实时保存与报告

窗口入口见 `../MainWindow/AGENTS.md`。实时数据为空以 `DataAqc.loadModels` 判断，不以已排空 `_queue` 判断；保存前快照，后台生成算法整合文件；`BackgroundStartupWaitWindow` 使用独立 STA Dispatcher，不依赖 UI 同步等待。

## 本地正弦曲线调试

仅在用户明确要求时新增 `SineDebugDataService.cs`，不得作为产品功能提交。公式、重置、连接即停止和验收边界见根 `AGENTS.md`“本地调试”。调试点只能调用 `DataAqc.Enqueue()`，不得直接写曲线、`loadModels`、`TrialDataStore` 或 `LoadDataChanged`。

工业相机 SDK 的 IDE Debug 构建默认同时引用并编译华睿与大恒托管 SDK，由启动控制台选择实际使用品牌；进程目标为 x64。供应商原生运行库仍由目标机安装。
