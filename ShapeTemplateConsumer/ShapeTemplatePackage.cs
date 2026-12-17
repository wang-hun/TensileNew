using System.IO.Compression;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ShapeTemplateIntegration;

/// <summary>Export-time recognition settings, independent of model poses and physical parameters.</summary>
public sealed record ShapeTemplateRecognitionOptions(
    [property: JsonRequired, JsonPropertyName("minimumAngle")] double MinimumAngle,
    [property: JsonRequired, JsonPropertyName("maximumAngle")] double MaximumAngle,
    [property: JsonRequired, JsonPropertyName("angleStep")] double AngleStep,
    [property: JsonRequired, JsonPropertyName("minimumScale")] double MinimumScale,
    [property: JsonRequired, JsonPropertyName("maximumScale")] double MaximumScale,
    [property: JsonRequired, JsonPropertyName("scaleStep")] double ScaleStep,
    [property: JsonRequired, JsonPropertyName("minimumSimilarity")] double MinimumSimilarity,
    [property: JsonRequired, JsonPropertyName("duplicateOverlap")] double DuplicateOverlap);

/// <summary>Validated contents of one DICE .dctemplate.zip package.</summary>
internal sealed class ShapeTemplatePackage
{
    private const int MaximumModelBytes = 64 * 1024 * 1024;
    private const int MaximumParametersBytes = 64 * 1024;
    private readonly byte[] modelYaml;

    private ShapeTemplatePackage(byte[] modelYaml, double physicalWidthMillimeters,
        double sensorPixelSizeMicrometers, double focalLengthMillimeters, double referenceMillimetersPerPixel,
        ShapeTemplateRecognitionOptions? recognitionOptions)
    {
        this.modelYaml = modelYaml;
        PhysicalWidthMillimeters = physicalWidthMillimeters;
        SensorPixelSizeMicrometers = sensorPixelSizeMicrometers;
        FocalLengthMillimeters = focalLengthMillimeters;
        ReferenceMillimetersPerPixel = referenceMillimetersPerPixel;
        RecognitionOptions = recognitionOptions;
    }

    /// <summary>The independently configured horizontal physical width stored in parameters.json.</summary>
    public double PhysicalWidthMillimeters { get; }

    /// <summary>The image sensor pixel size d, validated as micrometers.</summary>
    public double SensorPixelSizeMicrometers { get; }

    /// <summary>The physical focal length f, validated as millimeters.</summary>
    public double FocalLengthMillimeters { get; }

    /// <summary>The reference-plane physical-to-pixel ratio k0, validated as millimeters per pixel.</summary>
    public double ReferenceMillimetersPerPixel { get; }

    /// <summary>Null for legacy two-file packages; no training settings are inferred.</summary>
    public ShapeTemplateRecognitionOptions? RecognitionOptions { get; }

    internal byte[] ModelYaml => modelYaml;

    /// <summary>Reads the model, physical parameters and optional recognition configuration.</summary>
    public static ShapeTemplatePackage Load(string packagePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packagePath);

        using var file = File.OpenRead(packagePath);
        using var archive = new ZipArchive(file, ZipArchiveMode.Read, leaveOpen: false);
        if (archive.Entries.Count is not (2 or 3))
            throw new InvalidDataException("模板压缩包只能包含 model.yml、parameters.json 和可选的 recognition-options.json。");

        var modelEntry = FindUniqueEntry(archive, "model.yml");
        var parametersEntry = FindUniqueEntry(archive, "parameters.json");
        byte[] model = ReadBounded(modelEntry, MaximumModelBytes);
        byte[] parameters = ReadBounded(parametersEntry, MaximumParametersBytes);
        var recognitionOptions = archive.Entries.Count == 3
            ? ReadRecognitionOptions(FindUniqueEntry(archive, "recognition-options.json"))
            : null;

