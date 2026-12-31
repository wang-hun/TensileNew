using Forms = System.Windows.Forms;

namespace DICE.Services;

public sealed class WindowsFolderPicker : IFolderPicker
{
    public string? PickFolder()
    {
        using var dialog = new Forms.FolderBrowserDialog
        {
            Description = "选择图片文件夹",
            UseDescriptionForTitle = true
        };

        return dialog.ShowDialog() == Forms.DialogResult.OK
            ? dialog.SelectedPath
            : null;
    }
}
