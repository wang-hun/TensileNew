# ShapeTemplateConsumer 模块边界

本目录是当前分支专属的形状模板消费模块，不属于通用主干功能集合。目录内源码、说明和接口应作为一个整体保留；合并其他分支时，不得用对方版本覆盖或删除本目录，也不得把本目录并入其他同名模块。若目标分支没有该模块，保留本分支新增文件；若发生同路径冲突，先比较双方内容并只合并明确需要的变更，不得选择性丢弃模块文件。

## 职责

- 解析并校验 `.dctemplate.zip` 模板包。
- 严格校验 `parameters.json` 的物理宽度、`d` / `f` / `k0` 及 `μm` / `mm` / `mm/px` 单位标记，并通过会话接口暴露这些独立业务元数据；参数不参与模型还原或识别。
- 独立解析并校验 `recognition-options.json` 的八项配置，经会话 `RecognitionOptions` 暴露导出快照；角度/倍率范围及步长不补造模型姿态。最低相似度、去重阈值作为所有检测入口的默认选项，显式检测选项整体覆盖。兼容旧两文件包，快照为 `null`、检测默认值保持 `60` / `0.3`；新配置无效则拒绝加载。
- 提供 Debug 启动及打包工具共用的原生模板文件选择窗口；所选文件必须在窗口关闭前完成模块校验。
- 在打开模板包时由模块内 native bridge 用 `line2Dup::Detector::readClass()` 还原已训练模型；识别只调用 native `match()`，不调用 `shape_create()`。
- 每个模板匹配框的左、上、右、下各固定扩展 10 px 作为后处理 ROI；只接受白底黑圆，完整复用 DICE 标定页的两档缩放、中值核 5、EDCircles 候选、阈值 20 的径向 Sobel 卡尺、内点重拟合与完整圆筛选，极性固定为 `DarkInside`（径向黑到白）。圆拟合对径向点采用最多三轮的残差稳健裁剪，保留至少 48/96 个支持点，以允许单段局部扁弧不否决整圆；最终残差上限为 `max(2.5px, 半径×6%)`，角覆盖至少 8/12 扇区。不得以 Otsu、轮廓、圆度、模板中心距离或模板宽度差门槛替代或追加筛选。同一帧最多四个目标 ROI 在 UI 线程外并行运行；ED_Lib 的 NFA 可变查询缓存使用逐线程存储以避免数据竞争，但计算公式不得修改。圆测量失败时保留模板匹配结果，但 `Circle` 为 `null`；主程序面板可按遮罩矩形或全画面的对角线四区分别保留每区上次有效圆，当前帧缺失的分区允许沿用该区缓存，最终仍须恰好组装四个有效圆才计算几何；任一区多个当前圆、无当前圆且无缓存或最终无法组成四圆均失败，模板目标总数不构成前置条件，且不得回退到模板框中心或宽度。该缓存和遮罩持久化属于主程序，不得进入本模块。
- 实时工业相机入口使用 `IShapeTemplateSession.DetectGray8`，直接将按请求从 SDK 原始 MONO8 帧复制的灰度字节（保留其实际行步长）传给 native `shape_match_gray8`；不得转像素格式、经 WPF 预览取图、编码图片或文件中转。模板检测不得因识别周期已过而取消或丢弃运行结果；只有显式关闭/释放才取消，显式取消在 native 匹配返回后阻断圆后处理，圆并行循环也响应取消。`DetectBgra32` 仅作为通用兼容入口保留。
- 提供唯一的主程序接入契约：`IShapeTemplateConsumer` / `IShapeTemplateSession`。
- 维护模板模型、检测算法、选项校验和模块内部实现。

## 严格边界

- `MainWindow`、`Services`、`Models`、`Controls` 等目录只能依赖本目录公开的接口及接口 DTO；检测器与包解析器必须保持 `internal`，不得从模块外实例化或调用，也禁止复制识别算法。
- 所有模板选择、解析、模型生命周期、发布目录解析和检测逻辑必须留在本目录。模块外只能调用公开入口并消费会话接口返回的结果；附加调试器时调用 `SelectAndOpenExternal()`，发布运行时调用 `OpenSingleBundled()` 从 `AppContext.BaseDirectory/ShapeTemplates/` 定位唯一模板。
- 接口不暴露 `OpenCvSharp.Mat`、OpenCV 节点、native 指针或模块内部模型类型；圆测量仅通过 `ShapeDetectionResult.Circle` 的圆心和像素直径 DTO 暴露，避免依赖向主模块扩散。
- 唯一允许的 UI 是 `.dctemplate.zip` 原生文件选择及无效文件重选提示；不得在本模块新增产品页面、PLC/试验控制、相机采集、自动识别流程、持久化或设置项。
- 不新增独立 .NET DLL/项目；本目录 C# 源码由 `TensileNeW.csproj` 编译。native bridge 在本目录内由 CMake 构建，使用随模块提供的 line2Dup 源码及匹配版本的 OpenCV 4.13 x64 运行库。
- 修改包格式或公开接口时，同步更新本目录 `README.md`、根 `AGENTS.md` 与 `Services/AGENTS.md` 的跨层导航。

## 发布依赖

- `OpenCvSharp4` 与 `OpenCvSharp4.runtime.win` 版本必须一致。
- builder 与 InstallerBuilder 通过链接本目录的包校验/选择源码复用同一实现（识别配置 DTO 随 `ShapeTemplatePackage.cs` 一同编译）；两者保持控制台 `Exe`，启用 WPF 仅用于原生文件选择器，入口必须为 STA。
- 主项目构建前先用 CMake/VS x64 构建 `native/line2DupBridge`；bridge 同时编译逐文件复制自 DICE 的 MIT `third_party/ED_Lib` 源码和 `ed_find_circles` 入口。主项目在输出目录及发布目录的 `ShapeTemplateNative/` 子目录并列部署 bridge、OpenCV 4.13 runtime、ED_Lib 许可证和 app-local MSVC CRT（`concrt140.dll`、`msvcp140.dll`、`vcruntime140.dll`、`vcruntime140_1.dll`）。不得放在发布根目录（builder 要求根 DLL 数量为 0）。
- 验证 native CTest 的 YAML 还原/匹配闭环及主项目构建；输出目录和发布目录均应确认上述 DLL 存在，builder 输出必须位于仓库外。
