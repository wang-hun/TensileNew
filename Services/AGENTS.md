# Services 模块导航

服务负责可独立验证的业务流程；窗口只协调 UI。修改前沿下表确定所有者和不可越过的边界。

| 流程 | 文件 / 类 | 关键入口 | 约束 |
|---|---|---|---|
| 曲线 | `LoadPlotController.cs` / `LoadPlotController` | 初始化、`Refresh()`、`Reset()`、`AutoScaleWhileCollecting()` | 主窗与独立曲线窗沿现有事件链；不从调试代码手动 AutoScale |
| 网络地址探测 | `NetworkAdapterProbeService.cs` / `NetworkAdapterProbeService` | 候选有线网卡地址添加 / 回滚 | 提权进程只管理临时 IP，不连接 PLC；只移除本次新增地址；跳过 Wi-Fi |
| 摄像头预览 | `CameraCaptureService.cs` / `CameraCaptureService` | 设备枚举、启动、帧回调、释放 | 现有预览链；不得与视觉处理 SDK 相机混用 |
| 新视觉 / 二段速 / SDK 相机 | `NewVisionProcessingService.cs`、`VisionCameraContracts.cs`、`VisionCameraSdkSelection.cs`、`MvsCameraSdkService.cs`、`DahengCameraSdkService.cs` | 模块门控、相机适配器、采集与释放 | 位移触发的第二速度写入成功后沿既有视觉检测生命周期启动相机 / 识别流程，采集结束、停止或复位时结束；所有 SDK 调用仅在服务专属 worker，UI 通过异步接口调用，与 PLC 周期采集隔离 |
| 实时 / 回放数据 | `TrialDataStore.cs` / `TrialDataStore` | 入队、试验分组、回放、临时库清理 | `DataAqc.Enqueue()` 是实时持久化接入点；调试辅助不得另写数据库 |
| 报告 | `TestReportService.cs` / `TestReportService` | 报告文档生成 | 保留曲线截图；曲线图后读取当前相机 BMP，在报告端复现缺陷框和标签并栅格化为 PNG 后嵌入；试验结果输出缺陷窗最终显示的圆环内直径、圆环外直径、厚度，单位 mm、保留两位小数，缺失值显示 `-- mm`；算法整合导出不得替换报告原始曲线截图 |
| 新视觉图片保存 | `VisionImageSaveQueue.cs` / `VisionImageSaveQueue` | 专属 worker 串行 BMP 编码与落盘 | 保存使用独立于 UI 的最新采集帧快照和有界异步队列；连续保存通过异步背压等待队列空位，不丢弃已触发图像；检测时附加覆盖固定 BMP；不在 UI 线程编码 / 写盘 |
| 识别软件通信 | `VisionSoftwareService.cs`、`VisionCrackReaction.cs` | TCP 状态机、start/check/radius/hole/end 请求、缺陷停机响应及圆环检测 HTTP 调用 | 按 `vision/联机协议.md` 收发 UTF-8 行协议；`check` 必须附带配置的固定 BMP 绝对路径，逐条等待 `skip`/`stop`/`error`；半径接口串行独立发起 `radius` 和 `hole <路径>`，`hole` 同时解析顶面中心孔半径及原图像素圆心；圆环调试按拍照间隔覆盖固定 BMP 后调用 `/api/detect/path`，以浮点解析 `circle.cx/cy` 与响应图像尺寸；stop 坐标解析后先确认 PLC 停止成功，再显示缺陷窗体 |
| 物理尺寸标定 | `RingPhysicalCalibration.cs` / `RingPhysicalCalibration` | 启动加载、参数验证、公式1/2理论计算、壁厚修正 | 标定 JSON 从运行目录读取；调试附加时从控制台流程弹出原生文件选择窗口，不要求输入路径；无效文件提示并允许重选，取消本次不加载旧文件；公式1/2、变量、求得量及当前实现边界见下文“圆台尺寸公式与壁厚修正”；缺失、格式错误或计算失败不阻断停机和缺陷窗口 |
| 外置识别程序宿主 | `RingInspectHostService.cs` / `RingInspectHostService` | 启动、就绪握手、展示 / 退出 | 仅新视觉启用时创建隐藏的引导 HWND，并只传可选 `--host-hwnd`；识别端在首次显示前改为子窗口，随后按原 Loaded 流程读取自身配置并启动既有服务；就绪消息确认后 ECS 才启动既有连接；不传启动配置或 TCP 端口，不复制协议或检测逻辑；无参数双击行为保持原样；缺失仅日志与现有弹窗；标题 / 图标 / 替代栏归 `RingInspectHostWindow` 管理 |
| 位移重采样 | `DisplacementResamplingService.cs` / `DisplacementResamplingService` | `SaveResampledDataToFile()` | 步长=速度/20，解析失败回退 0.05mm；覆盖外侧整间隔边界并线性外推；保存前快照，后台生成 |
| 离线算法验证 | `DebugAlgorithmExcelService.cs` | 读取首表、复用重采样导出 | 仅 PIN 隐藏入口，不读写实时队列 |
| 说明书缓存 | `ManualDocumentService.cs` | 导航、格式判断、XPS 缓存 / 转换 | Word/PPT 权威缓存 `%LocalAppData%\ECS\manual-cache`；保持单文件发布路径兼容 |

