namespace WorkingTimeChecker.Core.Configuration;

/// <summary>
/// WorkingTimeCheckerの設定内容を検査します。
/// </summary>
public sealed class ConfigValidationService
{
    /// <summary>
    /// config.yamlの値を読み取るサービスです。
    /// </summary>
    private readonly ConfigFileService _configFileService;

    /// <summary>
    /// 設定検証サービスを初期化します。
    /// </summary>
    /// <param name="configFileService">
    /// 設定値の読み取りに使用するサービスです。
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// configFileServiceがnullの場合に発生します。
    /// </exception>
    public ConfigValidationService(ConfigFileService configFileService)
    {
        _configFileService = configFileService ?? throw new ArgumentNullException(nameof(configFileService));
    }

    /// <summary>
    /// config.yamlの存在、必須値、真偽値、URL形式を検証します。
    /// </summary>
    /// <remarks>
    /// ファイルパスの存在確認や外部サービスへの接続確認は行いません。
    /// </remarks>
    /// <param name="configFilePath">検証するconfig.yamlのパスです。</param>
    /// <returns>検出したエラーを格納した検証結果です。</returns>
    public ConfigValidationResult ValidateFile(
        string configFilePath)
    {
        var errors =
            new List<string>();

        if (!File.Exists(configFilePath))
        {
            errors.Add(
                "config.yamlが見つかりません。");

            return new ConfigValidationResult(
                errors);
        }

        ValidateRequiredValue(
            configFilePath,
            "system",
            "target_month",
            "対象年月",
            errors);

        ValidateBooleanValue(
            configFilePath,
            "system",
            "dry_run",
            "実行モード",
            errors);

        ValidateBooleanValue(
            configFilePath,
            "system",
            "send_mail",
            "メール送信設定",
            errors);

        ValidateAbsoluteUri(
            configFilePath,
            "rocketchat",
            "url",
            "Rocket.Chat URL",
            errors);

        return new ConfigValidationResult(
            errors);
    }

    private void ValidateRequiredValue(
        string configFilePath,
        string sectionName,
        string keyName,
        string displayName,
        ICollection<string> errors)
    {
        var value =
            _configFileService.ReadScalar(
                configFilePath,
                sectionName,
                keyName);

        if (string.IsNullOrWhiteSpace(value))
        {
            errors.Add(
                $"{displayName}が入力されていません。");
        }
    }

    private void ValidateBooleanValue(
        string configFilePath,
        string sectionName,
        string keyName,
        string displayName,
        ICollection<string> errors)
    {
        var value =
            _configFileService.ReadScalar(
                configFilePath,
                sectionName,
                keyName);

        if (!bool.TryParse(
                value,
                out _))
        {
            errors.Add(
                $"{displayName}はtrueまたはfalseで指定してください。");
        }
    }

    private void ValidateAbsoluteUri(
        string configFilePath,
        string sectionName,
        string keyName,
        string displayName,
        ICollection<string> errors)
    {
        var value =
            _configFileService.ReadScalar(
                configFilePath,
                sectionName,
                keyName);

        if (string.IsNullOrWhiteSpace(value))
        {
            errors.Add(
                $"{displayName}が入力されていません。");

            return;
        }

        if (!Uri.TryCreate(
                value,
                UriKind.Absolute,
                out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp &&
             uri.Scheme != Uri.UriSchemeHttps))
        {
            errors.Add(
                $"{displayName}の形式が正しくありません。");
        }
    }
}
