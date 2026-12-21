using System.Globalization;
using System.Windows;
using TensileNeW.Models;

namespace TensileNeW;

public partial class DisplacementTwoStageSpeedDialog : Window
{
    private readonly RecipeModel _source;

    public DisplacementTwoStageSpeedDialog(RecipeModel source)
    {
        InitializeComponent();
        _source = source;
        RecipeNameBox.Text = source.HasValidTwoStageSpeedConfiguration
            ? source.RecipeName
            : source.RecipeName + "-二段速";
        SwitchDistanceBox.Text = source.HasValidTwoStageSpeedConfiguration
            ? source.TwoStageSwitchDistance.ToString("0.###", CultureInfo.CurrentCulture)
            : string.Empty;
        SecondSpeedBox.Text = source.HasValidTwoStageSpeedConfiguration
            ? source.SecondStageSpeed.ToString("0.###", CultureInfo.CurrentCulture)
            : source.Speed.ToString("0.###", CultureInfo.CurrentCulture);
    }

    public RecipeModel? Result { get; private set; }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        string recipeName = RecipeNameBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(recipeName) ||
            !TryParsePositiveFloat(SwitchDistanceBox.Text, out float switchDistance) ||
            !TryParsePositiveFloat(SecondSpeedBox.Text, out float secondSpeed))
        {
            ShowError("请输入有效的配方名称，以及大于零的切换位移和切换后速度。");
            return;
        }

        if (_source.TensileDistanceLimit > 0f && switchDistance > _source.TensileDistanceLimit)
        {
            ShowError("切换位移不能大于当前配方的拉伸位移上限。");
            return;
        }

        Result = _source.CloneForUser();
        Result.RecipeName = recipeName;
        Result.IsTwoStageSpeed = true;
        Result.TwoStageSwitchDistance = switchDistance;
        Result.SecondStageSpeed = secondSpeed;
        Result.FirstStageParameters = null;
        Result.SecondStageParameters = null;
        DialogResult = true;
    }

    private static bool TryParsePositiveFloat(string text, out float value)
    {
        bool parsed = float.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value) ||
                      float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        return parsed && float.IsFinite(value) && value > 0f;
    }

    private void ShowError(string message)
    {
        ErrorTextBlock.Text = message;
        ErrorTextBlock.Visibility = Visibility.Visible;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
