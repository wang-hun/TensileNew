using System.IO;

namespace ShapeTemplateIntegration;

/// <summary>主程序与形状模板消费模块之间唯一的接入边界。</summary>
public interface IShapeTemplateConsumer
{
    IShapeTemplateSession Open(string packagePath);

    IShapeTemplateSession OpenBundled(string packageFileName);
}

/// <summary>一个已加载模板模型的检测会话。</summary>
public interface IShapeTemplateSession : IDisposable
{
    double PhysicalWidthMillimeters { get; }

    IReadOnlyList<ShapeDetectionResult> Detect(string imagePath, ShapeDetectionOptions? options = null);
}

/// <summary>OpenCvSharp 实现细节封装在 ShapeTemplateConsumer 模块内。</summary>
public sealed class ShapeTemplateConsumer : IShapeTemplateConsumer
{
    public IShapeTemplateSession Open(string packagePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packagePath);
        return new ShapeTemplateSession(new ShapeTemplateDetector(packagePath));
    }

    public IShapeTemplateSession OpenBundled(string packageFileName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageFileName);
        if (!string.Equals(Path.GetFileName(packageFileName), packageFileName, StringComparison.Ordinal))
            throw new ArgumentException("模板文件名不能包含目录路径。", nameof(packageFileName));

        string packagePath = Path.Combine(AppContext.BaseDirectory, "ShapeTemplates", packageFileName);
        return Open(packagePath);
    }

    private sealed class ShapeTemplateSession(ShapeTemplateDetector detector) : IShapeTemplateSession
    {
        public double PhysicalWidthMillimeters => detector.PhysicalWidthMillimeters;

        public IReadOnlyList<ShapeDetectionResult> Detect(string imagePath, ShapeDetectionOptions? options = null) =>
            detector.Detect(imagePath, options);

        public void Dispose()
        {
        }
    }
}
