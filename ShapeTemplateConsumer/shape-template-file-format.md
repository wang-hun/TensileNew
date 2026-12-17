# 形状识别模板压缩包格式

## 交付物

一个 `.dctemplate.zip` 表示一个识别目标，内容仅由已训练模型和独立自定义参数表组成：

```text
shape-template.dctemplate.zip
├── model.yml       # line2Dup 已训练目标模型
└── parameters.json # 传输给消费端的独立测量参数
```

运行所需的 OpenCV 和形状匹配消费端源码由目标程序提供，不塞进模板压缩包。包中不包含原图、目标裁剪图、训练数据、DICE、DLL、头文件或调用示例。产品使用 `ShapeTemplateConsumer/` 中的源码和 `IShapeTemplateConsumer` 接口；发布时可由控制台选择导入模板，模板文件放入独立的 `ShapeTemplates/` 目录。

## `model.yml`

这是直接导出的 OpenCV YAML 模型。根节点包含 `line2Dup::Detector::writeClass` 所需的 `class_id`、`pyramid_levels`、`template_pyramids` 等已训练特征金字塔，以及读取该模型所需的特征提取和金字塔配置。`poses` 将特征模板 ID 映射回训练的角度与尺度。`template_width`、`template_height` 是框选目标的参考像素尺寸。它们都是模型本身或匹配库读取/解释模型所需的数据，不是原图或重新训练材料。

模型文件不包含物理长度或其他业务自定义传输参数。消费端源码使用 OpenCV YAML 结构读取已训练特征与姿态；识别阈值、结果处理等调用策略由消费端的 C# 源码负责，不从参数 JSON 冒充模型字段。

## `parameters.json`

当前版本的字段固定如下，字段名大小写敏感：

```json
{
  "physicalWidthMillimeters": 12.5,
  "d": 2.74,
  "dUnit": "μm",
  "f": 16,
  "fUnit": "mm",
  "k0": 0.025,
  "k0Unit": "mm/px"
}
```

`physicalWidthMillimeters` 是用户独立填写的模板目标横向物理宽度，单位 mm。`d` 是图像传感器像元尺寸，单位必须由 `dUnit: "μm"` 标记；`f` 是镜头物理焦距，单位必须由 `fUnit: "mm"` 标记；`k0` 是模板横向宽度除以识别圆拟合直径所得的参考物理/像素比，单位必须由 `k0Unit: "mm/px"` 标记，不能取倒数。所有数值字段都必须是有限正数；`k0` 缺失或非正数表示模板参数配置未完成，消费端不得推测替代值。

这些参数与识别模型并列传输，但不参与特征提取、模型加载或图像匹配。升起高度 `h` 是运行时的实时拉伸位移，不写入模板包。消费端计算升起后比例时先将 `d` 从 μm/px 转为 mm/px，再使用 `X = k0 - h × d / f`，其中 `h`、`f` 均为 mm。

## 对接约定

- 每包一个识别目标；多个目标分别导入各自压缩包。
- ZIP 文件名默认 `shape-template.dctemplate.zip`；内部文件名固定为 `model.yml` 和 `parameters.json`。
- `model.yml` 为 UTF-8 OpenCV YAML；识别库及具体调用包装由消费端项目提供。
- 本仓库的 `ShapeTemplateConsumer/` 提供 C# 消费源码和主程序接口：从包加载模型与独立测量参数，并对单张图像返回多个目标的像素矩形。它不输出消费端 DLL；产品项目通过 NuGet 引用 OpenCvSharp 及其 Windows 运行库。
- `parameters.json` 为 UTF-8 JSON；消费端严格校验 `physicalWidthMillimeters`、`d`、`f`、`k0` 及三个单位标记。
- 包不携带运行库、源码、原图、裁剪图或训练数据；不依赖重新训练。
