using Godot;
using San9.Client.Godot.Settings;

namespace San9.Client.Godot;

/// <summary>Image-picking file dialogs that reopen the directory of the last selected image.</summary>
internal static class ImageFileDialog
{
    internal const string ImageFilter = "*.png,*.jpg,*.jpeg,*.webp; 图片";
    internal const string CutoutFilter = "*.png,*.webp; 透明图片";

    internal static FileDialog Create(UiPreferencesSession preferences, string title, bool multiple = false,
        string filter = ImageFilter)
    {
        var dialog = new FileDialog
        {
            Title = title, Access = FileDialog.AccessEnum.Filesystem, UseNativeDialog = true,
            FileMode = multiple ? FileDialog.FileModeEnum.OpenFiles : FileDialog.FileModeEnum.OpenFile,
            Filters = [filter]
        };
        string? last = preferences.Current.LastImageDirectory;
        if (!string.IsNullOrWhiteSpace(last) && Directory.Exists(last)) dialog.CurrentDir = last;
        return dialog;
    }

    /// <summary>Stores the directory of the first selected image as the next dialog's starting directory.</summary>
    internal static void Remember(UiPreferencesSession preferences, params string[] paths)
    {
        string? directory = null;
        foreach (string path in paths)
        {
            if (string.IsNullOrWhiteSpace(path)) continue;
            string? candidate = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(candidate) && Directory.Exists(candidate)) { directory = candidate; break; }
        }
        if (directory is null || directory == preferences.Current.LastImageDirectory) return;
        preferences.Update(p => p with { LastImageDirectory = directory });
    }
}
