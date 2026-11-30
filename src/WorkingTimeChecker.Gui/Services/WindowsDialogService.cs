using System.Windows;

namespace WorkingTimeChecker.Gui.Services;

/// <summary>
/// WPFのMessageBoxを利用したIDialogServiceの実装です。
/// </summary>
public sealed class WindowsDialogService : IDialogService
{
    public void ShowInformation(string message, string title = "情報")
    {
        MessageBox.Show(
            message,
            title,
            MessageBoxButton.OK,
            MessageBoxImage.Information);
    }

    public void ShowWarning(string message, string title = "警告")
    {
        MessageBox.Show(
            message,
            title,
            MessageBoxButton.OK,
            MessageBoxImage.Warning);
    }

    public void ShowError(string message, string title = "エラー")
    {
        MessageBox.Show(
            message,
            title,
            MessageBoxButton.OK,
            MessageBoxImage.Error);
    }

    public bool ShowConfirmation(string message, string title = "確認")
    {
        var result = MessageBox.Show(
            message,
            title,
            MessageBoxButton.YesNo,
            MessageBoxImage.Question,
            MessageBoxResult.No);

        return result == MessageBoxResult.Yes;
    }

    public bool ShowWarningConfirmation(string message, string title = "確認")
    {
        var result = MessageBox.Show(
            message,
            title,
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No);

        return result == MessageBoxResult.Yes;
    }
}
