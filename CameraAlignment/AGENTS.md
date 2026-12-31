# 独立相机对正

- `MainWindow` 托管从 DICE 移植的 `CameraAlignmentView`。从 `View/CameraAlignmentViewModel*.cs` 定位采集、曝光、增益、保存和实时匹配。界面、参数、模板格式、识别与像素视口沿用 DICE。DICE 源码是只读参考，构建不引用其路径。
- `Services/DahengCameraSdkService.cs` 独占 Galaxy SDK；`VisionImageSaveQueue` 保留原保存流程。偏好、模板和 SDK 缓存在 `%LocalAppData%/CameraAlignment/`。应用启动只设置自身进程的 GenTL 和缓存路径。
- `Matching/ShapeMatchingService.cs` → `Native/bridge.cpp` → `Native/ShapeMatching/line2Dup.cpp`。原生桥接只导出训练、匹配和释放，沿用 DICE 的匹配参数和算法。仓库携带所用 OpenCV 4.13.0 头文件、导入库和原发行包的单个 x64 world DLL。更新时保持三者版本一致。
- 发布为 win-x64 自包含应用。项目按清单带齐 Galaxy 用户态组件、GenTL、OpenCV 和对应 C++ 运行库。构建机需要 VS 2022 x64 C++ 工具、CMake 和匹配的 Galaxy SDK，目标机使用随包用户态运行库。特殊采集卡或 USB 设备所需的系统级硬件驱动由 Windows 或设备驱动提供。
- 最窄发布检查为 `dotnet publish .\CameraAlignment\CameraAlignment.csproj -c Release`。检查 `CameraAlignment.exe`、本地原生依赖和 GenTL 子目录。绿色包和安装器验证分别遵循各自的指南。
- 原生输出路径使用 MSBuild 的 `NormalizePath`，兼容 VS 2022 的 `MSBuild.exe` 与 `dotnet`。修改原生构建接入时，使用 VS 的 MSBuild 构建解决方案，并验证独立发布和 Builder 打包。
