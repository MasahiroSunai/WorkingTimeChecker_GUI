using WorkingTimeChecker.Core.Configuration;

namespace WorkingTimeChecker.Core.Workload;

/// <summary>
/// ExcelやVBAを起動せず、Open XML SDKで工数を集計します。
/// </summary>
public sealed class CSharpExcelAggregationStep
{
    /// <summary>工数集計ブックのパスを保持する設定キーです。</summary>
    private const string AggregatePathSetting = "workload_aggregate_file";

    /// <summary>対象年月を保持する設定キーです。</summary>
    private const string TargetMonthSetting = "target_month";

    /// <summary>個人工数表の集計処理です。</summary>
    private readonly WorkloadAggregationRunner _aggregationRunner;

    /// <summary>出力ブックを読み戻して検証する処理です。</summary>
    private readonly AggregationReadBackValidator _validator;

    /// <summary>設定値を読み取るサービスです。</summary>
    private readonly ConfigFileService _configFileService;

    /// <summary>
    /// 既定の集計処理、検証処理、設定サービスを使用して初期化します。
    /// </summary>
    public CSharpExcelAggregationStep()
        : this(
            new WorkloadAggregationRunner(),
            new AggregationReadBackValidator(),
            new ConfigFileService())
    {
    }

    /// <summary>
    /// 指定された依存オブジェクトを使用して初期化します。
    /// </summary>
    /// <param name="aggregationRunner">個人工数表の集計処理です。</param>
    /// <param name="validator">出力ブックの読み戻し検証処理です。</param>
    /// <param name="configFileService">設定値の読込みサービスです。</param>
    internal CSharpExcelAggregationStep(
        WorkloadAggregationRunner aggregationRunner,
        AggregationReadBackValidator validator,
        ConfigFileService configFileService)
    {
        _aggregationRunner =
            aggregationRunner;

        _validator =
            validator;

        _configFileService =
            configFileService;
    }

    /// <summary>
    /// 個人工数表を集計し、検証済みの結果で本番集計ブックを置換します。
    /// </summary>
    /// <remarks>
    /// validateOnlyがtrueの場合は、設定シートと対象月度シートを
    /// 読み取れることだけを確認し、ブックを更新しません。
    /// </remarks>
    /// <param name="configPath">
    /// 実行時に使用するconfig.yamlのパスです。
    /// </param>
    /// <param name="writeLog">
    /// 処理状況を出力するログ処理です。
    /// </param>
    /// <param name="cancellationToken">
    /// 処理のキャンセルトークンです。
    /// </param>
    /// <param name="validateOnly">
    /// 本処理を行わず、設定と接続のみを検証する場合はtrueです。
    /// </param>
    /// <returns>正常終了時は0です。</returns>
    /// <exception cref="ArgumentException">
    /// configPathが空の場合に発生します。
    /// </exception>
    /// <exception cref="ArgumentNullException">
    /// writeLogがnullの場合に発生します。
    /// </exception>
    /// <exception cref="InvalidDataException">
    /// 必須設定または対象年月の形式が不正な場合に発生します。
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// 処理がキャンセルされた場合に発生します。
    /// </exception>
    /// <exception cref="FileNotFoundException">
    /// 工数集計ブックまたは個人工数表が存在しない場合に発生します。
    /// </exception>
    /// <exception cref="WorkloadAggregationException">
    /// 1件以上の個人工数表を読み取れなかった場合に発生します。
    /// </exception>
    public Task<int> RunAsync(
        string configPath,
        Action<string> writeLog,
        CancellationToken cancellationToken,
        bool validateOnly)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(configPath);
        ArgumentNullException.ThrowIfNull(writeLog);

        cancellationToken.ThrowIfCancellationRequested();

        var excelPath =
            ResolveAggregateWorkbookPath(
                configPath
            );

        writeLog(
            "[OK] 対象 Excel: " +
            excelPath
        );

        if (!File.Exists(excelPath))
        {
            throw new FileNotFoundException(
                "工数集計ブックが見つかりません。",
                excelPath
            );
        }

        // 設定シートと名前付きの月度シートを
        // 読み取れることまで確認します。
        var settings =
            new AggregationSettingsReader()
                .Read(excelPath);

        writeLog(
            $"[OK] 対象年月: " +
            $"{settings.Year}/" +
            $"{settings.Month:00}"
        );

        writeLog(
            $"[OK] 月度シート: " +
            settings.MonthlySheetName
        );

        writeLog(
            $"[OK] 設定メンバー数: " +
            settings.Members.Count
        );

        if (validateOnly)
        {
            writeLog(
                "[OK] C#工数集計の設定検証が完了しました"
            );

            writeLog(
                "[OK] ConfigPath: " +
                configPath
            );

            writeLog(
                "[OK] ExcelPath: " +
                excelPath
            );

            return Task.FromResult(0);
        }

        cancellationToken.ThrowIfCancellationRequested();

        var excelDirectory =
            Path.GetDirectoryName(excelPath)
            ?? throw new InvalidOperationException(
                "工数集計ブックのフォルダーを取得できません。"
            );

        var excelFileNameWithoutExtension =
            Path.GetFileNameWithoutExtension(
                excelPath
            );

        var excelExtension =
            Path.GetExtension(excelPath);

