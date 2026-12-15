# ShapeTemplateConsumer 模块边界

本目录是当前分支专属的形状模板消费模块，不属于通用主干功能集合。目录内源码、说明和接口应作为一个整体保留；合并其他分支时，不得用对方版本覆盖或删除本目录，也不得把本目录并入其他同名模块。若目标分支没有该模块，保留本分支新增文件；若发生同路径冲突，先比较双方内容并只合并明确需要的变更，不得选择性丢弃模块文件。

## 职责

- 解析并校验 `.dctemplate.zip` 模板包。
- 提供 Debug 启动及打包工具共用的原生模板文件选择窗口；所选文件必须在窗口关闭前完成模块校验。
- 使用 OpenCvSharp 读取 line2Dup 模型并检测图像。
- 提供唯一的主程序接入契约：`IShapeTemplateConsumer` / `IShapeTemplateSession`。
- 维护模板模型、检测算法、选项校验和模块内部实现。

## 严格边界

- `MainWindow`、`Services`、`Models`、`Controls` 等目录只能依赖本目录公开的接口及接口 DTO；检测器与包解析器必须保持 `internal`，不得从模块外实例化或调用，也禁止复制识别算法。
- 所有模板选择、解析、模型生命周期、发布目录解析和检测逻辑必须留在本目录。模块外只能调用公开入口并消费会话接口返回的结果；附加调试器时调用 `SelectAndOpenExternal()`，发布运行时调用 `OpenSingleBundled()` 从 `AppContext.BaseDirectory/ShapeTemplates/` 定位唯一模板。
- 接口不暴露 `OpenCvSharp.Mat`、OpenCV 节点、native 指针或模块内部模型类型，避免依赖向主模块扩散。
- 唯一允许的 UI 是 `.dctemplate.zip` 原生文件选择及无效文件重选提示；不得在本模块新增产品页面、PLC/试验控制、相机采集、自动识别流程、持久化或设置项。
- 不新增独立 DLL/项目；该目录源码由 `TensileNeW.csproj` 编译。依赖只由主项目声明。
- 修改包格式或公开接口时，同步更新本目录 `README.md`、根 `AGENTS.md` 与 `Services/AGENTS.md` 的跨层导航。

## 发布依赖

- `OpenCvSharp4` 与 `OpenCvSharp4.runtime.win` 版本必须一致。
- builder 与 InstallerBuilder 通过链接本目录的包校验/选择源码复用同一实现；两者保持控制台 `Exe`，启用 WPF 仅用于原生文件选择器，入口必须为 STA。
- 发布由 builder 使用 win-x64、自包含、单文件以及 `IncludeNativeLibrariesForSelfExtract=true`；native 运行库应嵌入 EXE 并在运行时由 .NET 解压，不得遗留在 EXE 同级目录。若未来依赖变成不能嵌入的内容，只能放到明确命名的独立子目录并同步维护启动/加载路径及发布断言。
- 验证主项目构建和 builder 发布布局；builder 输出必须位于仓库外。
