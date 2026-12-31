using System.Globalization;
using System.IO;
using System.Net;
using System.Windows;
using System.Windows.Controls;
using TensileNeW.Models;

namespace TensileNeW;

public sealed class VisionDebugSettingsWindow : Window
{
    private static readonly bool LegacyTwoStageSpeedSettingsVisible = false;
    private readonly CheckBox _enabled = new() { Content = "启用视觉软件", Margin = new Thickness(0, 4, 0, 4) };
    private readonly CheckBox _automatic = new() { Content = "二段速自动切换", Margin = new Thickness(0, 4, 0, 4) };
    private readonly CheckBox _timing = new() { Content = "记录视觉处理耗时", Margin = new Thickness(0, 4, 0, 4) };
    private readonly CheckBox _showCenter = new() { Content = "实时显示圆心（按拍照间隔覆盖固定 BMP 并发送 hole）", Margin = new Thickness(0, 4, 0, 4) };
    private readonly CheckBox _showOuterCenter = new() { Content = "实时显示外圆环圆心（HTTP 检测）", Margin = new Thickness(0, 4, 0, 4) };
    private readonly CheckBox _showCenterDelta = new() { Content = "显示圆心差值（外圆环圆心 − 孔圆心）", Margin = new Thickness(0, 4, 0, 4) };
    private readonly TextBox _host = new();
    private readonly TextBox _port = new();
    private readonly TextBox _apiAddress = new();
    private readonly TextBox _directory = new();
    private readonly TextBox _fileName = new();
    private readonly TextBox _interval = new();
    private readonly TextBox _timeout = new();
    private readonly TextBox _outerDiameterCorrection = new();
    private readonly TextBox _innerDiameterThicknessScale = new();
    private readonly TextBlock _error = new() { Foreground = System.Windows.Media.Brushes.OrangeRed, TextWrapping = TextWrapping.Wrap };
    private readonly SettingModel _setting;