        try
        {
            var values = JsonSerializer.Deserialize<ShapeTemplateParameters>(parameters)
                ?? throw new InvalidDataException("parameters.json 为空。");
            if (!double.IsFinite(values.PhysicalWidthMillimeters) || values.PhysicalWidthMillimeters <= 0)
                throw new InvalidDataException("physicalWidthMillimeters 必须是有限正数（毫米）。");
            if (!double.IsFinite(values.D) || values.D <= 0)
                throw new InvalidDataException("d 必须是有限正数（微米）。");
            if (!string.Equals(values.DUnit, "μm", StringComparison.Ordinal))
                throw new InvalidDataException("dUnit 必须严格为 μm。不能将微米与毫米混用。");
            if (!double.IsFinite(values.F) || values.F <= 0)
                throw new InvalidDataException("f 必须是有限正数（毫米）。");
            if (!string.Equals(values.FUnit, "mm", StringComparison.Ordinal))
                throw new InvalidDataException("fUnit 必须严格为 mm。");
            if (!double.IsFinite(values.K0) || values.K0 <= 0)
                throw new InvalidDataException("k0 缺失或不是有限正数，模板参数配置未完成。");
            if (!string.Equals(values.K0Unit, "mm/px", StringComparison.Ordinal))
                throw new InvalidDataException("k0Unit 必须严格为 mm/px，k0 不能取倒数。");
            return new ShapeTemplatePackage(model, values.PhysicalWidthMillimeters,
                values.D, values.F, values.K0, recognitionOptions);
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException("parameters.json 格式无效；字段名区分大小写，数值字段必须使用 JSON number。", exception);
        }
    }

    private static ShapeTemplateRecognitionOptions ReadRecognitionOptions(ZipArchiveEntry entry)
    {
        ShapeTemplateRecognitionOptions values;
        try
        {
            values = JsonSerializer.Deserialize<ShapeTemplateRecognitionOptions>(ReadBounded(entry, MaximumParametersBytes))
                ?? throw new InvalidDataException("recognition-options.json 为空。");
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException("recognition-options.json 格式无效；八个字段必须完整、大小写正确且使用 JSON number。", exception);
        }

        if (!double.IsFinite(values.MinimumAngle) || !double.IsFinite(values.MaximumAngle) ||
            values.MinimumAngle > values.MaximumAngle)
            throw new InvalidDataException("recognition-options.json 的角度范围必须为有限数且 minimumAngle ≤ maximumAngle。");
        if (!double.IsFinite(values.AngleStep) || values.AngleStep <= 0)
            throw new InvalidDataException("recognition-options.json 的 angleStep 必须是有限正数。");
        if (!double.IsFinite(values.MinimumScale) || !double.IsFinite(values.MaximumScale) ||
            values.MinimumScale <= 0 || values.MaximumScale < values.MinimumScale)
            throw new InvalidDataException("recognition-options.json 的倍率范围必须为有限正数且 minimumScale ≤ maximumScale。");
        if (!double.IsFinite(values.ScaleStep) || values.ScaleStep <= 0)
            throw new InvalidDataException("recognition-options.json 的 scaleStep 必须是有限正数。");
        if (!double.IsFinite(values.MinimumSimilarity) || values.MinimumSimilarity < 0 || values.MinimumSimilarity > 100)
            throw new InvalidDataException("recognition-options.json 的 minimumSimilarity 必须在 0 到 100 之间。");
        if (!double.IsFinite(values.DuplicateOverlap) || values.DuplicateOverlap < 0 || values.DuplicateOverlap > 1)
            throw new InvalidDataException("recognition-options.json 的 duplicateOverlap 必须在 0 到 1 之间。");
        return values;
    }

    private static ZipArchiveEntry FindUniqueEntry(ZipArchive archive, string name)
    {
        var matches = archive.Entries.Where(entry => string.Equals(entry.FullName, name, StringComparison.Ordinal)).ToArray();
        if (matches.Length != 1)
            throw new InvalidDataException($"模板压缩包必须恰好包含一个 {name}。");
        return matches[0];
    }

    private static byte[] ReadBounded(ZipArchiveEntry entry, int maximumBytes)
    {
        if (entry.Length <= 0 || entry.Length > maximumBytes)
            throw new InvalidDataException($"{entry.FullName} 为空或超过允许大小。");

        using var input = entry.Open();
        using var output = new MemoryStream((int)entry.Length);
        var buffer = new byte[81920];
        int total = 0;
        int read;
        while ((read = input.Read(buffer, 0, buffer.Length)) != 0)
        {
            total = checked(total + read);
            if (total > maximumBytes)
                throw new InvalidDataException($"{entry.FullName} 解压后超过允许大小。");
            output.Write(buffer, 0, read);
        }
        return output.ToArray();
    }

    private sealed record ShapeTemplateParameters(
        [property: JsonPropertyName("physicalWidthMillimeters")] double PhysicalWidthMillimeters,
        [property: JsonPropertyName("d")] double D,
        [property: JsonPropertyName("dUnit")] string? DUnit,
        [property: JsonPropertyName("f")] double F,
        [property: JsonPropertyName("fUnit")] string? FUnit,
        [property: JsonPropertyName("k0")] double K0,
        [property: JsonPropertyName("k0Unit")] string? K0Unit);
}
