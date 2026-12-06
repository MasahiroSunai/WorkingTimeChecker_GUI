using System.Text;

namespace WorkingTimeChecker.Core.Logging;

/// <summary>
/// コンソールと日単位のログファイルへスレッドセーフにログを出力します。
/// </summary>
public sealed class AppLogger : IDisposable
{
    /// <summary>
    /// コンソール出力とファイル出力を同一単位で直列化するためのロックです。
    /// </summary>
    private readonly object _lockObject = new();

    /// <summary>
    /// 日単位ログファイルへの追記に使用するライターです。
    /// </summary>
    private readonly StreamWriter _writer;

    /// <summary>
    /// 現在書き込んでいるログファイルの絶対パスを取得します。
    /// </summary>
    public string LogFilePath { get; }

    /// <summary>
    /// 指定フォルダーに日単位のログファイルを開きます。
    /// </summary>
    /// <param name="logDirectory">ログファイルの保存先です。</param>
    public AppLogger(string logDirectory)
    {
        Directory.CreateDirectory(logDirectory);

        LogFilePath = Path.Combine(
            logDirectory,
            $"WorkingTimeChecker_{DateTime.Now:yyyyMMdd}.log"
        );

        _writer = new StreamWriter(
            LogFilePath,
            append: true,
            new UTF8Encoding(
                encoderShouldEmitUTF8Identifier: true
            )
        )
        {
            AutoFlush = true
        };
    }

    /// <summary>
    /// 標準出力とログファイルへメッセージを出力します。
    /// </summary>
    /// <param name="message">出力するメッセージです。</param>
    public void WriteLine(string message)
    {
        var logLine =
            $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {message}";

        lock (_lockObject)
        {
            Console.WriteLine(message);
            _writer.WriteLine(logLine);
        }
    }

    /// <summary>
    /// 標準エラー出力とログファイルへメッセージを出力します。
    /// </summary>
    /// <param name="message">エラーとして出力するメッセージです。</param>
    public void WriteError(string message)
    {
        var logLine =
            $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {message}";

        lock (_lockObject)
        {
            Console.Error.WriteLine(message);
            _writer.WriteLine(logLine);
        }
    }

    /// <summary>
    /// ログファイルへの書込みを終了し、ライターを破棄します。
    /// </summary>
    public void Dispose()
    {
        lock (_lockObject)
        {
            _writer.Dispose();
        }
    }
}