## 圆台尺寸公式与壁厚修正

公式1/公式2用于区分两套理论标定模型。公式2图中的“解法1/解法2”不是 `RingPhysicalCalibration` 的方法编号：解法1求物理直径 `Dx`，解法2求圆面距桌面高度 `zx`；代码中的计算入口按实际名称称为 `Calculate()` 和 `CalculateReference2()`。

- **公式1：桌面比例与已知截面模型。** 变量：`Dx` 为待求物理直径（mm），`zx` 为圆面距桌面高度（mm），`D10` 为已知截面直径（mm），`z10` 为该截面距桌面高度（mm），`H` 为相机光心至桌面高度（mm），`m` 为桌面像素/物理比例（pixel/mm），`px` 为待求圆图像像素直径（pixel），`alpha` 为斜边与水平面夹角。当前实现固定使用 `c=cot(alpha)`。理论式：

  ```text
  Dx = px * [2(H - z10)c - D10] / [2mHc - px]
  zx = z10 + (D10 - Dx) / (2c)
  ```

  等价地，`zx = H * [m(D10 + 2z10c) - px] / (2mHc - px)`。若另有已知物理上底直径 `Dt`，对应理论像素直径校验式为 `pt = 2mH*Dt*c / [2(H-z10)c - D10 + Dt]`；该式用于核对数据或角度定义，不是当前 `Calculate()` 的输出。**公式1的求解量**是待求圆的物理直径 `Dx` 和圆面距桌面高度 `zx`。代码入口 `Calculate()` 分别把内、外半径乘 2 作为 `px`，求得物理内径、外径，并按内径求高度；返回 `RingPhysicalDimensions`。

- **公式2：圆台顶部比例与相机焦距模型。** `Dt` 为圆台上底物理直径（mm），`F` 为相机物理焦距（mm），`s` 为像元尺寸（mm/pixel），`fp=F/s` 为像素焦距（pixel），配置中的 `s` 以 μm/pixel 保存，故实现按 `fp=1000F/s` 换算；`mt=2*rHole/Dt` 为圆台顶部像素/物理比例（pixel/mm），`rHole` 为顶部中心孔像素半径，`px` 为被绘制圆的像素直径，`p2` 为圆台下底像素直径，`c=cot(alpha)`（`alpha` 为斜边与水平面夹角）。理论式：

  ```text
  Dx = px * (Dt - 2c*fp/mt) / (px - 2c*fp)
  zx = fp*(px-p2)*(Dt-2c*fp/mt) / [(p2-2c*fp)*(px-2c*fp)]
  H  = fp*(Dt-2c*fp/mt) / (p2-2c*fp)
  ```

  **公式2解法1（求物理直径）**使用 `rHole`、标定 `Dt/F/s` 和待求圆像素直径 `px`，由第一式得到 `Dx`。**公式2解法2（求圆面距桌面高度）**使用圆台底面像素直径 `p2` 和待求圆像素直径 `px`，由第二式得到 `zx`；同组第三式可由已知量反求光心至桌面高度 `H`。代码入口 `CalculateReference2()` 只实现解法1，分别求物理外径、内径并返回 `RingReference2Diameters`；不使用停机位移，也不求高度。公式2的 `zx`、`H` 两式需要底面像素直径 `p2`，当前类没有实现，不能将其描述为已计算结果。

