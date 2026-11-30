namespace WorkingTimeChecker.Gui.Services;

/// <summary>
/// メッセージボックスやダイアログの表示を抽象化するサービスです。
/// </summary>
public interface IDialogService
{
    /// <summary>
    /// 情報ダイアログを表示します。
    /// </summary>
    void ShowInformation(string message, string title = "情報");

    /// <summary>
    /// 警告ダイアログを表示します。
    /// </summary>
    void ShowWarning(string message, string title = "警告");

    /// <summary>
    /// エラーダイアログを表示します。
    /// </summary>
    void ShowError(string message, string title = "エラー");

    /// <summary>
    /// 「はい / いいえ」の確認ダイアログを表示します。
    /// </summary>
    /// <returns>「はい」が選択された場合は true、それ以外は false です。</returns>
    bool ShowConfirmation(string message, string title = "確認");

    /// <summary>
    /// 警告アイコン付きの「はい / いいえ」確認ダイアログを表示します。
    /// </summary>
    /// <returns>「はい」が選択された場合は true、それ以外は false です。</returns>
    bool ShowWarningConfirmation(string message, string title = "確認");
}
