using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.ComponentModel;

namespace ShapeTemplateIntegration;

/// <summary>Private P/Invoke boundary for the packaged line2Dup native matcher.</summary>
internal static class ShapeTemplateNative
{
    private const string LibraryName = "ShapeTemplateNative";

    static ShapeTemplateNative()
    {
        NativeLibrary.SetDllImportResolver(typeof(ShapeTemplateNative).Assembly,
            (name, assembly, path) => string.Equals(name, LibraryName, StringComparison.OrdinalIgnoreCase)
                ? LoadNativeLibrary(assembly)
                : IntPtr.Zero);
    }

    internal static IntPtr LoadModel(byte[] yaml)
    {
        var error = new StringBuilder(2048);
        IntPtr handle = ShapeLoadModel(yaml, yaml.Length, error, error.Capacity);
        if (handle == IntPtr.Zero)
            throw new InvalidDataException($"无法还原 native line2Dup 模型：{error}");
        return handle;
    }

    internal static IReadOnlyList<ShapeDetectionResult> MatchBgra32(IntPtr detector,
        byte[] pixels, int width, int height, int stride, ShapeDetectionOptions options)
    {
        ShapeDetectionRegion region = options.Region ?? new ShapeDetectionRegion(0, 0, width, height);
        return InvokeMatch((matches, error) => ShapeMatchBgra32(detector, pixels, width, height, stride,
            options.MinimumScore, options.MaximumOverlap, region.X, region.Y, region.Width, region.Height,
            matches, matches.Length, error, error.Capacity), options.MaximumResults);
    }

    internal static IReadOnlyList<ShapeDetectionResult> MatchGray8(IntPtr detector,
        byte[] pixels, int width, int height, int stride, ShapeDetectionOptions options)
    {
        ShapeDetectionRegion region = options.Region ?? new ShapeDetectionRegion(0, 0, width, height);
        return InvokeMatch((matches, error) => ShapeMatchGray8(detector, pixels, width, height, stride,
            options.MinimumScore, options.MaximumOverlap, region.X, region.Y, region.Width, region.Height,
            matches, matches.Length, error, error.Capacity), options.MaximumResults);
    }

    internal static IReadOnlyList<ShapeDetectionResult> MatchEncoded(IntPtr detector,
        byte[] encodedImage, ShapeDetectionOptions options)
    {
        return InvokeMatch((matches, error) => ShapeMatchEncoded(detector, encodedImage, encodedImage.Length,
            options.MinimumScore, options.MaximumOverlap, matches, matches.Length, error, error.Capacity), options.MaximumResults);
    }

    internal static void Destroy(IntPtr handle)
    {
        if (handle != IntPtr.Zero) ShapeDestroy(handle);
    }

    private static IReadOnlyList<ShapeDetectionResult> InvokeMatch(
        Func<NativeMatch[], StringBuilder, int> invoke, int maximumResults)
    {
        var matches = new NativeMatch[maximumResults];
        var error = new StringBuilder(2048);
        int count = invoke(matches, error);
        if (count < 0) throw new InvalidOperationException($"native line2Dup 匹配失败：{error}");
        return matches.Take(count).Select(match =>
            new ShapeDetectionResult(match.X, match.Y, match.Width, match.Height,
                match.Angle, match.Scale, match.Score)).ToArray();
    }

    private static IntPtr LoadNativeLibrary(Assembly assembly)
    {
        string baseDirectory = AppContext.BaseDirectory;
        string nativeDirectory = Path.Combine(baseDirectory, "ShapeTemplateNative");
        string nativePath = Path.Combine(nativeDirectory, LibraryName + ".dll");
        string opencvPath = Path.Combine(nativeDirectory, "opencv_world4130.dll");
        const uint loadLibrarySearchDllLoadDir = 0x00000100;
        const uint loadLibrarySearchDefaultDirs = 0x00001000;
        const uint searchFlags = loadLibrarySearchDllLoadDir | loadLibrarySearchDefaultDirs;

        if (File.Exists(opencvPath) && LoadLibraryEx(opencvPath, IntPtr.Zero, searchFlags) == IntPtr.Zero)
            throw new Win32Exception(Marshal.GetLastWin32Error(), $"无法加载 OpenCV 原生运行库：{opencvPath}");
        if (!File.Exists(nativePath))
            throw new DllNotFoundException($"未找到模板识别 native 运行库：{nativePath}");
        IntPtr handle = LoadLibraryEx(nativePath, IntPtr.Zero, searchFlags);
        return handle != IntPtr.Zero
            ? handle
            : throw new Win32Exception(Marshal.GetLastWin32Error(), $"无法加载模板识别 native 运行库：{nativePath}");
    }

    [DllImport("kernel32.dll", EntryPoint = "LoadLibraryExW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadLibraryEx(string fileName, IntPtr file, uint flags);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeMatch
    {
        public int X, Y, Width, Height;
        public float Angle, Scale, Score;
    }

    [DllImport(LibraryName, EntryPoint = "shape_load_model", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr ShapeLoadModel(byte[] yaml, int yamlLength, StringBuilder error, int errorCapacity);

    [DllImport(LibraryName, EntryPoint = "shape_match_bgra32", CallingConvention = CallingConvention.Cdecl)]
    private static extern int ShapeMatchBgra32(IntPtr detector, byte[] pixels, int width, int height, int stride,
        float threshold, float overlap, int regionX, int regionY, int regionWidth, int regionHeight,
        [Out] NativeMatch[] output, int capacity, StringBuilder error, int errorCapacity);

    [DllImport(LibraryName, EntryPoint = "shape_match_gray8", CallingConvention = CallingConvention.Cdecl)]
    private static extern int ShapeMatchGray8(IntPtr detector, byte[] pixels, int width, int height, int stride,
        float threshold, float overlap, int regionX, int regionY, int regionWidth, int regionHeight,
        [Out] NativeMatch[] output, int capacity, StringBuilder error, int errorCapacity);

    [DllImport(LibraryName, EntryPoint = "shape_match_encoded", CallingConvention = CallingConvention.Cdecl)]
    private static extern int ShapeMatchEncoded(IntPtr detector, byte[] encoded, int encodedLength,
        float threshold, float overlap, [Out] NativeMatch[] output, int capacity, StringBuilder error, int errorCapacity);

    [DllImport(LibraryName, EntryPoint = "shape_destroy", CallingConvention = CallingConvention.Cdecl)]
    private static extern void ShapeDestroy(IntPtr detector);
}
