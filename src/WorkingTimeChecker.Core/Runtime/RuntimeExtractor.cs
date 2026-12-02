using System.IO.Compression;
using System.Security.Cryptography;
using WorkingTimeChecker.Core.Application;

namespace WorkingTimeChecker.Core.Runtime;

public sealed class RuntimeExtractor
{
    private const string PythonScriptsResourceName =
        "WorkingTimeChecker.Resources.python-scripts.zip";

    public string EnsurePythonScriptsExtracted(
        Action<string> writeLog)
    {
        var runtimeDirectory =
            ApplicationPaths.RuntimeDirectory;

        var scriptsDirectory =
            Path.Combine(
                runtimeDirectory,
                "Scripts");

        var versionFilePath =
            Path.Combine(
                runtimeDirectory,
                ".scripts-hash");

        var embeddedScriptsHash = GetEmbeddedScriptsHash();

        if (IsCurrentVersionInstalled(
                scriptsDirectory,
                versionFilePath,
                embeddedScriptsHash))
        {
            writeLog(
                "[OK] 展開済みPythonスクリプトを使用します: " +
                scriptsDirectory
            );

            return scriptsDirectory;
        }

        writeLog(
            "組み込みPythonスクリプトを展開します。"
        );

        Directory.CreateDirectory(runtimeDirectory);

        var temporaryDirectory = Path.Combine(
            runtimeDirectory,
            "scripts.tmp"
        );

        if (Directory.Exists(temporaryDirectory))
        {
            Directory.Delete(
                temporaryDirectory,
                recursive: true
            );
        }

        Directory.CreateDirectory(temporaryDirectory);

        try
        {
            ExtractResourceToDirectory(
                temporaryDirectory
            );

            ValidateExtractedFiles(
                temporaryDirectory
            );

            if (Directory.Exists(scriptsDirectory))
            {
                Directory.Delete(
                    scriptsDirectory,
                    recursive: true
                );
            }

            Directory.Move(
                temporaryDirectory,
                scriptsDirectory
            );

            File.WriteAllText(
                versionFilePath,
                embeddedScriptsHash);
        }
        catch
        {
            if (Directory.Exists(temporaryDirectory))
            {
                Directory.Delete(
                    temporaryDirectory,
                    recursive: true
                );
            }

            throw;
        }

        writeLog(
            "[OK] Pythonスクリプトを展開しました: " +
            scriptsDirectory
        );

        return scriptsDirectory;
    }

    private static bool IsCurrentVersionInstalled(
        string scriptsDirectory,
        string hashFilePath,
        string expectedHash)
    {
        if (!Directory.Exists(
                scriptsDirectory) ||
            !File.Exists(
                hashFilePath))
        {
            return false;
        }

        var installedHash =
            File.ReadAllText(
                hashFilePath)
            .Trim();

        if (!string.Equals(
                installedHash,
                expectedHash,
                StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        try
        {
            ValidateExtractedFiles(
                scriptsDirectory);

            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string GetEmbeddedScriptsHash()
    {
        var assembly =
            typeof(RuntimeExtractor).Assembly;

        using var resourceStream =
            assembly.GetManifestResourceStream(
                PythonScriptsResourceName)
            ?? throw new InvalidOperationException(
                "組み込みPythonスクリプトが見つかりません。");

        using var sha256 =
            SHA256.Create();

        var hash =
            sha256.ComputeHash(
                resourceStream);

        return Convert.ToHexString(
            hash);
    }

    private static void ExtractResourceToDirectory(
        string destinationDirectory)
    {
        var assembly =
            typeof(RuntimeExtractor).Assembly;

        using var resourceStream =
            assembly.GetManifestResourceStream(
                PythonScriptsResourceName
            );

        if (resourceStream is null)
        {
            throw new InvalidOperationException(
                "組み込みPythonスクリプトが" +
                "見つかりません。"
            );
        }

        using var zipArchive = new ZipArchive(
            resourceStream,
            ZipArchiveMode.Read
        );

        zipArchive.ExtractToDirectory(
            destinationDirectory,
            overwriteFiles: true
        );
    }

    private static void ValidateExtractedFiles(
        string scriptsDirectory)
    {
        var requiredFiles = new[]
        {
            "ConfluenceDownload.py",
            "WebAttendanceDownload.py",
            "WorkingTimeChecker.py",
            "CopyConfluence.py",
            "PostRocketChatMessage.py",
            Path.Combine(
                "utils",
                "__init__.py"
            ),
            Path.Combine(
                "utils",
                "config_loader.py"
            ),
            Path.Combine(
                "utils",
                "logger_utils.py"
            ),
        };

        foreach (var relativePath in requiredFiles)
        {
            var fullPath = Path.Combine(
                scriptsDirectory,
                relativePath
            );

            if (!File.Exists(fullPath))
            {
                throw new FileNotFoundException(
                    "展開したPythonスクリプトに" +
                    "必要なファイルがありません。",
                    fullPath
                );
            }
        }
    }
}
