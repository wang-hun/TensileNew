using System.IO.Compression;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ShapeTemplateIntegration;

/// <summary>Validated contents of one DICE .dctemplate.zip package.</summary>
internal sealed class ShapeTemplatePackage
{
    private const int MaximumModelBytes = 64 * 1024 * 1024;
    private const int MaximumParametersBytes = 64 * 1024;
    private readonly byte[] modelYaml;

    private ShapeTemplatePackage(byte[] modelYaml, double physicalWidthMillimeters,
        double sensorPixelSizeMicrometers, double focalLengthMillimeters, double referenceMillimetersPerPixel)
    {
        this.modelYaml = modelYaml;
        PhysicalWidthMillimeters = physicalWidthMillimeters;
        SensorPixelSizeMicrometers = sensorPixelSizeMicrometers;
        FocalLengthMillimeters = focalLengthMillimeters;
        ReferenceMillimetersPerPixel = referenceMillimetersPerPixel;
    }

    /// <summary>The independently configured horizontal physical width stored in parameters.json.</summary>
    public double PhysicalWidthMillimeters { get; }

    /// <summary>The image sensor pixel size d, validated as micrometers.</summary>
    public double SensorPixelSizeMicrometers { get; }

    /// <summary>The physical focal length f, validated as millimeters.</summary>
    public double FocalLengthMillimeters { get; }

    /// <summary>The reference-plane physical-to-pixel ratio k0, validated as millimeters per pixel.</summary>
    public double ReferenceMillimetersPerPixel { get; }

    internal byte[] ModelYaml => modelYaml;

    /// <summary>Reads and validates the fixed model.yml and parameters.json entries.</summary>
    public static ShapeTemplatePackage Load(string packagePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packagePath);

        using var file = File.OpenRead(packagePath);
        using var archive = new ZipArchive(file, ZipArchiveMode.Read, leaveOpen: false);
        if (archive.Entries.Count != 2)
            throw new InvalidDataException("模板压缩包必须且只能包含 model.yml 与 parameters.json。");

        var modelEntry = FindUniqueEntry(archive, "model.yml");
        var parametersEntry = FindUniqueEntry(archive, "parameters.json");
        byte[] model = ReadBounded(modelEntry, MaximumModelBytes);
        byte[] parameters = ReadBounded(parametersEntry, MaximumParametersBytes);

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
                values.D, values.F, values.K0);
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException("parameters.json 格式无效；字段名区分大小写，数值字段必须使用 JSON number。", exception);
        }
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