        // 他プロセスとの競合や集計失敗時の本番破損を防ぐため、
        // 同一フォルダー内に一意な一時ブックを作成して集計・読み戻し検証を行います。
        var temporaryPath = Path.Combine(
            excelDirectory,
            excelFileNameWithoutExtension +
            ".csharp-temp-" +
            Guid.NewGuid().ToString("N") +
            excelExtension
        );

        try
        {
            writeLog(
                ">> C#で工数集計を開始します"
            );

            var aggregationResult =
                _aggregationRunner.Run(
                    excelPath,
                    temporaryPath,
                    writeLog
                );

            cancellationToken.ThrowIfCancellationRequested();

            writeLog(
                ">> 集計結果を読み戻して検証します"
            );

            var validationResult =
                _validator.Validate(
                    excelPath,
                    temporaryPath,
                    writeLog
                );

            if (!validationResult.IsSuccess)
            {
                throw new InvalidDataException(
                    "C#集計結果の読み戻し検証に失敗しました。" +
                    $" 工数行=" +
                    $"{validationResult.ActualWorkRowCount}/" +
                    $"{validationResult.ExpectedWorkRowCount}," +
                    $" 残業行=" +
                    $"{validationResult.ActualOvertimeRowCount}/" +
                    $"{validationResult.ExpectedOvertimeRowCount}," +
                    $" 不一致セル=" +
                    validationResult.DifferenceCount
                );
            }

            if (!validationResult.HasVbaProject)
            {
                throw new InvalidDataException(
                    "一時ブックからVBAプロジェクトが失われています。"
                );
            }

            cancellationToken.ThrowIfCancellationRequested();

            writeLog(
                "[OK] 読み戻し検証完了: " +
                $"工数={validationResult.ActualWorkRowCount}行, " +
                $"残業={validationResult.ActualOvertimeRowCount}行, " +
                "不一致=0"
            );

            writeLog(
                ">> 検証済みファイルで本番ブックを置換します"
            );

            // 一時ファイルは本番ブックと同じフォルダーに
            // 作成しています。同一ドライブ内で置換します。
            File.Move(
                temporaryPath,
                excelPath,
                overwrite: true
            );

            writeLog(
                "[OK] C#工数集計が完了しました"
            );

            writeLog(
                $"[OK] 処理メンバー数: " +
                aggregationResult.SuccessMemberCount
            );

            writeLog(
                $"[OK] 工数一覧表: " +
                aggregationResult.WorkRowCount +
                "行"
            );

            writeLog(
                $"[OK] 残業・社内工数時間: " +
                aggregationResult.OvertimeRowCount +
                "行"
            );

            return Task.FromResult(0);
        }
        finally
        {
            // 失敗した場合、本番ブックは変更されません。
            // 残った一時ファイルだけを削除します。
            if (File.Exists(temporaryPath))
            {
                try
                {
                    File.Delete(
                        temporaryPath
                    );
                }
                catch (IOException exception)
                {
                    writeLog(
                        "[WARN] 一時ファイルを削除できませんでした: " +
                        exception.Message
                    );
                }
                catch (UnauthorizedAccessException exception)
                {
                    writeLog(
                        "[WARN] 一時ファイルを削除できませんでした: " +
                        exception.Message
                    );
                }
            }
        }
    }

    private string ResolveAggregateWorkbookPath(string configPath)
    {
        var aggregatePath =
            _configFileService.ReadScalar(
                configPath,
                "paths",
                AggregatePathSetting);

        if (string.IsNullOrWhiteSpace(
                aggregatePath))
        {
            throw new InvalidDataException(
                "config.yamlにpaths." +
                AggregatePathSetting +
                "が設定されていません。");
        }

        var targetMonthText =
            _configFileService.ReadScalar(
                configPath,
                "system",
                TargetMonthSetting);

        var targetMonth =
            ResolveTargetMonth(
                targetMonthText);

        var expandedPath =
            aggregatePath
                .Replace(
                    "{YYYY}",
                    targetMonth.ToString("yyyy"),
                    StringComparison.Ordinal)
                .Replace(
                    "{YY}",
                    targetMonth.ToString("yy"),
                    StringComparison.Ordinal)
                .Replace(
                    "{MM}",
                    targetMonth.ToString("MM"),
                    StringComparison.Ordinal)
                .Replace(
                    "{M}",
                    targetMonth.Month.ToString(),
                    StringComparison.Ordinal)
                .Replace(
                    "{target_month}",
                    targetMonth.ToString("yyyy-MM"),
                    StringComparison.Ordinal);

        return Path.GetFullPath(expandedPath);
    }

    private static DateTime ResolveTargetMonth(string? targetMonthText)
    {
        if (string.IsNullOrWhiteSpace(targetMonthText) ||
            string.Equals(targetMonthText, "auto", StringComparison.OrdinalIgnoreCase))
        {
            var now = DateTime.Now;

            return new DateTime(
                now.Year,
                now.Month,
                1);
        }

        var acceptedFormats =
            new[]
            {
                "yyyy-MM",
                "yyyy-M",
                "yyyy/MM",
                "yyyy/M",
            };

        if (DateTime.TryParseExact(
                targetMonthText,
                acceptedFormats,
                System.Globalization
                    .CultureInfo
                    .InvariantCulture,
                System.Globalization
                    .DateTimeStyles
                    .None,
                out var targetMonth))
        {
            return new DateTime(
                targetMonth.Year,
                targetMonth.Month,
                1);
        }

        throw new InvalidDataException("config.yamlのsystem.target_monthは、YYYY-MM、YYYY/MM、またはautoを指定してください。");
    }
}
