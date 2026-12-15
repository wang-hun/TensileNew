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

    private ShapeTemplatePackage(byte[] modelYaml, double physicalWidthMillimeters)
    {
        this.modelYaml = modelYaml;
        PhysicalWidthMillimeters = physicalWidthMillimeters;
    }

    /// <summary>The independently configured horizontal physical width stored in parameters.json.</summary>
    public double PhysicalWidthMillimeters { get; }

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
            return new ShapeTemplatePackage(model, values.PhysicalWidthMillimeters);
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException("parameters.json 格式无效或缺少 physicalWidthMillimeters。", exception);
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
        [property: JsonPropertyName("physicalWidthMillimeters")] double PhysicalWidthMillimeters);
}
