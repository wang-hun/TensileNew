# ShapeTemplateConsumer 模块

这是当前分支专属的消费端模块，不是 DICE 工作区功能，也不是类库/DLL 项目。产品主程序通过 `IShapeTemplateConsumer` / `IShapeTemplateSession` 接口使用它；模块外不得直接调用检测器或包解析器。模块约束和跨分支保留规则见本目录 `AGENTS.md`。

产品主项目引用版本一致的 `OpenCvSharp4` 与 `OpenCvSharp4.runtime.win`。builder 以 win-x64、自包含、单文件方式发布，并启用 native library 自解压，因此 OpenCV native 运行库嵌入 EXE；不应在 EXE 旁生成散落 DLL。附加调试器启动产品时，模块会弹出原生文件选择窗口并立即打开所选 `.dctemplate.zip` 会话；发布程序自动加载 `ShapeTemplates/` 中唯一的模板包。builder/InstallerBuilder 先在控制台询问是否导入，选择 `Y` 后弹出相同文件选择器，验证固定包结构后把模板放入发布目录的 `ShapeTemplates/` 子目录。

```csharp
using ShapeTemplateIntegration;

IShapeTemplateConsumer consumer = new ShapeTemplateConsumer();
using var session = consumer.OpenBundled("bolt.dctemplate.zip");
double knownWidthMm = session.PhysicalWidthMillimeters;
var targets = session.Detect(@"images\frame-001.png");
Console.WriteLine($"目标数：{targets.Count}");
foreach (var target in targets)
    Console.WriteLine($"左上角 ({target.X}, {target.Y}) px，{target.Width} x {target.Height} px");
```

`Open(packagePath)` 读取并校验模板压缩包并创建一个模型会话；`PhysicalWidthMillimeters` 读取独立物理宽度；`Detect` 返回目标列表，列表数量即目标数，每个结果含像素左上角、像素宽高、角度、尺度和相似度。产品跨模块接口只接受文件路径和模块 DTO，不暴露 `Mat` 或 OpenCV 类型。检测器仍支持模块内部直接传入 `Mat`，但该入口不属于主程序接入契约。多个类别分别载入各自模板，单个模板一次可返回多个实例。

压缩包仍须只有 `model.yml` 与 `parameters.json`，物理长度不参与识别。本源码使用 OpenCvSharp 读取 OpenCV YAML、解码图像及计算梯度方向响应，不生成自定义 DLL，也不 P/Invoke 自定义 native bridge。该模块是面向 DICE 当前 line2Dup 模型格式的托管消费端；模型字段和物理长度定义以[压缩包格式说明](shape-template-file-format.md)为准。实际项目中应使用自己的真实模板和图片验证相似度阈值、重复纹理及 NMS 参数。

## 验证记录

用 DICE 当前 native 训练入口生成了一份临时 `.dctemplate.zip`，将 48 × 48 的纹理目标放入 160 × 160 合成图像，再由本 C# 源码直接加载并检测。检查到包中物理宽度为 12.5 mm，并返回目标框 `(61, 50)`、`36 × 42 px`、分数 `96.9`；目标贴入起点为 `(57, 49)`。这是单个合成样例的闭环，不代表已覆盖所有旋转、尺度、重复纹理和真实相机图像；接入方仍应对自己的实际模板/图像验证。
