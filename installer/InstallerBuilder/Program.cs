using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Xml.Linq;
using ShapeTemplateIntegration;

namespace InstallerBuilder;

internal static class Program
{
    private const string InstallerAssemblyName = "ECS-Installer";
    private const string DacuExecutableName = "DACU.exe";

    [STAThread]
    private static int Main()
    {
        ConfigureConsoleEncoding();

        try
        {
            string repositoryRoot = FindRepositoryRoot();
            PackageMode packageMode = AskPackageMode();
            bool newVisionProcessingIncluded = AskNewVisionProcessingEnabled();
            string cameraChoice = AskCameraBrand();
            string? templatePackagePath = AskShapeTemplatePackagePath();
            PackageInstaller(repositoryRoot, packageMode, newVisionProcessingIncluded, cameraChoice, templatePackagePath);
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 1;
        }
    }

    private static void PackageInstaller(string repositoryRoot, PackageMode packageMode, bool newVisionProcessingIncluded, string cameraChoice, string? templatePackagePath)
    {
        string mainProjectPath = Path.Combine(repositoryRoot, "TensileNeW.csproj");
        string builderProjectPath = Path.Combine(repositoryRoot, "builder", "Builder", "Builder.csproj");
        string builderDllPath = Path.Combine(
            repositoryRoot,
            "builder",
            "Builder",
            "bin",
            "Debug",
            "net8.0-windows10.0.19041.0",
            "Builder.dll");
        string installerProjectPath = Path.Combine(repositoryRoot, "installer", "Installer", "Installer.csproj");
        EnsureFileExists(mainProjectPath);
        EnsureFileExists(builderProjectPath);
        EnsureFileExists(builderDllPath);
        EnsureFileExists(installerProjectPath);

        string workingRoot = Path.Combine(Path.GetTempPath(), "EcsInstallerBuilder", Guid.NewGuid().ToString("N"));
        string payloadRoot = Path.Combine(workingRoot, "payload-root");
        string payloadZip = Path.Combine(workingRoot, "payload.zip");
        string publishDirectory = Path.Combine(AppContext.BaseDirectory, "publish");
        ProjectVersion projectVersion = ReadProjectVersion(mainProjectPath);

        try
        {
            Directory.CreateDirectory(payloadRoot);
            Console.WriteLine("正在生成安装器内容物...");
            RunProcess(
                "dotnet",
                $"exec {Quote(builderDllPath)} pack " +
                $"{Quote(mainProjectPath)} Release {Quote(payloadRoot)} {GetBuilderPackageArguments(packageMode)} {(newVisionProcessingIncluded ? "Y" : "N")} {cameraChoice} " +
                $"{Quote(templatePackagePath ?? "-")}");

            EnsurePayloadFileExists(payloadRoot, DacuExecutableName);
            EnsureShapeTemplateInPayload(payloadRoot, templatePackagePath);
            ZipFile.CreateFromDirectory(payloadRoot, payloadZip, CompressionLevel.Optimal, includeBaseDirectory: false);
            EnsureShapeTemplateInPayloadArchive(payloadZip, templatePackagePath);

            DeleteDirectoryIfExists(publishDirectory);
            Directory.CreateDirectory(publishDirectory);
            Console.WriteLine("正在发布安装器...");
            RunProcess(
                "dotnet",
                $"publish {Quote(installerProjectPath)} -c Release -r win-x64 --self-contained true " +
                "--no-restore " +
                "-p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true " +
                $"-p:InstallerPayloadZip={Quote(payloadZip)} " +
                $"-p:Version={Quote(projectVersion.Version)} -p:AssemblyVersion={Quote(projectVersion.Version)} " +
                $"-p:FileVersion={Quote(projectVersion.Version)} -p:InformationalVersion={Quote(projectVersion.InformationalVersion)} " +
                $"-p:DebugType=None -p:DebugSymbols=false -o {Quote(publishDirectory)}");

            DeleteFileIfExists(Path.Combine(publishDirectory, InstallerAssemblyName + ".pdb"));
            DeleteFileIfExists(Path.Combine(publishDirectory, InstallerAssemblyName + ".xml"));
            EnsureSingleFileInstaller(publishDirectory);
            Console.WriteLine($"安装器已生成：{publishDirectory}");
        }
        finally
        {
            DeleteDirectoryIfExists(workingRoot);
        }
    }

