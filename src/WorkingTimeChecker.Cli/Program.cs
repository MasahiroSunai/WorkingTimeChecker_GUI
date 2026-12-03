using System.Text;
using WorkingTimeChecker.Core.Configuration;
using WorkingTimeChecker.Core.Execution;
using WorkingTimeChecker.Core.Logging;
using WorkingTimeChecker.Core.Security;

Console.OutputEncoding =
    Encoding.UTF8;

CommandOptions options;

try
{
    options =
        ParseArguments(args);

    RuntimePathOptions.Configure(
        options.ConfigPath,
        options.LogDirectory,
        options.EnvFilePath);

    Directory.CreateDirectory(
        RuntimePathOptions.LogDirectory);
}
catch (Exception exception)
{
    Console.Error.WriteLine(
        "[NG] " + exception.Message);

    ShowUsageToConsole();

    return 2;
}

using var logger =
    new AppLogger(
        RuntimePathOptions.LogDirectory);

using var cancellationTokenSource =
    new CancellationTokenSource();

Console.CancelKeyPress +=
    (_, eventArgs) =>
    {
        eventArgs.Cancel = true;

        logger.WriteLine(
            "中断要求を受け付けました。");

        cancellationTokenSource.Cancel();
    };

try
{
    logger.WriteLine(
        "===== WorkingTimeChecker.Cli 起動 =====");

    logger.WriteLine(
        $"ログファイル: {logger.LogFilePath}");

    logger.WriteLine(
        "[OK] LogDirectory: " +
        RuntimePathOptions.LogDirectory);

    if (options.RuntimeCheck)
    {
        return await RunRuntimeCheckAsync(
            logger,
            cancellationTokenSource.Token);
    }

    if (!File.Exists(
            RuntimePathOptions.ConfigPath))
    {
        logger.WriteError(
            "[NG] config.yamlが見つかりません。");

        logger.WriteError(
            RuntimePathOptions.ConfigPath);

        return 2;
    }

    logger.WriteLine(
        "[OK] ConfigPath: " +
        RuntimePathOptions.ConfigPath);
    if (File.Exists(
            RuntimePathOptions.EnvFilePath))
    {
        logger.WriteLine(
            "[INFO] .env移行元: " +
            RuntimePathOptions.EnvFilePath);
    }
    else
    {
        logger.WriteLine(
            "[INFO] .env移行元はありません。");
    }

    var credentialBootstrapper =
        new EnvironmentCredentialBootstrapper();

    var loadedCredentialCount =
        credentialBootstrapper.LoadOrMigrate(
            RuntimePathOptions.EnvFilePath,
            logger.WriteLine);

    logger.WriteLine(
        "[OK] 認証情報をプロセス環境変数へ設定しました: " +
        $"{loadedCredentialCount}項目");

    var jobRunner =
        new JobRunner();

    int exitCode;

    if (!string.IsNullOrWhiteSpace(
            options.Only))
    {
        logger.WriteLine(
            $"実行対象: {options.Only}");

        if (options.Validate)
        {
            logger.WriteLine(
                "実行モード: 設定検証のみ");
        }

        exitCode =
            await jobRunner.RunOnlyAsync(
                options.Only,
                logger.WriteLine,
                cancellationTokenSource.Token,
                validateOnly: options.Validate);
    }
    else
    {
        WriteExecutionRange(
            options.From,
            options.To,
            logger);

        exitCode =
            await jobRunner.RunRangeAsync(
                options.From,
                options.To,
                logger.WriteLine,
                cancellationTokenSource.Token);
    }

    if (exitCode != 0)
    {
        logger.WriteError(
            "[NG] 処理に失敗しました。" +
            $"終了コード: {exitCode}");

        return exitCode;
    }

    logger.WriteLine(
        "===== [OK] WorkingTimeChecker.Cli 正常終了 =====");

    return 0;
}
catch (OperationCanceledException)
{
    logger.WriteError(
        "[NG] 処理を中断しました。");

    return 20;
}
catch (InvalidOperationException exception)
{
    logger.WriteError(
        $"[NG] {exception.Message}");

    return 3;
}
catch (Exception exception)
{
    logger.WriteError(
        $"[NG] {exception.Message}");

    ShowUsage(logger);

    return 1;
}

static Task<int> RunRuntimeCheckAsync(
    AppLogger logger,
    CancellationToken cancellationToken)
{
    cancellationToken
        .ThrowIfCancellationRequested();

    logger.WriteLine(
        "実行モード: Runtime確認");

    logger.WriteLine(
        "[OK] C# Runtime確認完了");

    return Task.FromResult(0);
}

