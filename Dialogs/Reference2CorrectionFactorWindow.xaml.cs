using System.Globalization;
using System.Windows;

namespace TensileNeW;

public partial class Reference2CorrectionFactorWindow : Window
{
    public Reference2CorrectionFactorWindow(double correctionFactor)
    {
        InitializeComponent();
        CorrectionFactorTextBox.Text = correctionFactor.ToString("0.######", CultureInfo.InvariantCulture);
    }

    public double CorrectionFactor { get; private set; }

    private void Confirm_Click(object sender, RoutedEventArgs e)
    {
        if (!double.TryParse(CorrectionFactorTextBox.Text, NumberStyles.Float,
                CultureInfo.InvariantCulture, out double value) ||
            !double.IsFinite(value) || value < 0)
        {
            ValidationText.Visibility = Visibility.Visible;
            return;
        }

        CorrectionFactor = value;
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
