using System.Windows;

namespace WorkingTimeChecker.Gui.Services;

public sealed class WindowsDialogService
    : IDialogService
{
    public void ShowInformation(
        string message,
        string title = "情報")
    {
        ShowMessage(
            message,
            title,
            MessageBoxButton.OK,
            MessageBoxImage.Information);
    }

    public void ShowWarning(
        string message,
        string title = "警告")
    {
        ShowMessage(
            message,
            title,
            MessageBoxButton.OK,
            MessageBoxImage.Warning);
    }

    public void ShowError(
        string message,
        string title = "エラー")
    {
        ShowMessage(
            message,
            title,
            MessageBoxButton.OK,
            MessageBoxImage.Error);
    }

    public bool ShowConfirmation(
        string message,
        string title = "確認")
    {
        return ShowMessage(
            message,
            title,
            MessageBoxButton.YesNo,
            MessageBoxImage.Question)
            == MessageBoxResult.Yes;
    }

    public bool ShowWarningConfirmation(
        string message,
        string title = "確認")
    {
        return ShowMessage(
            message,
            title,
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning)
            == MessageBoxResult.Yes;
    }

    private static MessageBoxResult ShowMessage(
        string message,
        string title,
        MessageBoxButton buttons,
        MessageBoxImage image)
    {
        var owner =
            GetOwnerWindow();

        if (owner is null)
        {
            return MessageBox.Show(
                message,
                title,
                buttons,
                image);
        }

        RestoreAndActivate(
            owner);

        return MessageBox.Show(
            owner,
            message,
            title,
            buttons,
            image);
    }

    private static Window? GetOwnerWindow()
    {
        var application =
            Application.Current;

        if (application is null)
        {
            return null;
        }

        return application.Windows
            .OfType<Window>()
            .FirstOrDefault(
                window =>
                    window.IsActive)
            ?? application.MainWindow;
    }

    private static void RestoreAndActivate(
        Window window)
    {
        if (window.WindowState ==
            WindowState.Minimized)
        {
            window.WindowState =
                WindowState.Normal;
        }

        window.Activate();
        window.Focus();
    }
}
