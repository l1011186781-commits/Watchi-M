using Microsoft.Win32;

namespace WatchiM.Services;

/// <summary>
/// Provides native Windows file and folder picker dialogs for WPF.
/// </summary>
public sealed class FileDialogService
{
    public string[]? PickAudioFiles()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "选择音频文件",
            Multiselect = true,
            Filter = "音频文件 (*.mp3;*.flac;*.wav;*.ogg;*.m4a;*.aac;*.wma)|*.mp3;*.flac;*.wav;*.ogg;*.m4a;*.aac;*.wma|所有文件 (*.*)|*.*"
        };

        return dialog.ShowDialog() == true ? dialog.FileNames : null;
    }

    public string? PickFolder()
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "选择音乐文件夹",
            Multiselect = false
        };

        return dialog.ShowDialog() == true ? dialog.FolderName : null;
    }

    public string? PickLrcFile()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "选择歌词文件",
            Multiselect = false,
            Filter = "歌词文件 (*.lrc;*.txt)|*.lrc;*.txt|所有文件 (*.*)|*.*"
        };

        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }
}