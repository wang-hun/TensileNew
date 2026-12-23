# Builder 发布流程导航

| 流程 | 文件 / 类 / 入口 | 修改边界 |
|---|---|---|
| 控制台选择与打包 | `Builder/Program.cs`、`Builder` | 先问是否试用；非试用再选择完整权限配置 `1` 或不携带 `2`；安装器传入完整参数时不重复询问 |
| 工业相机品牌 | `Builder/Program.cs`、`TensileNeW.csproj` | 每个产品包只绑定一个相机品牌；选择华睿 / 大恒后通过 `CameraSdkBrand` 条件编译且只发布对应托管 SDK，写入 `Setting.json` 的 `VisionCameraBrand`。单文件发布使用独立临时中间目录并清理，避免跨品牌复用旧依赖清单；供应商原生运行库由目标机安装，不随包复制 |
| 产品发布 | `Builder` 对主项目执行 `dotnet publish` | 目标固定为 `TensileNeW.csproj` Release、win-x64、自包含、单文件；不得把 `demo/`、`SamplingCapture/`、builder 或 installer 编入产品 |
| 产物目录 | builder 发布目录生成逻辑 | 读取主项目 `InformationalVersion` 生成目录名；只给试用版目录名追加 `-试用版` |
| 单文件断言 | 发布清理 / 校验流程 | 根目录 DLL 必须为 0；EXE、`NLog.config`、`start-ECS.cmd`、`Assets/`、`manuals/` 必须保留 |
| 形状模板导入 | `Builder/Program.cs`、`../../ShapeTemplateConsumer/ShapeTemplatePackageFile.cs` | 控制台询问是否导入 `.dctemplate.zip`；选择 `Y` 后弹出原生文件选择窗口并使用模块公共校验，取消则在清理输出前中止；复制到 `ShapeTemplates/` 后必须重新校验目标文件及大小，不得与标定 JSON 导入混用；安装器调用时以参数透传且不重复弹窗 |
| 启动脚本 | `start-{AssemblyName}.cmd` 生成逻辑 | 切换程序目录、运行 EXE、保存启动日志，非零退出时展示日志并暂停 |

不要在仓库根目录执行 builder 输出验证：builder 会清理历史发布目录。使用仓库外临时输出根。完整绿色版验收标准见仓库根 `AGENTS.md`。

Builder 主入口必须为 STA；启用 WPF 仅用于原生文件选择窗口，必须保留 `OutputType=Exe` 和 `DisableWinExeOutputInference=true`，不能丢失控制台。
