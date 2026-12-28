using System.Collections;
using System.Windows;

namespace TensileNeW;

public partial class VariableWindow : Window
{
    public VariableWindow()
    {
        InitializeComponent();
    }

    public IEnumerable? VariableItems
    {
        get => VariablesDataGrid.ItemsSource;
        set => VariablesDataGrid.ItemsSource = value;
    }
}
