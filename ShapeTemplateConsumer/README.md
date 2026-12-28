# ShapeTemplateConsumer 模块

这是当前分支专属的消费端模块，不是 DICE 工作区功能，也不是类库/DLL 项目。产品主程序通过 `IShapeTemplateConsumer` / `IShapeTemplateSession` 接口使用它；模块外不得直接调用检测器或包解析器。模块约束和跨分支保留规则见本目录 `AGENTS.md`。

模块通过同目录 `native/line2DupBridge` 的 CMake native bridge 调用 DICE line2Dup matcher。native bridge、OpenCV 4.13 x64 runtime 和所需 app-local MSVC CRT（`concrt140.dll`、`msvcp140.dll`、`vcruntime140.dll`、`vcruntime140_1.dll`）由主项目构建放到 `ShapeTemplateNative/` 子目录；它们与 OpenCvSharp 4.11（主项目其他功能使用）相互独立。附加调试器启动产品时，模块会弹出原生文件选择窗口并立即打开所选 `.dctemplate.zip` 会话；发布程序自动加载 `ShapeTemplates/` 中唯一的模板包。builder/InstallerBuilder 先在控制台询问是否导入，选择 `Y` 后弹出相同文件选择器，验证固定包结构后把模板放入发布目录的 `ShapeTemplates/` 子目录。

```csharp
using ShapeTemplateIntegration;

IShapeTemplateConsumer consumer = new ShapeTemplateConsumer();
using var session = consumer.OpenBundled("bolt.dctemplate.zip");
double knownWidthMm = session.PhysicalWidthMillimeters;
double sensorPixelSizeMicrometers = session.SensorPixelSizeMicrometers;
double focalLengthMillimeters = session.FocalLengthMillimeters;
double referenceMillimetersPerPixel = session.ReferenceMillimetersPerPixel;
ShapeTemplateRecognitionOptions? recognition = session.RecognitionOptions;
var targets = session.Detect(@"images\frame-001.png");
Console.WriteLine($"目标数：{targets.Count}");
foreach (var target in targets)
    Console.WriteLine(target.Circle is { } circle
        ? $"模板框 ({target.X}, {target.Y}, {target.Width}, {target.Height}) px；圆心 ({circle.CenterX:F2}, {circle.CenterY:F2}) px；直径 {circle.DiameterPixels:F2} px"
        : $"模板框 ({target.X}, {target.Y}, {target.Width}, {target.Height}) px；未测得印章外边界");
```

`Open(packagePath)` 读取并校验模板压缩包，在 native detector 中用 YAML 内的 `T`、特征配置、完整 `template_pyramids` 和 `poses` 调用 `Detector::readClass()` 还原已训练模型；这一步不需要原始裁剪图或重新训练。每个结果含像素左上角、像素宽高、角度、尺度和相似度。后处理以稳定的模板匹配姿态负责定位，不再要求 EDCircles 从相机图中重新发现一个数学正圆：每个匹配框四向扩展 `max(32 px, 匹配框短边×25%)`，在局部灰度 ROI 中用宽尺度高斯背景减去原图获得局部暗度，再经 Otsu 和小尺度闭运算连接模糊、断续或墨水发散的印章外边界。外轮廓只使用宽松的位置、尺寸、面积和椭圆轴比范围排除明显无关区域；模板中心优先决定候选，尺寸仅作弱排序。最终椭圆只作为不规则印章的中心和等效外径描述，直径取长短轴的几何平均，不进行圆残差、圆度或完整角覆盖验收。因此毛刺、局部扁弧、边缘模糊和非正圆不会仅因偏离理想圆而失败。同一帧最多四个 ROI 在 UI 线程外并行执行。成功时通过 `ShapeDetectionResult.Circle` 返回亚像素中心与等效外径，失败时该属性为 `null`。主程序忽略未测得边界的模板结果，仅当有效结果恰好四个时以中心计算两条对角线，并以四个等效外径替代原模板框宽度计算物理宽度比例；有效结果少于或多于四个均失败，模板目标总数不作为前置条件，也不会回退到模板框几何。跨模块接口只暴露图像缓冲区、文件路径和 DTO，不暴露 `Mat`、OpenCV 节点或 native 指针。单个模板会话可返回多个实例。

