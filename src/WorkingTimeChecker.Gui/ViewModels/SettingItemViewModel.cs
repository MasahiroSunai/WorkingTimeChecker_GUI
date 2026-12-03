using CommunityToolkit.Mvvm.ComponentModel;
using DocumentFormat.OpenXml;

namespace WorkingTimeChecker.Gui.ViewModels;

public enum SettingEditorType
{
    Text,
    Integer,
    Boolean,
    ExecutionMode,
}

public sealed partial class SettingItemViewModel : ObservableObject
{
    public string FullKey { get; }
    public string DisplayName { get; }
    public string ToolTip => FullKey;
    public SettingEditorType EditorType { get; }

    [ObservableProperty]
    private string stringValue = string.Empty;

    [ObservableProperty]
    private bool booleanValue;

    [ObservableProperty]
    private int selectedIndex;

    public IReadOnlyList<string>? Options { get; }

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
    /// YAML書き込み用のフォーマットされた値を取得します。
    /// </summary>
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
