using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using TensileNeW.Models;
using TensileNeW.Services;

namespace TensileNeW;

public sealed partial class MeasurementCalibrationWindow : Window
{
    private RingMeasurementCorrectionCoefficients? _adjustedCoefficients;

    public MeasurementCalibrationWindow()
    {
        InitializeComponent();
        CurrentOuterCoefficient.TextChanged += InputChanged;
        CurrentInnerCoefficient.TextChanged += InputChanged;
        DisplayedOuterDiameter.TextChanged += InputChanged;
        DisplayedInnerDiameter.TextChanged += InputChanged;
        ActualOuterDiameter.TextChanged += InputChanged;
        ActualInnerDiameter.TextChanged += InputChanged;
        LoadCurrentCoefficients();
    }

    public RingMeasurementCorrectionCoefficients AdjustedCoefficients =>
        _adjustedCoefficients ?? throw new InvalidOperationException("尚未计算调整后的参数。");

    private void GetCoefficients_Click(object sender, RoutedEventArgs e) => LoadCurrentCoefficients();

    private void LoadCurrentCoefficients()
    {
        SettingModel setting = RAM.SettingModel;
        CurrentOuterCoefficient.Text = Format(setting.VisionRingOuterDiameterCorrectionCoefficientK);
        CurrentInnerCoefficient.Text = Format(setting.VisionRingInnerDiameterCorrectionCoefficientS);
        ClearCalculation();
    }

    private void Calculate_Click(object sender, RoutedEventArgs e)
    {
        ClearCalculation();
        try
        {
            RingMeasurementCorrectionCoefficients current = new(
                Parse(CurrentOuterCoefficient, "当前外推外径系数K"),
                Parse(CurrentInnerCoefficient, "当前内推内径系数S"));
            RingMeasurementCorrectionCoefficients adjusted = RingPhysicalCalibration.CalculateAdjustedMeasurementCoefficients(
                current,
                Parse(DisplayedInnerDiameter, "显示内直径值"),
                Parse(DisplayedOuterDiameter, "显示外直径值"),
                Parse(ActualInnerDiameter, "实际内直径值"),
                Parse(ActualOuterDiameter, "实际外直径值"));
            _adjustedCoefficients = adjusted;
            AdjustedOuterCoefficient.Text = adjusted.OuterDiameterCorrectionCoefficientK.ToString("G12", CultureInfo.CurrentCulture);
            AdjustedInnerCoefficient.Text = adjusted.InnerDiameterCorrectionCoefficientS.ToString("G12", CultureInfo.CurrentCulture);
            ApplyButton.IsEnabled = true;
        }
        catch (Exception exception) when (exception is FormatException or InvalidDataException)
        {
            ValidationMessage.Text = exception.Message;
        }
    }

    private void InputChanged(object sender, TextChangedEventArgs e) => ClearCalculation();

    private void ClearCalculation()
    {
        _adjustedCoefficients = null;
        AdjustedOuterCoefficient.Clear();
        AdjustedInnerCoefficient.Clear();
        ValidationMessage.Text = string.Empty;
        ApplyButton.IsEnabled = false;
    }

    private void Apply_Click(object sender, RoutedEventArgs e)
    {
        if (_adjustedCoefficients is not null)
            DialogResult = true;
    }

    private static double Parse(TextBox box, string name)
    {
        if (!double.TryParse(box.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out double value) || !double.IsFinite(value))
            throw new FormatException($"{name}请输入有效数值。");
        return value;
    }

    private static string Format(double value) => value.ToString(CultureInfo.CurrentCulture);
}
