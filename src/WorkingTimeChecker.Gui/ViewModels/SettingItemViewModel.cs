using CommunityToolkit.Mvvm.ComponentModel;

namespace WorkingTimeChecker.Gui.ViewModels;

/// <summary>
/// 設定項目の入力方法を表します。
/// </summary>
public enum SettingEditorType
{
    /// <summary>文字列入力です。</summary>
    Text,

    /// <summary>整数入力です。</summary>
    Integer,

    /// <summary>真偽値の選択です。</summary>
    Boolean,

    /// <summary>本番実行またはテスト実行の選択です。</summary>
    ExecutionMode,
}

/// <summary>
/// config.yamlの1設定項目と、画面上の編集状態を表します。
/// </summary>
public sealed partial class SettingItemViewModel : ObservableObject
{
    /// <summary>設定項目の完全なYAMLキーを取得します。</summary>
    public string FullKey { get; }

    /// <summary>画面へ表示する設定名を取得します。</summary>
    public string DisplayName { get; }

    /// <summary>設定項目の完全なYAMLキーをツールチップとして取得します。</summary>
    public string ToolTip => FullKey;

    /// <summary>設定項目の入力方法を取得します。</summary>
    public SettingEditorType EditorType { get; }

    /// <summary>選択可能な値を取得します。</summary>
    public IReadOnlyList<string>? Options { get; }

    [ObservableProperty]
    private string stringValue = string.Empty;

    [ObservableProperty]
    private bool booleanValue;

    [ObservableProperty]
    private int selectedIndex;

    /// <summary>
    /// YAML設定項目の表示名、現在値、入力方法を初期化します。
    /// </summary>
    /// <param name="fullKey">セクションを含む完全なYAMLキーです。</param>
    /// <param name="displayName">画面へ表示する設定名です。</param>
    /// <param name="value">現在の設定値です。</param>
    /// <param name="editorType">画面上の入力方法です。</param>
    public SettingItemViewModel(
        string fullKey,
        string displayName,
        string value,
        SettingEditorType editorType)
    {
        FullKey = fullKey;
        DisplayName = displayName;
        EditorType = editorType;

        switch (editorType)
        {
            case SettingEditorType.ExecutionMode:
                Options = ["本番実行", "テスト実行"];
                var dryRun = bool.TryParse(value, out var d) && d;
                SelectedIndex = dryRun ? 1 : 0;
                StringValue = value;
                break;

            case SettingEditorType.Boolean:
                BooleanValue = bool.TryParse(value, out var b) && b;
                StringValue = value;
                break;

            default:
                StringValue = value;
                break;
        }
    }

    /// <summary>
    /// 現在の編集値をconfig.yamlへ保存できる形式へ変換します。
    /// </summary>
    /// <returns>YAMLへ書き込むスカラー値です。</returns>
    /// <exception cref="FormatException">
    /// 整数項目の値を整数へ変換できない場合に発生します。
    /// </exception>
    public string GetFormattedYamlValue()
    {
        return EditorType switch
        {
            SettingEditorType.ExecutionMode =>
                SelectedIndex == 1
                    ? "true"
                    : "false",

            SettingEditorType.Boolean =>
                BooleanValue
                    ? "true"
                    : "false",

            SettingEditorType.Integer =>
                int.Parse(
                    StringValue.Trim(),
                    System.Globalization
                        .CultureInfo
                        .InvariantCulture)
                .ToString(
                    System.Globalization
                        .CultureInfo
                        .InvariantCulture),

            _ =>
                "'" +
                StringValue.Replace(
                    "'",
                    "''",
                    StringComparison.Ordinal) +
                "'",
        };
    }
}