- **外推外径系数K。** 按公式1得到原始物理外径 `Do` 和内径 `Di`，基础单侧壁厚 `t=(Do-Di)/2`。`CalculateCorrectedRingInnerDiameter()` 使用 `K=VisionRingOuterDiameterCorrectionCoefficientK` 得出中间值 `Dcorr=Do-t*K`。`K` 默认 `0.5`，范围 0–2。`K` 越大，最终外径和内径越小，厚度保持不变。

- **内推内径和最终输出。** `RingPhysicalCalibration.CalculateDefectWindowMeasurements()` 以原停机位移加 `t` 按公式1计算参考值2。原输出内径 `Di0=(Dcorr+参考值2内径+参考值2厚度)/2`，外径 `Do0=Di0+1.8*t`，原输出厚度 `T0=(Do0-Di0)/2`。最终外径沿用 `Do0`，最终厚度 `T=T0*S`，最终内径 `Di=Do0-2*T`，其中 `S=VisionRingInnerDiameterCorrectionCoefficientS` 默认 `0.6`。`S` 越大，内径越小、厚度越大，外径保持不变。参考值2无法计算时沿用 `Dcorr` 内径回退；若第二步内推得到无效内径，仍显示有效外径，内径和厚度显示为不可用。主窗口只传入尺寸、停机位移、像素半径和系数，结果窗与试验报告使用同一组最终尺寸。

- **测量校准反算。** `CalculateAdjustedMeasurementCoefficients()` 接收当前 K/S、显示内外径和实际内外径。它先用显示内外径差值与当前 S 反推出基础壁厚，再按外径差反算 K，最后按实际内外径差反算 S。结果必须满足 K 在 0–2、S 为非负有限数值，失败时弹窗禁止应用。显示值和实际值只来自弹窗输入，不读取缺陷框、试验状态或实时采集数据。

## 网络探测主流程（跨层）

UI 入口和重试实现在 `../MainWindow/MainWindow.Network.cs`：`RunNetworkProbeAndReconnectAsync()`、`TryConnectWithRetriesAsync()`。探测前暂停 `DataAqc.AutoReconnectSuspended`，结束时 `finally` 恢复；主进程独占 PLC TCP 连接。提权进程、单次 `netsh` 和单次连接均须有超时；候选 IP 保持多次有限重试及约 1 秒间隔。

## 实时保存与报告

窗口入口见 `../MainWindow/AGENTS.md`。实时数据为空以 `DataAqc.loadModels` 判断，不以已排空 `_queue` 判断；保存前快照，后台生成算法整合文件；`BackgroundStartupWaitWindow` 使用独立 STA Dispatcher，不依赖 UI 同步等待。

报告图片顺序为原始曲线截图后接当前相机配置路径对应的图像（默认 `vision/latest.bmp`）；报告读取该 BMP 后按缺陷窗的边框与标签样式绘制当前缺陷标注，编码成 PNG 并嵌入 DOCX；即使没有标注也将相机图转为 PNG。相机图片缺失或不可读时跳过该图，不影响报告生成。试验结果中的缺陷尺寸复用主窗口最近一次缺陷窗实际展示的圆环内直径、圆环外直径、厚度，不重新计算；数值格式为两位小数 mm，缺失时各自显示 `-- mm`。回放报告没有对应缺陷测量结果时按缺失值显示。

## 本地正弦曲线调试

仅在用户明确要求时新增 `SineDebugDataService.cs`，不得作为产品功能提交。公式、重置、连接即停止和验收边界见根 `AGENTS.md`“本地调试”。调试点只能调用 `DataAqc.Enqueue()`，不得直接写曲线、`loadModels`、`TrialDataStore` 或 `LoadDataChanged`。

