namespace WorkingTimeChecker.Core.Security;

/// <summary>
/// Windows資格情報マネージャーから認証情報を読み込み、
/// 現在のプロセス環境変数へ設定します。
/// </summary>
public sealed class EnvironmentCredentialBootstrapper
{
    /// <summary>
    /// Windows資格情報マネージャーから認証情報を読み込む
    /// プロバイダーです。
    /// </summary>
    private readonly EnvironmentCredentialProvider _provider;

    /// <summary>
    /// 既定の資格情報プロバイダーを使用して初期化します。
    /// </summary>
    public EnvironmentCredentialBootstrapper()
        : this(new EnvironmentCredentialProvider())
    {
    }

    /// <summary>
    /// 指定された資格情報プロバイダーを使用して初期化します。
    /// </summary>
    /// <param name="provider">
    /// Windows資格情報を読み込むプロバイダーです。
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// providerがnullの場合に発生します。
    /// </exception>
    internal EnvironmentCredentialBootstrapper(
        EnvironmentCredentialProvider provider)
    {
        _provider = provider
            ?? throw new ArgumentNullException(nameof(provider));
    }

    /// <summary>
    /// 必須認証情報を現在のプロセス環境変数へ設定します。
    /// </summary>
    /// <param name="writeLog">
    /// 処理状況を出力するログ処理です。
    /// </param>
    /// <returns>設定した認証情報の件数です。</returns>
    /// <exception cref="ArgumentNullException">
    /// writeLogがnullの場合に発生します。
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// 必須認証情報が不足している場合に発生します。
    /// </exception>
    public int Load(
        Action<string> writeLog)
    {
        ArgumentNullException.ThrowIfNull(writeLog);

        var missingNames = _provider.GetMissingNames();

        if (missingNames.Count > 0)
        {
            throw new InvalidOperationException(
                "Windows資格情報マネージャーに" +
                "必要な認証情報が登録されていません: " +
                string.Join(", ", missingNames));
        }

        var loadedCount =
            _provider.LoadIntoCurrentProcess();

        writeLog(
            "[OK] Windows資格情報マネージャーから" +
            $"{loadedCount}項目を読み込みました。");

        return loadedCount;
    }
}