通用兼容入口 `IShapeTemplateSession.DetectBgra32(...)` 可直接传入 BGRA32 像素缓冲区、宽高和行步长，并调用 native `shape_match_bgra32` / `Detector::match()`；该入口不经过 C# 八方向响应图算法、不重新读取模板、不调用 `shape_create()`。native matcher 按自身算法为当前帧计算匹配响应；被缓存复用的是已还原的稳定模板特征金字塔。
工业黑白相机实时识别使用 `IShapeTemplateSession.DetectGray8(...)`：定时周期到达后只向 SDK 采集循环挂起一次快照请求；下一张 SDK MONO8 帧到达时，只把原始行字节复制到池化缓冲区并保留原始行步长，再交给 native `shape_match_gray8` / `Detector::match()`。没有请求的帧不分配识别缓冲区；SDK 非 MONO8 时明确报错，不暗中转格式。预览仅由 SDK 当前帧生成独立 WPF Gray8 位图，识别不从位图取数、不做 BGRA 转换、图片编码或磁盘中转。一次最多运行一个识别任务；新周期遇到待取帧或在途任务直接跳过，不排队、不取消当前任务、不丢弃其完成结果。任务完成后只在后续周期请求新帧。模型只在打开模板包时由 `readClass()` 还原一次，实时帧不会重新学习或训练。

工业相机面板可用矩形遮罩限制模板搜索区域。遮罩是否启用及其归一化位置、大小由主程序保存到 `Setting.json`，因此重启或相机分辨率变化后仍按相同比例恢复；持久化不进入本模块。圆环沿用始终按两条对角线划分四区：启用遮罩时使用遮罩矩形，未启用时以整个相机画面作为虚拟矩形。每区当前帧恰有一个圆时更新该区缓存，当前帧缺圆时沿用该区上次圆；切换遮罩状态或修改遮罩范围会清空旧分区缓存，避免不同坐标分区之间串用。

新压缩包包含根目录中的 `model.yml`、`parameters.json` 和独立的 `recognition-options.json`，也兼容只有前两个文件的旧包；不接受其他条目。物理宽度、像元尺寸 `d`、物理焦距 `f` 和参考比例 `k0` 都不参与识别。消费端严格校验 `μm`、`mm`、`mm/px` 单位标记，`k0` 缺失或非正数时拒绝将模板视为已完成配置。模块内 bridge 从 `model.yml` 恢复 DICE line2Dup detector；字段定义以[压缩包格式说明](shape-template-file-format.md)为准。

会话的 `RecognitionOptions` 暴露导出时的八项配置快照，旧包返回 `null`，不推测历史训练设置。角度/倍率范围及步长仅记录训练配置，实际姿态仍以模型 `poses` 为准，不会重新训练或补造姿态。默认检测将 `minimumSimilarity` 映射到 `MinimumScore`、`duplicateOverlap` 映射到 `MaximumOverlap`；旧包沿用 `60` / `0.3`。文件、BGRA32 内存帧和编码图像检测均使用这一规则；显式传入 `ShapeDetectionOptions` 时使用该对象的全部选项，不与包配置逐字段合并。范围校验及跨引擎语义边界见[识别配置说明](shape-template-recognition-options.md)。

native 闭环回归：`cmake -S .\ShapeTemplateConsumer\native\line2DupBridge -B .\obj\ShapeTemplateNativeBuild -A x64`、`cmake --build .\obj\ShapeTemplateNativeBuild --config Release`、`ctest --test-dir .\obj\ShapeTemplateNativeBuild -C Release --output-on-failure`。

## 验证记录

用同一真实模板包对三张相机极端样本做了后处理回归：墨水过量发散、墨水较少且边缘模糊、旧算法可稳定识别的清晰基线。为单独验证后处理，探针显式使用最低相似度 65，使三张图各向后处理提供四个已知真实模板匹配；三组均得到 4/4 个有效边界，等效外径分别为 270.85–274.29 px、250.09–252.22 px、263.80–267.16 px。65 只用于本次隔离验证，没有修改模板包或产品的默认相似度。

用 DICE 当前 native 训练入口生成了一份临时 `.dctemplate.zip`，将 48 × 48 的纹理目标放入 160 × 160 合成图像，再由本 C# 源码直接加载并检测。检查到包中物理宽度为 12.5 mm，并返回目标框 `(61, 50)`、`36 × 42 px`、分数 `96.9`；目标贴入起点为 `(57, 49)`。这是单个合成样例的闭环，不代表已覆盖所有旋转、尺度、重复纹理和真实相机图像；接入方仍应对自己的实际模板/图像验证。