    public VisionDebugSettingsWindow(SettingModel setting)
    {
        _setting = setting;
        Title = "新视觉设置";
        Width = 540;
        Height = 560;
        MinWidth = 540;
        MinHeight = 560;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(BackgroundProperty, "AppSidebarBackgroundBrush");
        StackPanel panel = new() { Margin = new Thickness(20) };
        DockPanel layout = new();
        Content = layout;
        _enabled.IsChecked = setting.VisionSoftwareEnabled;
        _automatic.IsChecked = setting.TwoStageAutomaticSwitch;
        _timing.IsChecked = setting.VisionTimingEnabled;
        _showCenter.IsChecked = setting.VisionCenterDebugEnabled;
        _showOuterCenter.IsChecked = setting.VisionOuterCenterDebugEnabled;
        _showCenterDelta.IsChecked = setting.VisionCenterDeltaDebugEnabled;
        _enabled.SetResourceReference(ForegroundProperty, "AppMetricNameForegroundBrush");
        _automatic.SetResourceReference(ForegroundProperty, "AppMetricNameForegroundBrush");
        _timing.SetResourceReference(ForegroundProperty, "AppMetricNameForegroundBrush");
        _showCenter.SetResourceReference(ForegroundProperty, "AppMetricNameForegroundBrush");
        _showOuterCenter.SetResourceReference(ForegroundProperty, "AppMetricNameForegroundBrush");
        _showCenterDelta.SetResourceReference(ForegroundProperty, "AppMetricNameForegroundBrush");
        AddField(panel, $"外推外径系数K（默认 {SettingModel.DefaultVisionRingOuterDiameterCorrectionCoefficientK}）",
            _outerDiameterCorrection, setting.VisionRingOuterDiameterCorrectionCoefficientK.ToString());
        AddHint(panel, "K 越大，外径和内径越小。K 越小，外径和内径越大。厚度不受 K 影响。");
        AddField(panel, $"内推内径系数S（默认 {SettingModel.DefaultVisionRingInnerDiameterCorrectionCoefficientS}）",
            _innerDiameterThicknessScale, setting.VisionRingInnerDiameterCorrectionCoefficientS.ToString());
        AddHint(panel, "厚度 = 原输出厚度 × S，内径 = 外径 − 2 × 厚度。S 越大，内径越小、厚度越大，外径不变。S 为 1 时沿用原厚度。");
        panel.Children.Add(_enabled);
        if (LegacyTwoStageSpeedSettingsVisible)
        {
            panel.Children.Add(_automatic);
        }
        panel.Children.Add(_timing);
        panel.Children.Add(_showCenter);
        panel.Children.Add(_showOuterCenter);
        panel.Children.Add(_showCenterDelta);
        AddField(panel, "识别软件 IP", _host, setting.VisionSoftwareHost);
        AddField(panel, "端口", _port, setting.VisionSoftwarePort.ToString());
        AddField(panel, "圆环检测 HTTP 地址", _apiAddress, string.IsNullOrWhiteSpace(setting.VisionDetectionApiBaseAddress) ? "http://127.0.0.1:5080" : setting.VisionDetectionApiBaseAddress);
        AddField(panel, "识别图片目录（相对程序目录或绝对路径）", _directory, setting.VisionSoftwareImageDirectory);
        AddField(panel, "识别图片文件名（BMP）", _fileName, setting.VisionSoftwareImageFileName);
        AddField(panel, "拍照间隔（毫秒）", _interval, setting.VisionSoftwareCaptureIntervalMs.ToString());
        AddField(panel, "识别回复超时（毫秒）", _timeout, setting.VisionSoftwareReplyTimeoutMs.ToString());
        StackPanel footer = new() { Margin = new Thickness(20, 0, 20, 12) };
        footer.Children.Add(_error);
        Button save = new() { Content = "保存", Width = 100, Height = 32, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
        if (TryFindResource("ButtonPrimary") is Style buttonStyle) save.Style = buttonStyle;
        save.Click += Save_Click;
        footer.Children.Add(save);
        DockPanel.SetDock(footer, Dock.Bottom);
        layout.Children.Add(footer);
        layout.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = panel });
    }

    private static void AddField(Panel panel, string label, TextBox box, string value)
    {
        Grid row = new() { Margin = new Thickness(0, 4, 0, 4) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(270) });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        TextBlock text = new() { Text = label, VerticalAlignment = VerticalAlignment.Center };
        text.SetResourceReference(ForegroundProperty, "AppMetricNameForegroundBrush");
        row.Children.Add(text);
        box.Text = value;
        Grid.SetColumn(box, 1);
        row.Children.Add(box);
        panel.Children.Add(row);
    }

    private static void AddHint(Panel panel, string message)
    {
        TextBlock hint = new() { Text = message, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
        hint.SetResourceReference(ForegroundProperty, "AppMetricNameForegroundBrush");
        panel.Children.Add(hint);
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (!double.TryParse(_outerDiameterCorrection.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out double outerDiameterCorrection) ||
            !double.IsFinite(outerDiameterCorrection) || outerDiameterCorrection is < 0d or > 2d)
        {
            _error.Text = "外推外径系数K 请输入 0 到 2 之间的数值。";
            return;
        }
        if (!double.TryParse(_innerDiameterThicknessScale.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out double innerDiameterThicknessScale) ||
            !double.IsFinite(innerDiameterThicknessScale) || innerDiameterThicknessScale < 0d)
        {
            _error.Text = "内推内径系数S 请输入大于或等于 0 的有限数值。";
            return;
        }

        string fileName = _fileName.Text.Trim();
        string apiAddress = _apiAddress.Text.Trim().TrimEnd('/');
        if (!IPAddress.TryParse(_host.Text.Trim(), out _) || !int.TryParse(_port.Text, out int port) || port < 1 || port > 65535 ||
            !int.TryParse(_interval.Text, out int interval) || interval < 1 ||
            !int.TryParse(_timeout.Text, out int timeout) || timeout < 1 ||
            !Uri.TryCreate(apiAddress, UriKind.Absolute, out Uri? apiUri) || (apiUri.Scheme != Uri.UriSchemeHttp && apiUri.Scheme != Uri.UriSchemeHttps) ||
            string.IsNullOrWhiteSpace(_directory.Text) || string.IsNullOrWhiteSpace(fileName) ||
            fileName != Path.GetFileName(fileName) || fileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            !fileName.EndsWith(".bmp", StringComparison.OrdinalIgnoreCase))
        {
            _error.Text = "请输入有效 IP、HTTP 地址、端口、BMP 文件名和大于零的间隔与超时。";
            return;
        }
        _setting.VisionSoftwareEnabled = _enabled.IsChecked == true;
        if (LegacyTwoStageSpeedSettingsVisible)
        {
            _setting.TwoStageAutomaticSwitch = _automatic.IsChecked == true;
        }
        _setting.VisionTimingEnabled = _timing.IsChecked == true;
        _setting.VisionCenterDebugEnabled = _showCenter.IsChecked == true;
        _setting.VisionOuterCenterDebugEnabled = _showOuterCenter.IsChecked == true;
        _setting.VisionCenterDeltaDebugEnabled = _showCenterDelta.IsChecked == true;
        _setting.VisionDetectionApiBaseAddress = apiUri!.GetLeftPart(UriPartial.Authority);
        _setting.VisionSoftwareHost = _host.Text.Trim();
        _setting.VisionSoftwarePort = port;
        _setting.VisionSoftwareImageDirectory = _directory.Text.Trim();
        _setting.VisionSoftwareImageFileName = fileName;
        _setting.VisionSoftwareCaptureIntervalMs = interval;
        _setting.VisionSoftwareReplyTimeoutMs = timeout;
        _setting.VisionRingOuterDiameterCorrectionCoefficientK = outerDiameterCorrection;
        _setting.VisionRingInnerDiameterCorrectionCoefficientS = innerDiameterThicknessScale;
        DialogResult = true;
    }
}
