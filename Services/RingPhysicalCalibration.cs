using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32;
using NLog;

namespace TensileNeW.Services;

public sealed record RingPixelRadii(double InnerRadius, double OuterRadius);

public sealed record RingPhysicalDimensions(double OuterDiameterMillimeters, double InnerDiameterMillimeters, double HeightMillimeters);
public sealed record RingReference2Diameters(double OuterDiameterMillimeters, double InnerDiameterMillimeters);
public sealed record RingPhysicalReference(double OuterDiameterMillimeters, double InnerDiameterMillimeters, double ThicknessMillimeters);
public readonly record struct RingMeasurementCorrectionCoefficients(
    double OuterDiameterCorrectionCoefficientK,
    double InnerDiameterCorrectionCoefficientS);
public sealed record RingDefectWindowMeasurements(
    double ExistingThicknessMillimeters,
    RingPhysicalReference? Reference2,
    double? DisplayedInnerDiameterMillimeters,
    double? OuterDiameterMillimeters,
    double? DisplayedThicknessMillimeters);

public sealed class RingPhysicalCalibration
{
    private static readonly Logger Logger = LogManager.GetCurrentClassLogger();
    public const string FileName = "dice-calibration.json";
    private const string SchemaName = "dice-calibration";
    private const double MinimumDenominatorRatio = 1e-12;
    private const double MinimumNumeratorRatio = 1e-12;
    private const double DefectDisplayDiameterSpanMultiplier = 1.8d;
    private const int MaximumCalibrationFileBytes = 1024 * 1024;

    private RingPhysicalCalibration(double m, double d10, double alphaDegrees, double h, double? dt, double? focalLengthMillimeters, double? pixelSizeMicrometers)
    {
        M = m;
        D10 = d10;
        H = h;
        Dt = dt;
        FocalLengthMillimeters = focalLengthMillimeters;
        PixelSizeMicrometers = pixelSizeMicrometers;
        CotAlpha = 1d / Math.Tan(alphaDegrees * Math.PI / 180d);
        if (!double.IsFinite(CotAlpha) || CotAlpha <= 0d)
            throw new InvalidDataException("alpha 无法计算有效的 cot 值。");
    }

    public double M { get; }
    public double D10 { get; }
    public double H { get; }
    public double? Dt { get; }
    public double? FocalLengthMillimeters { get; }
    public double? PixelSizeMicrometers { get; }
    public double CotAlpha { get; }
    public static RingPhysicalCalibration? Current { get; private set; }
    public static string? LoadError { get; private set; }
    public static void Initialize()
    {
        try
        {
            bool isDebugging = Debugger.IsAttached;
            string? path = isDebugging ? SelectDebugCalibrationFile() : Path.Combine(AppContext.BaseDirectory, FileName);
            if (path is null)
            {
                Current = null;
                LoadError = "未选择标定文件。";
                Logger.Warn(LoadError);
                return;
            }

            string runtimePath = Path.Combine(AppContext.BaseDirectory, FileName);
            if (isDebugging && !string.Equals(Path.GetFullPath(path), Path.GetFullPath(runtimePath), StringComparison.OrdinalIgnoreCase))
                File.Copy(path, runtimePath, overwrite: true);
            Current = Load(runtimePath);
            LoadError = null;
            Logger.Info("已加载物理尺寸标定文件：{0}", runtimePath);
        }
        catch (Exception exception)
        {
            Current = null;
            LoadError = $"标定文件加载失败：{exception.Message}";
            Logger.Error(exception, LoadError);
        }
    }

    public static RingPhysicalCalibration Load(string path)
    {
        using FileStream stream = File.OpenRead(path);
        if (stream.Length > MaximumCalibrationFileBytes)
            throw new InvalidDataException("标定文件超过 1 MB，无法加载。");
        using JsonDocument document = JsonDocument.Parse(stream);
        JsonElement root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("schema", out JsonElement schema) || schema.ValueKind != JsonValueKind.String || schema.GetString() != SchemaName)
            throw new InvalidDataException("schema 必须为 dice-calibration。");

