# ECS

## 独立相机对正

在绿色包或安装目录中双击 `相机对正.lnk`，即可启动 DICE 移植的大恒相机对正工具。连接相机并开始采集后，可拍照制作模板，在实时画面中识别目标并查看中心像素偏差。原有的曝光、增益、手动保存和连续保存功能均可在该窗口使用。

发布目录中的 `CameraAlignment/` 包含独立的 win-x64 应用及其 .NET、C++、大恒 Galaxy 用户态组件和 OpenCV 运行库，复制时保留整个目录。相机或采集卡若需要系统级硬件驱动，仍由 Windows 或相应的设备驱动提供。

构建机安装 Visual Studio 2022 x64 C++ 工具、CMake 和与项目内 `GxIAPINET.dll` 匹配的 Galaxy SDK 后，可用 `dotnet publish .\CameraAlignment\CameraAlignment.csproj -c Release` 单独发布。Galaxy SDK 默认从 `%ProgramW6432%\Daheng Imaging\GalaxySDK` 读取，也可以用 MSBuild 属性 `GalaxySdkDirectory` 指定构建机上的安装位置。
