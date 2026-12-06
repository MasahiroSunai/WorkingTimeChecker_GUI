using System.Windows;

namespace WorkingTimeChecker.Gui.Services;

/// <summary>
/// WPFのMessageBoxを使用して、情報、警告、エラー、
/// 確認ダイアログを表示します。
/// </summary>
/// <remarks>
/// アクティブなウィンドウがある場合は、
/// 対象ウィンドウを所有者として表示します。
/// </remarks>
public sealed class WindowsDialogService
    : IDialogService
{
    /// <inheritdoc/>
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

    /// <inheritdoc/>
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

    /// <inheritdoc/>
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

    /// <inheritdoc/>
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

    /// <inheritdoc/>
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

    /// <summary>
    /// 指定された種類のメッセージボックスを表示します。
    /// </summary>
    /// <param name="message">表示するメッセージです。</param>
    /// <param name="title">ダイアログのタイトルです。</param>
    /// <param name="buttons">表示するボタンの種類です。</param>
    /// <param name="image">表示するアイコンの種類です。</param>
    /// <returns>ユーザーが選択した結果です。</returns>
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