    private static string AskCameraBrand()
    {
        while (true)
        {
            Console.Write("选择本版本绑定的相机品牌：1. 华睿 2. 大恒 (1/2): ");
            string? answer = Console.ReadLine()?.Trim();
            if (answer is null) throw new EndOfStreamException("控制台输入已关闭。");
            if (answer is "1" or "2") return answer;
            Console.WriteLine("请输入 1 或 2。");
        }
    }

    private static string? AskShapeTemplatePackagePath()
    {
        while (true)
        {
            Console.Write("是否导入形状模板包（.dctemplate.zip）？输入 Y/N: ");
            string? answer = Console.ReadLine()?.Trim();
            if (string.Equals(answer, "N", StringComparison.OrdinalIgnoreCase)) return null;
            if (!string.Equals(answer, "Y", StringComparison.OrdinalIgnoreCase))
            {
                Console.WriteLine("请输入 Y 或 N。");
                continue;
            }

            Console.WriteLine("请在弹出的文件选择窗口中选择形状模板包；取消将中止安装器构建。");
            string? path = ShapeTemplatePackageFile.Select();
            if (path is null)
                throw new OperationCanceledException("已取消选择形状模板包，安装器构建已中止。");
            return path;
        }
    }

    private static bool AskNewVisionProcessingEnabled()
    {
        while (true)
        {
            Console.Write("是否包含新视觉处理模块？(Y/N): ");
            string? answer = Console.ReadLine()?.Trim();
            if (string.Equals(answer, "Y", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (string.Equals(answer, "N", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            Console.WriteLine("请输入 Y 或 N。");
        }
    }

    private static PackageMode AskPackageMode()
    {
        while (true)
        {
            Console.Write("是否生成试用版安装器？(Y/N): ");
            string? answer = Console.ReadLine();
            if (string.Equals(answer?.Trim(), "Y", StringComparison.OrdinalIgnoreCase))
            {
                return PackageMode.Trial;
            }

            if (string.Equals(answer?.Trim(), "N", StringComparison.OrdinalIgnoreCase))
            {
                return AskNonTrialPackageMode();
            }

            Console.WriteLine("请输入 Y 或 N。");
        }
    }

    private static PackageMode AskNonTrialPackageMode()
    {
        while (true)
        {
            Console.Write("请选择非试用版模式：1. 带完整版权限配置文件 2. 不带完整版权限配置文件 (1/2): ");
            string? answer = Console.ReadLine();
            if (answer?.Trim() is "1")
            {
                return PackageMode.Full;
            }

            if (answer?.Trim() is "2")
            {
                return PackageMode.WithoutFullPermissionConfiguration;
            }

            Console.WriteLine("请输入 1 或 2。");
        }
    }

    private static string GetBuilderPackageArguments(PackageMode packageMode) => packageMode switch
    {
        PackageMode.Trial => "Y",
        PackageMode.Full => "N 1",
        PackageMode.WithoutFullPermissionConfiguration => "N 2",
        _ => throw new ArgumentOutOfRangeException(nameof(packageMode))
    };

    private enum PackageMode
    {
        Trial,
        Full,
        WithoutFullPermissionConfiguration
    }

    private static void EnsureSingleFileInstaller(string publishDirectory)
    {
        string installerPath = Path.Combine(publishDirectory, InstallerAssemblyName + ".exe");
        if (!File.Exists(installerPath))
        {
            throw new FileNotFoundException("Installer publish did not produce the expected executable.", installerPath);
        }

        string[] looseDlls = Directory.EnumerateFiles(publishDirectory, "*.dll", SearchOption.TopDirectoryOnly).ToArray();
        if (looseDlls.Length > 0)
        {
            throw new InvalidOperationException("Installer publish left loose DLL(s): " + string.Join(", ", looseDlls));
        }
    }

    private static ProjectVersion ReadProjectVersion(string projectPath)
    {
        XDocument project = XDocument.Load(projectPath);
        string version = project.Descendants("Version").Select(element => element.Value.Trim()).FirstOrDefault() ?? "1.0.0";
        string informationalVersion = project.Descendants("InformationalVersion").Select(element => element.Value.Trim()).FirstOrDefault() ?? version;
        return new ProjectVersion(version, informationalVersion);
    }

    private static string FindRepositoryRoot()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "TensileNeW.csproj")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("无法定位 TensileNeW.csproj。");
    }

    private static void RunDotnet(string arguments)
    {
        RunProcess("dotnet", arguments);
    }

    private static void RunProcess(string fileName, string arguments)
    {
        using Process process = new()
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            }
        };

        process.OutputDataReceived += (_, eventArgs) =>
        {
            if (!string.IsNullOrWhiteSpace(eventArgs.Data))
            {
                Console.WriteLine(eventArgs.Data);
            }
        };
        process.ErrorDataReceived += (_, eventArgs) =>
        {
            if (!string.IsNullOrWhiteSpace(eventArgs.Data))
            {
                Console.Error.WriteLine(eventArgs.Data);
            }
        };

        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        process.WaitForExit();

        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"dotnet exited with code {process.ExitCode}.");
        }
    }

    private static void ConfigureConsoleEncoding()
    {
        const uint Utf8CodePage = 65001;
        SetConsoleCP(Utf8CodePage);
        SetConsoleOutputCP(Utf8CodePage);

        Encoding utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        Console.InputEncoding = utf8;
        Console.OutputEncoding = utf8;
    }

    private static void EnsureFileExists(string path)
    {
        if (!File.Exists(path))
        {
            throw new FileNotFoundException("Required project was not found.", path);
        }
    }

    private static void EnsurePayloadFileExists(string payloadRoot, string fileName)
    {
        string[] matches = Directory
            .EnumerateFiles(payloadRoot, fileName, SearchOption.AllDirectories)
            .ToArray();
        if (matches.Length == 0)
        {
            throw new FileNotFoundException(
                "The installer payload is missing the required file.",
                Path.Combine(payloadRoot, fileName));
        }

        if (matches.Length > 1)
        {
            throw new InvalidOperationException(
                $"The installer payload contains multiple copies of the required file: {fileName}");
        }

    }

    private static void EnsureShapeTemplateInPayload(string payloadRoot, string? templatePackagePath)
    {
        if (templatePackagePath is null) return;

        string sourcePath = ShapeTemplatePackageFile.Validate(templatePackagePath);
        string fileName = Path.GetFileName(sourcePath);
        string[] matches = Directory
            .EnumerateFiles(payloadRoot, fileName, SearchOption.AllDirectories)
            .Where(path => string.Equals(
                Path.GetFileName(Path.GetDirectoryName(path)),
                "ShapeTemplates",
                StringComparison.OrdinalIgnoreCase))
            .ToArray();

        if (matches.Length != 1)
            throw new InvalidOperationException(
                $"安装器 payload 必须且只能包含一个 ShapeTemplates/{fileName}，实际为 {matches.Length} 个。");

        string payloadTemplatePath = ShapeTemplatePackageFile.Validate(matches[0]);
        if (new FileInfo(sourcePath).Length != new FileInfo(payloadTemplatePath).Length)
            throw new InvalidDataException("安装器 payload 中的形状模板大小与源文件不一致。");
    }

    private static void EnsureShapeTemplateInPayloadArchive(string payloadZip, string? templatePackagePath)
    {
        if (templatePackagePath is null) return;

        string sourcePath = ShapeTemplatePackageFile.Validate(templatePackagePath);
        string fileName = Path.GetFileName(sourcePath);
        using ZipArchive archive = ZipFile.OpenRead(payloadZip);
        ZipArchiveEntry[] matches = archive.Entries
            .Where(entry => entry.FullName.Replace('\\', '/').EndsWith(
                $"/ShapeTemplates/{fileName}",
                StringComparison.OrdinalIgnoreCase))
            .ToArray();

        if (matches.Length != 1)
            throw new InvalidOperationException(
                $"安装器 payload ZIP 必须且只能包含一个 ShapeTemplates/{fileName}，实际为 {matches.Length} 个。");

        if (matches[0].Length != new FileInfo(sourcePath).Length)
            throw new InvalidDataException("安装器 payload ZIP 中的形状模板大小与源文件不一致。");
    }

    private static void DeleteDirectoryIfExists(string path)
    {
        if (!Directory.Exists(path))
        {
            return;
        }

        ClearReadOnlyAttributes(path);
        Directory.Delete(path, recursive: true);
    }

    private static void ClearReadOnlyAttributes(string path)
    {
        foreach (string file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }

        foreach (string directory in Directory.EnumerateDirectories(path, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(directory, FileAttributes.Normal);
        }

        File.SetAttributes(path, FileAttributes.Normal);
    }

    private static void DeleteFileIfExists(string path)
    {
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }

    private static string Quote(string value) => "\"" + value.Replace("\"", "\\\"") + "\"";

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetConsoleCP(uint codePage);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetConsoleOutputCP(uint codePage);

    private sealed record ProjectVersion(string Version, string InformationalVersion);
}