static CommandOptions ParseArguments(
    string[] commandLineArguments)
{
    if (commandLineArguments.Length == 0)
    {
        throw new ArgumentException(
            "実行範囲を指定してください。");
    }

    string? only = null;
    string? from = null;
    string? to = null;
    string? configPath = null;
    string? logDirectory = null;
    string? envFilePath = null;

    var runAll = false;
    var validate = false;
    var runtimeCheck = false;

    for (var index = 0;
         index < commandLineArguments.Length;
         index++)
    {
        var argument =
            commandLineArguments[index];

        switch (argument.ToLowerInvariant())
        {
            case "--all":
                runAll = true;
                break;

            case "--validate":
                validate = true;
                break;

            case "--runtime-check":
                runtimeCheck = true;
                break;

            case "--only":
                only =
                    ReadOptionValue(
                        commandLineArguments,
                        ref index,
                        "--only");
                break;

            case "--from":
                from =
                    ReadOptionValue(
                        commandLineArguments,
                        ref index,
                        "--from");
                break;

            case "--to":
                to =
                    ReadOptionValue(
                        commandLineArguments,
                        ref index,
                        "--to");
                break;

            case "--config":
                configPath =
                    ReadOptionValue(
                        commandLineArguments,
                        ref index,
                        "--config");
                break;

            case "--log-directory":
                logDirectory =
                    ReadOptionValue(
                        commandLineArguments,
                        ref index,
                        "--log-directory");
                break;

            case "--env":
                envFilePath =
                    ReadOptionValue(
                        commandLineArguments,
                        ref index,
                        "--env");
                break;

            default:
                throw new ArgumentException(
                    $"不明な引数です: {argument}");
        }
    }

    var hasExecutionRange =
        runAll ||
        only is not null ||
        from is not null ||
        to is not null;

    if (runtimeCheck &&
        (hasExecutionRange ||
         validate))
    {
        throw new ArgumentException(
            "--runtime-checkは実行範囲や" +
            "--validateと同時に使えません。");
    }

    if (!runtimeCheck &&
        !hasExecutionRange)
    {
        throw new ArgumentException(
            "実行範囲を指定してください。");
    }

    if (runAll &&
        (only is not null ||
         from is not null ||
         to is not null))
    {
        throw new ArgumentException(
            "--allは他の実行範囲指定と同時に使えません。");
    }

    if (only is not null &&
        (from is not null ||
         to is not null))
    {
        throw new ArgumentException(
            "--onlyは--fromまたは--toと同時に使えません。");
    }

    if (validate &&
        !string.Equals(
            only,
            "ExcelMacro",
            StringComparison.OrdinalIgnoreCase))
    {
        throw new ArgumentException(
            "--validateは--only ExcelMacroと" +
            "組み合わせてください。");
    }

    return new CommandOptions(
        Only: only,
        From: from,
        To: to,
        Validate: validate,
        RuntimeCheck: runtimeCheck,
        ConfigPath: configPath,
        LogDirectory: logDirectory,
        EnvFilePath: envFilePath);
}

static string ReadOptionValue(
    string[] commandLineArguments,
    ref int currentIndex,
    string optionName)
{
    var valueIndex =
        currentIndex + 1;

    if (valueIndex >=
        commandLineArguments.Length)
    {
        throw new ArgumentException(
            $"{optionName}の後に値を指定してください。");
    }

    var value =
        commandLineArguments[valueIndex];

    if (value.StartsWith(
            "--",
            StringComparison.Ordinal))
    {
        throw new ArgumentException(
            $"{optionName}の後に値を指定してください。");
    }

    currentIndex =
        valueIndex;

    return value;
}

static void WriteExecutionRange(
    string? from,
    string? to,
    AppLogger logger)
{
    if (from is null &&
        to is null)
    {
        logger.WriteLine(
            "実行対象: すべてのステップ");

        return;
    }

    if (from is not null &&
        to is not null)
    {
        logger.WriteLine(
            $"実行範囲: {from} → {to}");

        return;
    }

    if (from is not null)
    {
        logger.WriteLine(
            $"実行範囲: {from}以降");

        return;
    }

    logger.WriteLine(
        $"実行範囲: 最初から{to}まで");
}

static void ShowUsage(
    AppLogger logger)
{
    logger.WriteError("");

    logger.WriteError(
        "使用方法:");

    foreach (var line in
             GetUsageLines())
    {
        logger.WriteError(line);
    }
}

static void ShowUsageToConsole()
{
    Console.Error.WriteLine("");

    Console.Error.WriteLine(
        "使用方法:");

    foreach (var line in
             GetUsageLines())
    {
        Console.Error.WriteLine(line);
    }
}

static IReadOnlyList<string> GetUsageLines()
{
    var lines =
        new List<string>
        {
            "  WorkingTimeChecker.Cli.exe --runtime-check",
            "  WorkingTimeChecker.Cli.exe --only ステップ名",
            "  WorkingTimeChecker.Cli.exe " +
            "--only ExcelMacro --validate",
            "  WorkingTimeChecker.Cli.exe --from ステップ名",
            "  WorkingTimeChecker.Cli.exe --to ステップ名",
            "  WorkingTimeChecker.Cli.exe " +
            "--from ステップ名 --to ステップ名",
            "  WorkingTimeChecker.Cli.exe --all",
            "",
            "共通オプション:",
            "  --config config.yamlのパス",
            "  --log-directory ログフォルダー",
            "  --env .envのパス",
            "",
            "指定可能なステップ:",
        };

    foreach (var stepName in
             JobRunner.GetStepNames())
    {
        lines.Add(
            $"  {stepName}");
    }

    return lines;
}

internal sealed record CommandOptions(
    string? Only,
    string? From,
    string? To,
    bool Validate,
    bool RuntimeCheck,
    string? ConfigPath,
    string? LogDirectory,
    string? EnvFilePath);