- 新视觉 SDK 相机的 UI、上次设备选择、图片保存路径与连续保存间隔由 `VisionCameraPanel` 持久化到 `Setting.json`；默认连续保存间隔 `0.5` 秒、开机自动设置参数开启、曝光 `30000`、增益 `16`，面板无效值回退与配置模型必须复用同一组 `SettingModel` 默认常量；仅在 `NewVisionProcessingService.IsEnabled` 时启动枚举与自动连接。`MvsCameraSdkService` 以稳定设备序列号重新解析当前索引，不能持久化即插即变的枚举索引。
- `VisionCameraPanel` 在后台每 500ms 调用 `IVisionCameraService.CheckConnectionAsync()`；华睿用 SDK `IMV_IsOpen()`，大恒只读取服务的连接状态，周期检查不得占用采集 worker 或枚举设备。大恒连接后注册 SDK 掉线回调，回调只提交关闭本次连接的请求，由 worker 核对当前设备对象后停采并释放，关闭设备前注销回调。SDK 明确报告掉线时也更新连接状态。暂时无帧继续等待。对于 SDK 明确不支持回调的设备，掉线通过实际 SDK 操作返回的掉线错误确认。面板在 UI 线程核对连接仍已断开后才清空预览并通知 MainWindow；重连成功后已排队的旧掉线提示失效。
- 面板顶部始终保留可手动点击的独立“重新连接相机”按钮；它与弹窗按钮都走 `VisionCameraPanel.ReconnectAsync()` / SDK `ReconnectAsync()`，在该品牌 worker 上清理旧句柄、流后重新枚举并连接所选设备，不依赖掉线检测是否已触发；普通 `ConnectAsync()` 的同设备快速返回不得作为手动重连实现。
- 圆心实时显示使用 `VisionCameraPanel` 自己的独立计时器和 `VisionImageSaveQueue.QueueLatestAsync()` 原子覆盖固定 BMP，不得依赖或改变用户的连续保存状态；固定图写完后才能发送 `hole`，同一时刻只允许一个圆心请求在途。
- 视觉相机 worker 的实时采集失败必须记录带原始异常的 NLog Error，再通知 UI；大恒 GetImage 的等待超时只表示本次尚未收到图像，不能因超时次数自动停采；连续无帧需节流记录带原始异常的警告，其他采集异常仍记录错误并通知 UI。日志路径由根目录 NLog.config 配置。

- VisionCameraSdkResolver.Resolve() 依据构建标记和配置选择单一工厂；华睿探测目标机安装的 MVSDKmd.dll，大恒通过 GxIAPINET.dll 初始化并依赖目标机安装的厂商原生运行库，禁止自行预加载或打包原生 SDK。初始化失败时主窗仍运行并提示管理员。大恒 SDK 初始化、枚举、采集、图像转换、保存与销毁均在专属 worker；品牌选择不得改变 WinRT 摄像头预览路径。

- 相机面板的图片保存目录默认是 `D:\ECS_picture`。已配置的保存路径优先。保存图片或打开图片文件夹时在后台创建缺失目录，驱动器不可用时在相机面板提示选择其他路径。视觉识别使用其独立配置的固定 BMP 路径。

## 大恒 SDK 实施复盘

- 先完整核对仓库中的《DotNET软件开发说明书》和所安装 SDK 的示例，再设计采集、预览及保存；不得凭接口名称猜测厂商 API 或自行替代已有 SDK 能力。WPF 显示适配须与 SDK 图像转换分清职责，不得声称控件包装是厂商预览接口。
- 严禁越权扩展、替代或绕过已提供的 `GxIAPINET.dll`：大恒相机的初始化、连接、采集、预览转换、保存和释放必须使用其官方接口。不得擅自引入、复制、加载或打包额外原生 SDK 文件；必须先核对厂商文档和调用链，不得将托管封装与其运行时依赖混为一谈，也不得以猜测依赖代替验证。
- 编译通过不等于相机保存成功。必须区分 SDK 实际保存验证、无设备模拟验证和真实相机验证；缺少设备时明确说明，不得将静态分析或 DLL 存在当成运行成功。
