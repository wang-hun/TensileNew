using Microsoft.Win32;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;

namespace ShapeTemplateIntegration;

/// <summary>形状模板包的公共选择与结构校验入口。</summary>
public static class ShapeTemplatePackageFile
{
    public const string FileExtension = ".dctemplate.zip";

    public static string Validate(string packagePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packagePath);

        string fullPath = Path.GetFullPath(packagePath.Trim().Trim('"'));
        if (!File.Exists(fullPath))
            throw new FileNotFoundException("形状模板包不存在。", fullPath);
        if (!fullPath.EndsWith(FileExtension, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("仅支持 .dctemplate.zip 形状模板包；该文件不是标定 JSON。");

        _ = ShapeTemplatePackage.Load(fullPath);
        return fullPath;
    }

    public static string? Select(Action<string>? additionalValidator = null)
    {
        var dialog = new OpenFileDialog
        {
            Title = "选择形状模板包",
            Filter = "形状模板包 (*.dctemplate.zip)|*.dctemplate.zip",
            Multiselect = false,
            CheckFileExists = true,
            CheckPathExists = true,
            RestoreDirectory = true
        };

        string? validatedPath = null;
        dialog.FileOk += (_, eventArgs) =>
        {
            try
            {
                validatedPath = Validate(dialog.FileName);
                additionalValidator?.Invoke(validatedPath);
            }
            catch (Exception exception)
            {
                validatedPath = null;
                eventArgs.Cancel = true;
                MessageBox.Show(
                    $"所选形状模板包无效或无法读取：{exception.Message}\n\n请重新选择 .dctemplate.zip 文件，或点击“取消”。",
                    "形状模板包错误",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        };

        return dialog.ShowDialog() == true ? validatedPath : null;
    }

    internal static void ShowDebugSelectionPrompt()
    {
        try
        {
            if (GetConsoleWindow() != IntPtr.Zero || AllocConsole())
            {
                Console.OutputEncoding = new System.Text.UTF8Encoding(false);
                Console.WriteLine("请选择弹出窗口中的形状模板包（.dctemplate.zip）；取消则本次调试不加载形状模板。");
            }
        }
        catch
        {
            // 文件选择窗口仍会正常显示；控制台提示失败不应阻止调试启动。
        }
    }

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetConsoleWindow();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AllocConsole();
}