        double m = ReadPositiveNumber(root, "m");
        double d10 = ReadPositiveNumber(root, "D10");
        double alpha = ReadPositiveNumber(root, "alpha");
        double h = ReadPositiveNumber(root, "H");
        double? dt = ReadOptionalPositiveNumber(root, "Dt");
        double? focalLengthMillimeters = ReadOptionalPositiveNumber(root, "F");
        double? pixelSizeMicrometers = ReadOptionalPositiveNumber(root, "s");
        ValidateUnit(root, "mUnit", "pixel/mm");
        ValidateUnit(root, "D10Unit", "mm");
        ValidateUnit(root, "alphaUnit", "deg");
        ValidateUnit(root, "HUnit", "mm");
        if (alpha >= 90d) throw new InvalidDataException("alpha 必须大于 0 且小于 90 度。");
        return new RingPhysicalCalibration(m, d10, alpha, h, dt, focalLengthMillimeters, pixelSizeMicrometers);
    }

    /// <summary>
    /// 公式1（已知桌面标定参数）分别用内、外像素直径求物理内径和外径，并由内径求高度：
    /// Dx = px * [2(H-z10)cot(alpha)-D10] / [2mHcot(alpha)-px]；
    /// zx = z10 + (D10-Dx)/(2cot(alpha))。
    /// 本类把内外像素半径乘 2 作为 px，alpha 按斜边与水平面的夹角解释。
    /// </summary>
    /// <param name="z10">已知 D10 截面到桌面的高度，单位 mm。</param>
    /// <param name="pixelInnerRadius">识别得到的内圆像素半径，单位 pixel。</param>
    /// <param name="pixelOuterRadius">识别得到的外圆像素半径，单位 pixel。</param>
    /// <returns>公式1得到的物理外径、物理内径和由物理内径推得的高度，单位均为 mm。</returns>
    public RingPhysicalDimensions Calculate(double z10, double pixelInnerRadius, double pixelOuterRadius)
    {
        if (!double.IsFinite(z10)) throw new ArgumentOutOfRangeException(nameof(z10), "停机位移不是有效数值。");
        if (!double.IsFinite(pixelInnerRadius) || pixelInnerRadius <= 0d)
            throw new ArgumentOutOfRangeException(nameof(pixelInnerRadius), "像素内圆半径必须是正的有限数值。");
        if (!double.IsFinite(pixelOuterRadius) || pixelOuterRadius <= 0d)
            throw new ArgumentOutOfRangeException(nameof(pixelOuterRadius), "像素外圆半径必须是正的有限数值。");

        double innerDiameter = CalculateDiameter(z10, pixelInnerRadius * 2d);
        double outerDiameter = CalculateDiameter(z10, pixelOuterRadius * 2d);
        double height = z10 + (D10 - innerDiameter) / (2d * CotAlpha);
        if (!double.IsFinite(height))
            throw new InvalidDataException("计算得到的物理尺寸无效，请检查停机位移、像素半径及标定参数。");
        return new RingPhysicalDimensions(outerDiameter, innerDiameter, height);
    }

    /// <summary>
    /// 按原有计算确定外径，再对原输出厚度应用系数，沿该外径向内推算最终内径。
    /// </summary>
    public RingDefectWindowMeasurements CalculateDefectWindowMeasurements(
        double originalZ10,
        RingPhysicalDimensions originalDimensions,
        double correctedInnerDiameter,
        double pixelInnerRadius,
        double pixelOuterRadius,
        double innerDiameterCorrectionCoefficientS)
    {
        ArgumentNullException.ThrowIfNull(originalDimensions);
        if (!double.IsFinite(originalZ10))
            throw new ArgumentOutOfRangeException(nameof(originalZ10), "停机位移不是有效数值。");
        if (!double.IsFinite(correctedInnerDiameter) || correctedInnerDiameter <= 0d)
            throw new ArgumentOutOfRangeException(nameof(correctedInnerDiameter), "修正后的圆环内直径不是有效数值。");
        if (!double.IsFinite(innerDiameterCorrectionCoefficientS) || innerDiameterCorrectionCoefficientS < 0d)
            throw new ArgumentOutOfRangeException(nameof(innerDiameterCorrectionCoefficientS), "内推内径系数S必须是非负的有限数值。");

        double existingThickness = CalculateWallThickness(originalDimensions);
        RingPhysicalReference reference2;
        double outerDiameter;
        double preliminaryThickness;

        try
        {
            RingPhysicalDimensions reference2Dimensions = Calculate(
                originalZ10 + existingThickness,
                pixelInnerRadius,
                pixelOuterRadius);
            double reference2Thickness = CalculateWallThickness(reference2Dimensions);
            reference2 = new RingPhysicalReference(
                reference2Dimensions.OuterDiameterMillimeters,
                reference2Dimensions.InnerDiameterMillimeters,
                reference2Thickness);

            double reference2MidDiameter = reference2.InnerDiameterMillimeters + reference2.ThicknessMillimeters;
            double preliminaryInnerDiameter = (correctedInnerDiameter + reference2MidDiameter) / 2d;
            outerDiameter = preliminaryInnerDiameter + DefectDisplayDiameterSpanMultiplier * existingThickness;
            preliminaryThickness = (outerDiameter - preliminaryInnerDiameter) / 2d;
            if (!double.IsFinite(preliminaryInnerDiameter) || preliminaryInnerDiameter <= 0d ||
                !double.IsFinite(outerDiameter) || outerDiameter <= 0d ||
                !double.IsFinite(preliminaryThickness) || preliminaryThickness < 0d)
                throw new InvalidDataException("根据参考值2计算得到的显示直径无效。");
        }
        catch (Exception exception)
        {
            Logger.Warn(exception, "公式1参考值2计算失败。");
            return new RingDefectWindowMeasurements(existingThickness, null, correctedInnerDiameter, null, null);
        }

        double displayedThickness = preliminaryThickness * innerDiameterCorrectionCoefficientS;
        double displayedInnerDiameter = outerDiameter - 2d * displayedThickness;
        if (!double.IsFinite(displayedInnerDiameter) || displayedInnerDiameter <= 0d)
        {
            Logger.Warn("内推内径系数S {0} 使圆环内径无效。", innerDiameterCorrectionCoefficientS);
            return new RingDefectWindowMeasurements(existingThickness, reference2, null, outerDiameter, null);
        }

        return new RingDefectWindowMeasurements(existingThickness, reference2, displayedInnerDiameter, outerDiameter, displayedThickness);
    }

    public static RingMeasurementCorrectionCoefficients CalculateAdjustedMeasurementCoefficients(
        RingMeasurementCorrectionCoefficients original,
        double displayedInnerDiameter,
        double displayedOuterDiameter,
        double actualInnerDiameter,
        double actualOuterDiameter)
    {
        double originalK = original.OuterDiameterCorrectionCoefficientK;
        double originalS = original.InnerDiameterCorrectionCoefficientS;
        if (!double.IsFinite(originalK) || originalK is < 0d or > 2d)
            throw new InvalidDataException("原外推外径系数K必须在 0 到 2 之间。");
        if (!double.IsFinite(originalS) || originalS <= 0d)
            throw new InvalidDataException("原内推内径系数S必须大于 0 才能反算。");

        if (!double.IsFinite(displayedInnerDiameter) || !double.IsFinite(displayedOuterDiameter) ||
            displayedInnerDiameter <= 0d || displayedOuterDiameter <= displayedInnerDiameter)
            throw new InvalidDataException("显示内外径必须是正数，且显示外径必须大于显示内径。");
        if (!double.IsFinite(actualInnerDiameter) || !double.IsFinite(actualOuterDiameter) ||
            actualInnerDiameter <= 0d || actualOuterDiameter <= actualInnerDiameter)
            throw new InvalidDataException("实际内外径必须是正数，且实际外径必须大于实际内径。");

        // 显示外径 − 显示内径 = 1.8 × 基础壁厚 × S。外径随 K 的变化量为 −基础壁厚 × ΔK / 2。
        double unitDiameterSpan = (displayedOuterDiameter - displayedInnerDiameter) / originalS;
        double originalWallThickness = unitDiameterSpan / DefectDisplayDiameterSpanMultiplier;
        if (!double.IsFinite(originalWallThickness) || originalWallThickness <= 0d)
            throw new InvalidDataException("无法从显示内外径和原系数反算出有效壁厚。");

        double adjustedK = originalK + 2d * ((displayedOuterDiameter - actualOuterDiameter) / originalWallThickness);
        if (!double.IsFinite(adjustedK) || adjustedK is < 0d or > 2d)
            throw new InvalidDataException("反算得到的外推外径系数K超出 0 到 2 的范围。");

        double adjustedS = (actualOuterDiameter - actualInnerDiameter) / unitDiameterSpan;
        if (!double.IsFinite(adjustedS) || adjustedS <= 0d)
            throw new InvalidDataException("反算得到的内推内径系数S无效。");

        return new RingMeasurementCorrectionCoefficients(adjustedK, adjustedS);
    }

    private static double CalculateWallThickness(RingPhysicalDimensions dimensions)
    {
        if (!double.IsFinite(dimensions.OuterDiameterMillimeters) ||
            !double.IsFinite(dimensions.InnerDiameterMillimeters) ||
            dimensions.OuterDiameterMillimeters <= 0d ||
            dimensions.InnerDiameterMillimeters < 0d ||
            dimensions.OuterDiameterMillimeters < dimensions.InnerDiameterMillimeters)
            throw new InvalidDataException("物理外径和内径无效，无法计算圆环厚度。");

        double thickness = (dimensions.OuterDiameterMillimeters - dimensions.InnerDiameterMillimeters) / 2d;
        if (!double.IsFinite(thickness))
            throw new InvalidDataException("计算得到的圆环厚度无效。");
        return thickness;
    }

    /// <summary>
    /// 理论尺寸计算之后按圆环壁厚计算供界面显示的修正直径。壁厚 t=(Do-Di)/2，Ddisplay=Do-t*k。
    /// k 是以单侧壁厚为单位的倍数；旧式差值比例 r 与新式厚度倍数 k 的关系为 k=2r，迁移时保持计算结果不变。
    /// 此修正独立于公式1或公式2的理论标定公式，不得并入其参数或推导。
    /// </summary>
    /// <param name="dimensions">根据停机位移和像素半径计算出的物理尺寸。</param>
    /// <param name="outerDiameterCorrectionCoefficientK">0 到 2 之间的外推外径系数K；默认 0.5 表示减去半个壁厚。</param>
    /// <returns>按 <c>Do - t * outerDiameterCorrectionCoefficientK</c>，其中 <c>t=(Do-Di)/2</c>，得出的毫米值。</returns>
    public static double CalculateCorrectedRingInnerDiameter(RingPhysicalDimensions dimensions, double outerDiameterCorrectionCoefficientK)
    {
        ArgumentNullException.ThrowIfNull(dimensions);
        if (!double.IsFinite(outerDiameterCorrectionCoefficientK) || outerDiameterCorrectionCoefficientK is < 0d or > 2d)
            throw new ArgumentOutOfRangeException(nameof(outerDiameterCorrectionCoefficientK), "外推外径系数K必须是 0 到 2 之间的有限数值。");
        if (!double.IsFinite(dimensions.OuterDiameterMillimeters) ||
            !double.IsFinite(dimensions.InnerDiameterMillimeters) ||
            dimensions.OuterDiameterMillimeters <= 0d ||
            dimensions.InnerDiameterMillimeters < 0d ||
            dimensions.OuterDiameterMillimeters < dimensions.InnerDiameterMillimeters)
            throw new InvalidDataException("物理外径和内径无效，无法计算修正后的圆环内直径。");

        double wallThickness = (dimensions.OuterDiameterMillimeters - dimensions.InnerDiameterMillimeters) / 2d;
        double correctedInnerDiameter = dimensions.OuterDiameterMillimeters - wallThickness * outerDiameterCorrectionCoefficientK;
        if (!double.IsFinite(correctedInnerDiameter) || correctedInnerDiameter <= 0d)
            throw new InvalidDataException("误差修正后的圆环内直径无效。");
        return correctedInnerDiameter;
    }

    /// <summary>
    /// 公式2的直径解：由圆台顶部像素/物理比例 mt、像素焦距 fp 和图像直径 px 求物理直径：
    /// mt = 2*rHole/Dt，fp = F/s，Dx = px*(Dt-2*c*fp/mt)/(px-2*c*fp)，其中 c=cot(alpha)。
    /// 设置中的 s 以 μm/pixel 保存，因此代码用 1000*F/s 换算 fp。此方法只实现公式2的直径解；
    /// 公式2的高度解需要底面像素直径 p2，本类当前没有实现该高度计算。
    /// </summary>
    /// <param name="pixelHoleRadius">圆台顶面中心孔像素半径，单位 pixel。</param>
    /// <param name="pixelInnerRadius">被绘制圆内圆像素半径，单位 pixel。</param>
    /// <param name="pixelOuterRadius">被绘制圆外圆像素半径，单位 pixel。</param>
    /// <returns>公式2得到的物理外径和内径，单位 mm；不包含高度。</returns>
    public RingReference2Diameters CalculateReference2(double pixelHoleRadius, double pixelInnerRadius, double pixelOuterRadius)
    {
        if (Dt is null || FocalLengthMillimeters is null || PixelSizeMicrometers is null)
            throw new InvalidDataException("参考值2需要标定文件提供 Dt（mm）、F（mm）和 s（μm）。");
        if (!double.IsFinite(pixelHoleRadius) || pixelHoleRadius <= 0d)
            throw new ArgumentOutOfRangeException(nameof(pixelHoleRadius), "圆台顶面中心孔像素半径必须是正的有限数值。");

        double pixelFocalLength = FocalLengthMillimeters.Value * 1000d / PixelSizeMicrometers.Value;
        double topPixelsPerMillimeter = pixelHoleRadius * 2d / Dt.Value;
        if (!double.IsFinite(pixelFocalLength) || !double.IsFinite(topPixelsPerMillimeter) || topPixelsPerMillimeter <= 0d)
            throw new InvalidDataException("参考值2的像素焦距或圆台顶面像素比例无效。");

        double topCorrection = 2d * CotAlpha * pixelFocalLength / topPixelsPerMillimeter;
        double pixelCorrection = 2d * CotAlpha * pixelFocalLength;
        double diameterFactor = Dt.Value - topCorrection;
        double outerDiameter = CalculateReference2Diameter(pixelOuterRadius * 2d, pixelCorrection, diameterFactor, Dt.Value, topCorrection);
        double innerDiameter = CalculateReference2Diameter(pixelInnerRadius * 2d, pixelCorrection, diameterFactor, Dt.Value, topCorrection);
        return new RingReference2Diameters(outerDiameter, innerDiameter);
    }

    private static double CalculateReference2Diameter(double pixelDiameter, double pixelCorrection, double diameterFactor, double dt, double topCorrection)
    {
        if (!double.IsFinite(pixelDiameter) || pixelDiameter <= 0d)
            throw new InvalidDataException("参考值2的像素直径必须是正的有限数值。");

        double denominator = pixelDiameter - pixelCorrection;
        double denominatorScale = Math.Max(Math.Abs(pixelDiameter), Math.Abs(pixelCorrection));
        double factorScale = Math.Max(Math.Abs(dt), Math.Abs(topCorrection));
        double diameter = pixelDiameter * diameterFactor / denominator;
        if (!double.IsFinite(diameterFactor) || !double.IsFinite(denominator) ||
            Math.Abs(diameterFactor) <= factorScale * MinimumNumeratorRatio ||
            Math.Abs(denominator) <= denominatorScale * MinimumDenominatorRatio ||
            !double.IsFinite(diameter) || diameter <= 0d)
            throw new InvalidDataException("参考值2直径公式的参数抵消、分母接近零或结果无效。");
        return diameter;
    }

    // 公式1的单一直径求解。m 为桌面像素/物理比例（pixel/mm），px 为待求圆像素直径。
    private double CalculateDiameter(double z10, double pixelDiameter)
    {
        double diameterFactor = 2d * (H - z10) * CotAlpha - D10;
        double denominatorTerm = 2d * M * H * CotAlpha;
        double denominator = denominatorTerm - pixelDiameter;
        double numerator = pixelDiameter * diameterFactor;
        double denominatorScale = Math.Max(Math.Abs(denominatorTerm), Math.Abs(pixelDiameter));
        double factorScale = Math.Max(Math.Abs(2d * (H - z10) * CotAlpha), D10);
        if (!double.IsFinite(numerator) || !double.IsFinite(denominator) || !double.IsFinite(factorScale) ||
            Math.Abs(denominator) <= denominatorScale * MinimumDenominatorRatio ||
            Math.Abs(diameterFactor) <= factorScale * MinimumNumeratorRatio)
            throw new InvalidDataException("物理直径公式的参数相互抵消或分母接近零，无法可靠计算。");

        double diameter = numerator / denominator;
        if (!double.IsFinite(diameter) || diameter <= 0d)
            throw new InvalidDataException("计算得到的物理直径无效，请检查停机位移、像素直径及标定参数。");
        return diameter;
    }

    public static string? SelectDebugCalibrationFile()
    {
        try
        {
            if (GetConsoleWindow() != IntPtr.Zero || AllocConsole())
            {
                Console.OutputEncoding = new System.Text.UTF8Encoding(false);
                Console.WriteLine("请选择弹出窗口中的物理尺寸标定 JSON 文件；取消则本次调试不计算物理尺寸。");
            }
        }
        catch (Exception exception)
        {
            Logger.Warn(exception, "无法显示调试控制台提示，仍将打开标定文件选择窗口。");
        }

        return SelectCalibrationFile();
    }

    public static string? SelectCalibrationFile()
    {
        var dialog = new OpenFileDialog
        {
            Title = "选择物理尺寸标定文件",
            Filter = "标定 JSON 文件 (*.json)|*.json",
            Multiselect = false,
            CheckFileExists = true,
            CheckPathExists = true,
            RestoreDirectory = true
        };

        dialog.FileOk += (_, eventArgs) =>
        {
            try
            {
                _ = Load(dialog.FileName);
            }
            catch (Exception exception)
            {
                eventArgs.Cancel = true;
                Logger.Warn(exception, "所选标定文件无效或无法读取：{0}", dialog.FileName);
                System.Windows.MessageBox.Show(
                    $"所选标定文件无效或无法读取：{exception.Message}\n\n请重新选择标定 JSON 文件，或点击“取消”。",
                    "标定文件错误",
                    System.Windows.MessageBoxButton.OK,
                    System.Windows.MessageBoxImage.Warning);
            }
        };

        return dialog.ShowDialog() == true ? Path.GetFullPath(dialog.FileName) : null;
    }

    private static double ReadPositiveNumber(JsonElement root, string propertyName)
    {
        if (!root.TryGetProperty(propertyName, out JsonElement value) || value.ValueKind != JsonValueKind.Number ||
            !value.TryGetDouble(out double number) || !double.IsFinite(number) || number <= 0d)
            throw new InvalidDataException($"{propertyName} 必须是正的有限数值。");
        return number;
    }

    private static double? ReadOptionalPositiveNumber(JsonElement root, string propertyName) =>
        root.TryGetProperty(propertyName, out _) ? ReadPositiveNumber(root, propertyName) : null;

    private static void ValidateUnit(JsonElement root, string propertyName, string expectedValue)
    {
        if (!root.TryGetProperty(propertyName, out JsonElement value) || value.ValueKind != JsonValueKind.String || value.GetString() != expectedValue)
            throw new InvalidDataException($"{propertyName} 必须为 {expectedValue}。");
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AllocConsole();

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetConsoleWindow();
}
