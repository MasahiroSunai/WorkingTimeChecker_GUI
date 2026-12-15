using DocumentFormat.OpenXml.Packaging;
using System.Data;
using System.Globalization;
using System.Net;
using System.Text;
using WorkingTimeChecker.Core.Application;
using WorkingTimeChecker.Core.Configuration;
using WorkingTimeChecker.Core.Confluence;
using File = System.IO.File;
using Path = System.IO.Path;

namespace WorkingTimeChecker.Core.Workload;

/// <summary>
/// 工数集計ブックとWeb勤怠CSVを双方向に比較し、
/// 差異HTMLレポートとConfluence結果ページを更新します。
/// </summary>
/// <remarks>
/// HTMLレポートは対象年月ごとに保存し、最新12件を保持します。
/// 7日以上前の未完了一時HTMLは削除します。
/// メール送信は別のSendMailステップで行います。
/// Dry run時も差異HTMLは生成しますが、Confluenceは更新しません。
/// </remarks>
public sealed class CSharpWorkingTimeCheckerStep
{
    /// <summary>
    /// 対象年月、入力ファイル、Confluence設定を読み取るサービスです。
    /// </summary>
    private readonly ConfigFileService _configFileService = new();

    /// <summary>
    /// 入力ファイルの読込み、双方向差異比較、HTML保存、
    /// dndev Confluenceの本文・添付更新を実行します。
    /// </summary>
    /// <param name="configPath">
    /// 実行時に使用するconfig.yamlのパスです。
    /// </param>
    /// <param name="writeLog">
    /// 処理状況を出力するログ処理です。
    /// </param>
    /// <param name="cancellationToken">
    /// 処理のキャンセルトークンです。
    /// </param>
    /// <returns>正常終了時は0です。</returns>
    /// <exception cref="ArgumentException">
    /// configPathが空の場合に発生します。
    /// </exception>
    /// <exception cref="ArgumentNullException">
    /// writeLogがnullの場合に発生します。
    /// </exception>
    /// <exception cref="FileNotFoundException">
    /// 社員マスタ、ワーク対応表、工数集計ブック、
    /// またはWeb勤怠CSVが存在しない場合に発生します。
    /// </exception>
    /// <exception cref="InvalidDataException">
    /// 設定値、CSV、対象年月、またはExcelセル値が不正な場合に発生します。
    /// </exception>
    /// <exception cref="HttpRequestException">
    /// Confluenceページの取得、更新、または添付処理に失敗した場合に発生します。
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// 処理がキャンセルされた場合に発生します。
    /// </exception>
    public async Task<int> RunAsync(string configPath, Action<string> writeLog, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(configPath);
        ArgumentNullException.ThrowIfNull(writeLog);
        cancellationToken.ThrowIfCancellationRequested();

        writeLog("===== WorkingTimeChecker (C#版) 開始 =====");

        var dryRun = bool.TryParse(_configFileService.ReadScalar(configPath, "system", "dry_run"), out var d) && d;
        var targetMonthText = _configFileService.ReadScalar(configPath, "system", "target_month");
        var targetMonth = ResolveTargetMonth(targetMonthText);

        var memberFile = ResolvePath(configPath, "member_file", targetMonth);
        var workMapFile = ResolvePath(configPath, "work_map_file", targetMonth);
        var workloadFile = ResolvePath(configPath, "workload_aggregate_file", targetMonth);
        var webAttendanceFile = ResolvePath(configPath, "web_attendance_file", targetMonth);

        writeLog($"[OK] 対象年月: {targetMonth:yyyy/MM}");
        writeLog($"[OK] 社員マスタ: {memberFile}");
        writeLog($"[OK] ワーク対応表: {workMapFile}");
        writeLog($"[OK] 工数集計Excel: {workloadFile}");
        writeLog($"[OK] Web勤怠CSV: {webAttendanceFile}");

        // 1. 各種データの読み込み
        var (checkMembers, memberMasterNames) = ReadCheckMembers(memberFile);
        var (workloadToWebMap, webToWorkloadMap, localTaskJobs) = ReadWorkMap(workMapFile);
        var (workloadData, employeeNames) = ReadWorkloadExcel(workloadFile);
        foreach (var (employeeNumber, employeeName) in memberMasterNames)
        {
            if (string.IsNullOrWhiteSpace(employeeName))
            {
                continue;
            }

            // 工数集計Excel内の氏名に表記揺れや旧姓が含まれる可能性があるため、
            // 社員マスタCSVに登録されている正式名称で上書きします。
            employeeNames[employeeNumber] = employeeName;
        }
        var (webData, lastDays, localTaskNoNotes) = ReadWebAttendanceCsv(webAttendanceFile, targetMonth, checkMembers, localTaskJobs, employeeNames);
        var workdayMismatches = CheckWorkdayScheduleMismatches(webAttendanceFile, checkMembers);

        writeLog($"[OK] チェック対象社員数: {checkMembers.Count}");

        // 2. 双方向チェック
        var workloadMismatches = CheckWorkloadToWeb(workloadData, webData, checkMembers, employeeNames, workloadToWebMap);
        var webMismatches = CheckWebToWorkload(webData, workloadData, checkMembers, employeeNames, webToWorkloadMap, localTaskJobs);

        writeLog($"[OK] 工数表⇒Web勤怠 不整合件数: {workloadMismatches.Count}");
        writeLog($"[OK] Web勤怠⇒工数表 不整合件数: {webMismatches.Count}");

        // 3. HTML 本文の組み立て
        var attachFiles = new List<string> { workloadFile, webAttendanceFile, workMapFile, memberFile };
        var attachmentLinks = BuildAttachmentLinks(attachFiles);
        var htmlBody = BuildHtmlBody(targetMonth, workloadMismatches, webMismatches, workdayMismatches, localTaskNoNotes, lastDays, checkMembers, employeeNames, attachmentLinks);

        // 4. HTMLレポートの保存
        var reportDirectory = ApplicationPaths.ReportDirectory;
        Directory.CreateDirectory(reportDirectory);
        DeleteOldTemporaryReports(reportDirectory, writeLog);
        var reportPath = ApplicationPaths.GetReportHtmlPath(targetMonth.Year, targetMonth.Month);
        var temporaryReportPath = reportPath + ".tmp";
        await File.WriteAllTextAsync(temporaryReportPath, htmlBody, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), cancellationToken);
        File.Move(temporaryReportPath, reportPath, overwrite: true);
        writeLog($"[OK] 差異HTMLレポートを保存しました: {reportPath}");
        DeleteOldHtmlReports(reportDirectory, keepCount: 12, writeLog);

        // 5. Confluence 更新と添付アップロード
        var dndevUrl = _configFileService.ReadScalar(configPath, "confluence", "dndev", "url");
        var dndevUploadPageId = _configFileService.ReadScalar(configPath, "confluence", "dndev", "upload_page_id");
        var dndevCertificateSubjectName = _configFileService.ReadScalar(configPath, "confluence", "dndev", "certificate_subject_name");
        var dndevUser = Environment.GetEnvironmentVariable("DNDEV_AWS_ID");
        var dndevPass = Environment.GetEnvironmentVariable("DNDEV_AWS_PASSWORD");

        if (!string.IsNullOrWhiteSpace(dndevUploadPageId) && !string.IsNullOrWhiteSpace(dndevUser) && !string.IsNullOrWhiteSpace(dndevPass))
        {
            if (dryRun)
            {
                writeLog($"[INFO] Dry run モードのため Confluence({dndevUploadPageId}) の更新と添付をスキップしました");
            }
            else
            {
                writeLog($">> Confluence ページ {dndevUploadPageId} を更新します");
                using var client = new ConfluenceApiClient(dndevUrl!, dndevUser, dndevPass, dndevCertificateSubjectName, writeLog);
                var (title, _, version) = await client.GetPageAsync(dndevUploadPageId, cancellationToken);
                await client.UpdatePageAsync(dndevUploadPageId, $"工数表とWeb勤怠の不整合チェック結果 - {targetMonth:yyyy/MM}", htmlBody, version, "Updated by C# WorkingTimeChecker", cancellationToken);
                writeLog("[OK] Confluence ページ更新完了");

                foreach (var file in attachFiles.Where(File.Exists))
                {
                    writeLog($"  - 添付アップロード: {Path.GetFileName(file)}");
                    await client.AttachFileAsync(dndevUploadPageId, file, writeLog, cancellationToken);
                }
                writeLog("[OK] 添付ファイルのアップロード完了");
            }
        }

        writeLog("===== [OK] WorkingTimeChecker (C#版) 正常終了 =====");
        return 0;
    }

    /// <summary>
    /// 差異HTMLレポートを新しい順に指定件数だけ保持し、
    /// それより古いレポートを削除します。
    /// </summary>
    /// <param name="reportDirectory">
    /// 差異HTMLレポートの保存フォルダーです。
    /// </param>
    /// <param name="keepCount">
    /// 保持するHTMLレポートの件数です。
    /// </param>
    /// <param name="writeLog">
    /// 処理結果を出力するログ処理です。
    /// </param>
    private static void DeleteOldHtmlReports(string reportDirectory, int keepCount, Action<string> writeLog)
    {
        if (!Directory.Exists(reportDirectory))
        {
            return;
        }

        var obsoleteFiles =
            Directory.EnumerateFiles(reportDirectory, "WorkingTimeChecker_*.html", SearchOption.TopDirectoryOnly)
                .Select(path => new FileInfo(path))
                .OrderByDescending(file => file.Name)
                .Skip(keepCount)
                .ToArray();

        foreach (var obsoleteFile in obsoleteFiles)
        {
            try
            {
                obsoleteFile.Delete();
                writeLog($"[OK] 古い差異HTMLレポートを削除しました: {obsoleteFile.Name}");
            }
            catch (IOException exception)
            {
                writeLog($"[WARN] 古い差異HTMLレポートを削除できませんでした: {obsoleteFile.Name} / {exception.Message}");
            }
            catch (UnauthorizedAccessException exception)
            {
                writeLog($"[WARN] 古い差異HTMLレポートを削除できませんでした: {obsoleteFile.Name} / {exception.Message}");
            }
        }
    }

    /// <summary>
    /// 保存処理の異常終了などで残った古い一時HTMLファイルを削除します。
    /// </summary>
    /// <param name="reportDirectory">
    /// 差異HTMLレポートの保存フォルダーです。
    /// </param>
    /// <param name="writeLog">
    /// 処理結果を出力するログ処理です。
    /// </param>
    private static void DeleteOldTemporaryReports(string reportDirectory, Action<string> writeLog)
    {
        if (!Directory.Exists(reportDirectory))
        {
            return;
        }

        var deletionThreshold = DateTime.Now.AddDays(-7);
        var temporaryReportPaths = Directory.EnumerateFiles(reportDirectory, "WorkingTimeChecker_*.html.tmp", SearchOption.TopDirectoryOnly);

        foreach (var temporaryReportPath in temporaryReportPaths)
        {
            try
            {
                var lastWriteTime = File.GetLastWriteTime(temporaryReportPath);
                if (lastWriteTime >= deletionThreshold)
                {
                    continue;
                }
                File.Delete(temporaryReportPath);
                writeLog($"[OK] 古い一時HTMLを削除しました: {Path.GetFileName(temporaryReportPath)}");
            }
            catch (IOException exception)
            {
                writeLog($"[WARN] 古い一時HTMLを削除できませんでした: {Path.GetFileName(temporaryReportPath)} / {exception.Message}");
            }
            catch (UnauthorizedAccessException exception)
            {
                writeLog($"[WARN] 古い一時HTMLを削除できませんでした: {Path.GetFileName(temporaryReportPath)} / {exception.Message}");
            }
        }
    }

    #region File Reading Helpers
    /// <summary>
    /// 社員マスタから比較対象社員、氏名、社内工数対象フラグを読み取ります。
    /// </summary>
    /// <param name="path">CP932形式の社員マスタCSVのパスです。</param>
    /// <returns>
    /// 比較対象社員ごとの社内工数対象フラグと、社員番号ごとの氏名です。
    /// </returns>
    private static (Dictionary<string, bool> Members, Dictionary<string, string> Names) ReadCheckMembers(string path)
    {
        var members = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        using var reader = new StreamReader(path, Encoding.GetEncoding(932));
        var headerLine = reader.ReadLine();

        if (headerLine is null)
            return (members, names);

        var headers = ParseCsvLine(headerLine);
        var employeeNumberIndex = FindHeaderIndex(headers, "社員番号");
        var employeeNameIndex = FindHeaderIndex(headers, "社員名", "氏名", "名前");
        var checkTargetIndex = FindHeaderIndex(headers, "チェック対象", "チェック対象者", "比較対象");
        var internalWorkIndex = FindHeaderIndex(headers, "社内工数対象", "社内工数");

        while (reader.ReadLine() is { } line)
        {
            var parts = ParseCsvLine(line);
            if (!TryGetCsvValue(parts, employeeNumberIndex, out var employeeNumberText))
            {
                continue;
            }

            if (!TryGetCsvValue(parts, checkTargetIndex, out var checkTargetText) ||
                !string.Equals(checkTargetText, "TRUE", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var employeeNumber = NormalizeEmpId(employeeNumberText);
            if (string.IsNullOrWhiteSpace(employeeNumber))
            {
                continue;
            }

            var isInternalWorkTarget =
                TryGetCsvValue(parts, internalWorkIndex, out var internalWorkText) &&
                string.Equals(internalWorkText, "TRUE", StringComparison.OrdinalIgnoreCase);

            members[employeeNumber] = isInternalWorkTarget;

            if (TryGetCsvValue(parts, employeeNameIndex, out var employeeName) && !string.IsNullOrWhiteSpace(employeeName))
            {
                names[employeeNumber] = employeeName.Trim();
            }
        }

        return (members, names);
    }

    /// <summary>
    /// 社員マスタから比較対象社員の社員番号一覧を取得します。
    /// </summary>
    /// <param name="path">CP932形式の社員マスタCSVのパスです。</param>
    /// <returns>重複を除いた社員番号一覧です。</returns>
    /// <exception cref="InvalidDataException">
    /// 比較対象社員が存在しない場合に発生します。
    /// </exception>
    internal static IReadOnlyList<string> ReadCheckMemberNumbers(string path)
    {
        var (members, _) = ReadCheckMembers(path);
        var employeeNumbers = members.Keys.OrderBy(number => number, StringComparer.Ordinal).ToArray();

        if (employeeNumbers.Length == 0)
        {
            throw new InvalidDataException("社員マスタに比較対象=TRUEの社員が存在しません。");
        }

        return employeeNumbers;
    }

    /// <summary>
    /// CSVヘッダーから候補名のいずれかに一致する列番号を取得します。
    /// </summary>
    /// <param name="headers">CSVのヘッダー一覧です。</param>
    /// <param name="candidates">許可するヘッダー名です。</param>
    /// <returns>0始まりの列番号です。</returns>
    private static int FindHeaderIndex(IReadOnlyList<string> headers, params string[] candidates)
    {
        for (var index = 0; index < headers.Count; index++)
        {
            var header = headers[index].Trim();
            if (candidates.Any(candidate => string.Equals(header, candidate, StringComparison.OrdinalIgnoreCase)))
            {
                return index;
            }
        }

        throw new InvalidDataException($"社員マスタに必要な列がありません: {string.Join(" / ", candidates)}");
    }

    /// <summary>
    /// 指定された列番号のCSV値を安全に取得します。
    /// </summary>
    /// <returns>列が存在する場合はtrueです。</returns>
    private static bool TryGetCsvValue(IReadOnlyList<string> values, int index, out string value)
    {
        if (index < 0 || index >= values.Count)
        {
            value = string.Empty;
            return false;
        }
        value = values[index];

        return true;
    }

    /// <summary>
    /// ワーク対応表から工数表名とWeb勤怠ワーク名の双方向対応、
    /// および社内工数ワーク名を読み取ります。
    /// </summary>
    /// <param name="path">CP932形式のワーク対応表CSVです。</param>
    /// <returns>
    /// 工数表からWeb勤怠への対応、逆方向の対応、社内工数ワーク名です。
    /// </returns>
    private static (Dictionary<string, string> WorkloadToWeb, Dictionary<string, string> WebToWorkload, HashSet<string> LocalTasks) ReadWorkMap(string path)
    {
        var w2web = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var web2w = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var localTasks = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        using var reader = new StreamReader(path, Encoding.GetEncoding(932));
        reader.ReadLine();
        while (reader.ReadLine() is { } line)
        {
            var parts = ParseCsvLine(line);
            if (parts.Length >= 3)
            {
                var prj = parts[0].Trim();
                var task = parts[1].Trim();
                var web = parts[2].Replace("社内PJT-", "").Trim();

                if (string.Equals(prj, "社内工数", StringComparison.OrdinalIgnoreCase))
                    localTasks.Add(web);

                var key = string.IsNullOrEmpty(task) ? prj : $"{prj}-{task}";
                w2web[key] = web;
                web2w[web] = key;
            }
        }
        return (w2web, web2w, localTasks);
    }

    /// <summary>
    /// 工数一覧表から社員別・ワーク別・日別の工数を読み取ります。
    /// </summary>
    /// <remarks>
    /// B列を社員番号、C列を氏名、I列をプロジェクト、J列をタスク、
    /// M列からAQ列を1日から31日の工数として扱います。
    /// 「休憩」で始まるプロジェクトは対象外です。
    /// </remarks>
    /// <param name="path">読込み対象の工数集計ブックのパスです。</param>
    /// <returns>
    /// 社員・ワーク・日別の工数と、社員番号ごとの氏名です。
    /// </returns>
    private static (Dictionary<string, Dictionary<string, Dictionary<int, double>>> Workload, Dictionary<string, string> Names) ReadWorkloadExcel(string path)
    {
        var workload = new Dictionary<string, Dictionary<string, Dictionary<int, double>>>(StringComparer.OrdinalIgnoreCase);
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var doc = SpreadsheetDocument.Open(stream, false);
        var wbPart = doc.WorkbookPart ?? throw new InvalidOperationException("WorkbookPartが見つかりません。");
        var wsPart = ExcelCellReader.GetWorksheetPart(wbPart, ExcelLayouts.WorkList.SheetName);

        var sheetData = wsPart.Worksheet?.GetFirstChild<DocumentFormat.OpenXml.Spreadsheet.SheetData>();
        if (sheetData is null) return (workload, names);

        foreach (var row in sheetData.Elements<DocumentFormat.OpenXml.Spreadsheet.Row>())
        {
            var rowIndex = row.RowIndex?.Value ?? 0;
            if (rowIndex < ExcelLayouts.WorkList.FirstDataRow) continue;

            var empId = NormalizeEmpId(ExcelCellReader.GetCellText(wbPart, ExcelCellReader.GetCell(wsPart, rowIndex, ExcelLayouts.WorkList.EmployeeNumberColumn)));
            var name = ExcelCellReader.GetCellText(wbPart, ExcelCellReader.GetCell(wsPart, rowIndex, ExcelLayouts.WorkList.EmployeeNameColumn));
            if (string.IsNullOrWhiteSpace(empId)) continue;

            names[empId] = name;
            var project = ExcelCellReader.GetCellText(wbPart, ExcelCellReader.GetCell(wsPart, rowIndex, ExcelLayouts.WorkList.ProjectColumn));
            var task = ExcelCellReader.GetCellText(wbPart, ExcelCellReader.GetCell(wsPart, rowIndex, ExcelLayouts.WorkList.TaskColumn));
            if (project.StartsWith("休憩", StringComparison.Ordinal)) continue;

            var key = string.IsNullOrWhiteSpace(task) ? project : $"{project}-{task}";
            if (!workload.ContainsKey(empId)) workload[empId] = new(StringComparer.OrdinalIgnoreCase);
            if (!workload[empId].ContainsKey(key)) workload[empId][key] = new();

            for (var col = ExcelLayouts.WorkList.FirstDayColumn; col <= ExcelLayouts.WorkList.LastDayColumn; col++)
            {
                var day = col - ExcelLayouts.WorkList.FirstDayColumn + 1;
                var val = ExcelCellReader.GetCellDouble(wbPart, ExcelCellReader.GetCell(wsPart, rowIndex, col));
                if (val > 0)
                {
                    workload[empId][key][day] = workload[empId][key].GetValueOrDefault(day) + val;
                }
            }
        }
        return (workload, names);
    }

    /// <summary>
    /// Web勤怠CSVから対象月の社員別・ワーク別・日別工数、
    /// 最終勤務日、社内工数の備考未入力情報を読み取ります。
    /// </summary>
    /// <param name="path">CP932形式のWeb勤怠CSVです。</param>
    /// <param name="targetMonth">集計対象月の月初日です。</param>
    /// <param name="checkMembers">
    /// 社員番号ごとの社内工数対象フラグです。
    /// </param>
    /// <param name="localTasks">社内工数として扱うWeb勤怠ワーク名です。</param>
    /// <param name="names">
    /// 社員番号ごとの氏名です。CSVの氏名で不足分を補完します。
    /// </param>
    /// <returns>
    /// 日別工数、社員ごとの最終勤務日、備考未入力の社内工数一覧です。
    /// </returns>
    private static (Dictionary<string, Dictionary<string, Dictionary<int, double>>> Web, Dictionary<string, int> LastDays, List<LocalTaskNoNote> LocalTaskNoNotes) ReadWebAttendanceCsv
            (string path, DateTime targetMonth, Dictionary<string, bool> checkMembers, HashSet<string> localTasks, Dictionary<string, string> names)
    {
        var web = new Dictionary<string, Dictionary<string, Dictionary<int, double>>>(StringComparer.OrdinalIgnoreCase);
        var lastDays = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var noNotes = new List<LocalTaskNoNote>();
        var monthPrefix = targetMonth.ToString("yyyy/MM", CultureInfo.InvariantCulture);

        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        using var reader = new StreamReader(path, Encoding.GetEncoding(932));
        var headerLine = reader.ReadLine();
        if (headerLine is null)
            return (web, lastDays, noNotes);
        var headers = ParseCsvLine(headerLine);

        var empIdIdx = Array.IndexOf(headers, "社員番号");
        var empNameIdx = Array.FindIndex(headers, h => h.Contains("社員名"));
        var workDateIdx = Array.IndexOf(headers, "勤務日");
        var workNameIdx = Array.FindIndex(headers, h => h.Contains("ワーク名"));
        var hoursIdx = Array.IndexOf(headers, "時間・分");
        var noteIdx = Array.IndexOf(headers, "備考");

        while (reader.ReadLine() is { } line)
        {
            var p = ParseCsvLine(line);
            if (p.Length <= Math.Max(empIdIdx, workDateIdx))
                continue;

            var empId = NormalizeEmpId(p[empIdIdx]);
            var workDate = p[workDateIdx];
            if (string.IsNullOrEmpty(empId) || !workDate.StartsWith(monthPrefix, StringComparison.Ordinal))
                continue;

            var empName = empNameIdx >= 0 && empNameIdx < p.Length ? p[empNameIdx] : "";
            names.TryAdd(empId, empName);

            var workName = workNameIdx >= 0 && workNameIdx < p.Length ? p[workNameIdx].Trim() : "";
            var hours = hoursIdx >= 0 && hoursIdx < p.Length && double.TryParse(p[hoursIdx], out var min) ? min / 60.0 : 0.0;
            var note = noteIdx >= 0 && noteIdx < p.Length ? p[noteIdx].Trim() : "";

            if (!int.TryParse(workDate.Split('/')[^1], out var day))
                continue;
            lastDays[empId] = Math.Max(lastDays.GetValueOrDefault(empId, 0), day);

            if (workName.StartsWith("準）", StringComparison.Ordinal))
                continue;

            if (localTasks.Contains(workName) && checkMembers.GetValueOrDefault(empId))
            {
                if (string.IsNullOrWhiteSpace(note))
                {
                    noNotes.Add(new(empId, names.GetValueOrDefault(empId, empName), workName, day));
                }
            }

            if (!web.ContainsKey(empId)) web[empId] = new(StringComparer.OrdinalIgnoreCase);
            if (!web[empId].ContainsKey(workName)) web[empId][workName] = new();
            web[empId][workName][day] = web[empId][workName].GetValueOrDefault(day) + hours;
        }

        return (web, lastDays, noNotes);
    }

    /// <summary>
    /// 勤務日がワーク開始予定日より前、または完了予定日より後の明細を抽出します。
    /// </summary>
    /// <param name="path">CP932形式のWeb勤怠CSVのパスです。</param>
    /// <param name="checkMembers">比較対象の社員番号一覧です。</param>
    /// <returns>
    /// 不整合がある場合は一覧、ない場合はnullです。
    /// </returns>
    private static List<WorkdayMismatch>? CheckWorkdayScheduleMismatches(string path, Dictionary<string, bool> checkMembers)
    {
        var list = new List<WorkdayMismatch>();
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        using var reader = new StreamReader(path, Encoding.GetEncoding(932));
        var headerLine = reader.ReadLine();
        if (headerLine is null)
            return null;
        var headers = ParseCsvLine(headerLine);

        var empIdIdx = Array.IndexOf(headers, "社員番号");
        var empNameIdx = Array.FindIndex(headers, h => h.Contains("社員名"));
        var dateIdx = Array.IndexOf(headers, "勤務日");
        var workNameIdx = Array.FindIndex(headers, h => h.Contains("ワーク名"));
        var startIdx = Array.FindIndex(headers, h => h.Contains("ワーク開始予定日"));
        var endIdx = Array.FindIndex(headers, h => h.Contains("ワーク完了予定日"));

        while (reader.ReadLine() is { } line)
        {
            var p = ParseCsvLine(line);
            if (p.Length <= Math.Max(startIdx, endIdx))
                continue;
            var empId = NormalizeEmpId(p[empIdIdx]);
            if (!checkMembers.ContainsKey(empId))
                continue;

            var workDate = p[dateIdx];
            var startDate = p[startIdx];
            var endDate = p[endIdx];

            if ((!string.IsNullOrEmpty(startDate) && string.CompareOrdinal(startDate, workDate) > 0) ||
                (!string.IsNullOrEmpty(endDate) && string.CompareOrdinal(endDate, workDate) < 0))
            {
                list.Add(new(empId, p[empNameIdx], p[workNameIdx], workDate, startDate, endDate));
            }
        }
        return list.Count > 0 ? list : null;
    }
    #endregion

    #region Comparison Helpers
    /// <summary>
    /// 工数表の各日工数を基準にWeb勤怠と比較し、差異を抽出します。
    /// </summary>
    /// <remarks>
    /// 差の絶対値が0.001時間を超える行を不整合として扱います。
    /// </remarks>
    /// <param name="workload">工数表から読み取った社員・ワーク・日別工数です。</param>
    /// <param name="web">Web勤怠から読み取った社員・ワーク・日別工数です。</param>
    /// <param name="checkMembers">比較対象社員と社内工数対象フラグです。</param>
    /// <param name="names">社員番号ごとの氏名です。</param>
    /// <param name="workloadToWebMap">
    /// 工数表のプロジェクト・タスク名からWeb勤怠ワーク名への対応です。
    /// </param>
    /// <returns>工数表を基準に検出した不整合一覧です。</returns>
    private static List<WorkMismatchRow> CheckWorkloadToWeb(
        Dictionary<string, Dictionary<string, Dictionary<int, double>>> workload,
        Dictionary<string, Dictionary<string, Dictionary<int, double>>> web,
        Dictionary<string, bool> checkMembers,
        Dictionary<string, string> names,
        Dictionary<string, string> workloadToWebMap)
    {
        var list = new List<WorkMismatchRow>();
        foreach (var (empId, projects) in workload)
        {
            if (!checkMembers.ContainsKey(empId))
                continue;
            var empName = names.GetValueOrDefault(empId, "");

            foreach (var (prjTask, days) in projects)
            {
                if (prjTask.Contains("社内工数") && !checkMembers[empId])
                    continue;

                foreach (var (day, workHours) in days)
                {
                    if (workHours <= 0)
                        continue;

                    var mappedWeb = workloadToWebMap.GetValueOrDefault(prjTask);
                    var webHours = 0.0;
                    if (mappedWeb is not null && web.TryGetValue(empId, out var webWorks) && webWorks.TryGetValue(mappedWeb, out var webDays))
                    {
                        webHours = webDays.GetValueOrDefault(day, 0.0);
                    }

                    // 浮動小数点演算による微小な丸め誤差を許容し、
                    // 差の絶対値が0.001時間を超える場合に不整合と判定します。
                    if (Math.Abs(workHours - webHours) > 0.001)
                    {
                        list.Add(new(empId, empName, prjTask, day, Math.Round(workHours, 2), Math.Round(webHours, 2), mappedWeb != null ? "登録済み" : "未登録"));
                    }
                }
            }
        }
        return list.OrderBy(r => r.EmpId).ThenBy(r => r.Day).ThenBy(r => r.WorkName).ToList();
    }

    /// <summary>
    /// Web勤怠の各日工数を基準に工数表と比較し、差異を抽出します。
    /// </summary>
    /// <remarks>
    /// 差の絶対値が0.001時間を超える行を不整合として扱います。
    /// 社内工数対象外メンバーの社内工数は比較対象外です。
    /// </remarks>
    /// <param name="web">Web勤怠から読み取った社員・ワーク・日別工数です。</param>
    /// <param name="workload">工数表から読み取った社員・ワーク・日別工数です。</param>
    /// <param name="checkMembers">比較対象社員と社内工数対象フラグです。</param>
    /// <param name="names">社員番号ごとの氏名です。</param>
    /// <param name="webToWorkloadMap">Web勤怠ワーク名から工数表のプロジェクト・タスク名への対応です。</param>
    /// <param name="localTasks">社内工数として扱うWeb勤怠ワーク名です。</param>
    /// <returns>Web勤怠を基準に検出した不整合一覧です。</returns>
    private static List<WorkMismatchRow> CheckWebToWorkload(
        Dictionary<string, Dictionary<string, Dictionary<int, double>>> web,
        Dictionary<string, Dictionary<string, Dictionary<int, double>>> workload,
        Dictionary<string, bool> checkMembers,
        Dictionary<string, string> names,
        Dictionary<string, string> webToWorkloadMap,
        HashSet<string> localTasks)
    {
        var list = new List<WorkMismatchRow>();
        foreach (var (empId, works) in web)
        {
            if (!checkMembers.ContainsKey(empId))
                continue;

            var empName = names.GetValueOrDefault(empId, "");
            foreach (var (workName, days) in works)
            {
                if (localTasks.Contains(workName) && !checkMembers[empId])
                    continue;

                foreach (var (day, webHours) in days)
                {
                    if (webHours <= 0)
                        continue;

                    var mappedWorkload = webToWorkloadMap.GetValueOrDefault(workName);
                    var workHours = 0.0;
                    if (mappedWorkload is not null && workload.TryGetValue(empId, out var prjs) && prjs.TryGetValue(mappedWorkload, out var prjDays))
                    {
                        workHours = prjDays.GetValueOrDefault(day, 0.0);
                    }

                    if (Math.Abs(webHours - workHours) > 0.001)
                    {
                        list.Add(new(empId, empName, workName, day, Math.Round(webHours, 2), Math.Round(workHours, 2), mappedWorkload != null ? "登録済み" : "未登録"));
                    }
                }
            }
        }
        return list.OrderBy(r => r.EmpId).ThenBy(r => r.Day).ThenBy(r => r.WorkName).ToList();
    }
    #endregion

    #region HTML Generation
    /// <summary>
    /// 比較結果、勤務日差異、備考未入力、最終勤務日、
    /// 対象メンバー、添付リンクを含むHTML本文を生成します。
    /// </summary>
    /// <returns>Confluence Storage FormatとHTMLメールで使用する本文です。</returns>
    private static string BuildHtmlBody(
        DateTime targetMonth,
        List<WorkMismatchRow> workloadMismatches,
        List<WorkMismatchRow> webMismatches,
        List<WorkdayMismatch>? workdayMismatches,
        List<LocalTaskNoNote> localTaskNoNotes,
        Dictionary<string, int> lastDays,
        Dictionary<string, bool> checkMembers,
        Dictionary<string, string> names,
        string attachmentLinks)
    {
        var sb = new StringBuilder();
        sb.Append($"<div style=\"margin-bottom: 16px; padding-bottom: 8px; border-bottom: 2px solid #666666;\"><span style=\"font-size: 22px; font-weight: bold;\">{targetMonth:yyyy}年{targetMonth:MM}月 工数表とWeb勤怠の不整合チェック結果</span></div>");
        sb.Append("<div style=\"margin: 12px 0 20px 0; padding: 10px 12px; background-color: #fff8e1; border: 1px solid #e0c96c;\">※Web勤怠はAppsから取得しているため、前日または前々日までの入力内容となる場合があります。</div>");
        sb.Append("<div style=\"margin: 10px 0 18px 0;\"><span style=\"display: inline-block; background-color: #d9d9d9; color: #555555; border: 1px solid #b7b7b7; padding: 3px 10px; margin-right: 6px;\">灰色の行</span>ワーク対応表に登録されていない項目です。</div>");

        sb.Append(BuildSectionTitle(1, "工数表 ⇒ Web勤怠の不整合チェック結果"));
        sb.Append("<p style=\"margin: 6px 0 10px 0; color: #555555;\">工数表に入力された工数を基準に、対応するWeb勤怠の工数と比較した結果です。</p>");
        sb.Append(BuildTableHtml(workloadMismatches, ["社員番号", "社員名", "プロジェクト-タスク名", "日付", "工数表工数", "Web勤怠工数", "ワーク対応表"], true));

        sb.Append(BuildSectionTitle(2, "Web勤怠 ⇒ 工数表の不整合チェック結果"));
        sb.Append("<p style=\"margin: 6px 0 10px 0; color: #555555;\">Web勤怠に入力された工数を基準に、対応する工数表の工数と比較した結果です。</p>");
        sb.Append(BuildTableHtml(webMismatches, ["社員番号", "社員名", "ワーク名", "日付", "Web勤怠工数", "工数表工数", "ワーク対応表"], true));

        sb.Append(BuildSectionTitle(3, "勤務日とワーク開始・完了予定日の不整合チェック結果"));
        if (workdayMismatches is null || workdayMismatches.Count == 0)
            sb.Append("<div style=\"margin: 8px 0 20px 0; padding: 10px; background-color: #fafafa; border: 1px solid #d0d0d0; color: #555555;\">不整合なし</div>");
        else
            sb.Append(BuildWorkdayTableHtml(workdayMismatches));

        sb.Append(BuildSectionTitle(4, "社内工数で備考未入力の一覧"));
        sb.Append("<p style=\"margin: 6px 0 10px 0; color: #555555;\">社内工数チェック対象者のみを表示しています。</p>");
        sb.Append(BuildNoNotesTableHtml(localTaskNoNotes));

        sb.Append(BuildSectionTitle(5, "最終勤務入力日"));
        sb.Append(BuildLastDaysTableHtml(lastDays, names));

        sb.Append(BuildSectionTitle(6, "チェック対象メンバー"));
        sb.Append(BuildMembersTableHtml(checkMembers, names));

        sb.Append(BuildSectionTitle(7, "添付ファイル"));
        sb.Append("<p style=\"margin: 6px 0 10px 0; color: #555555;\">今回の確認に使用したファイルです。</p>");
        sb.Append(attachmentLinks);

        return sb.ToString();
    }

    /// <summary>
    /// 番号付きのHTMLセクション見出しを生成します。
    /// </summary>
    /// <param name="num">セクション番号です。</param>
    /// <param name="title">見出し文字列です。</param>
    /// <returns>HTML形式の見出しです。</returns>
    private static string BuildSectionTitle(int num, string title) =>
        $"<div style=\"margin-top: 28px; margin-bottom: 8px; padding: 8px 10px; background-color: #f2f2f2; border-left: 5px solid #666666; font-size: 18px; font-weight: bold;\">{num}. {WebUtility.HtmlEncode(title)}</div>";

    /// <summary>
    /// 工数差異一覧をHTMLテーブルへ変換します。
    /// </summary>
    /// <param name="rows">表示する工数差異です。</param>
    /// <param name="headers">列見出しです。</param>
    /// <param name="grayUnmapped">
    /// ワーク対応表が未登録の行を灰色表示する場合はtrueです。
    /// </param>
    /// <returns>HTML形式のテーブルです。</returns>
    private static string BuildTableHtml(List<WorkMismatchRow> rows, string[] headers, bool grayUnmapped)
    {
        var sb = new StringBuilder();
        sb.Append("<table style=\"border-collapse: collapse; width: 100%; margin-top: 8px; margin-bottom: 24px; font-size: 14px;\"><thead><tr>");
        foreach (var h in headers)
        {
            var align = h.Contains("工数") || h == "日付" ? "right" : "left";
            sb.Append($"<th style=\"background-color: #f2f2f2; border: 1px solid #b7b7b7; padding: 7px 8px; font-weight: bold; text-align: {align}; white-space: nowrap;\">{WebUtility.HtmlEncode(h)}</th>");
        }
        sb.Append("</tr></thead><tbody>");

        if (rows.Count == 0)
        {
            sb.Append($"<tr><td colspan=\"{headers.Length}\" style=\"border: 1px solid #d0d0d0; padding: 10px; color: #555555; background-color: #fafafa;\">該当なし</td></tr>");
        }
        else
        {
            string? prevId = null;
            for (var i = 0; i < rows.Count; i++)
            {
                var r = rows[i];
                var isNewEmp = prevId != null && r.EmpId != prevId;
                var isUnmapped = grayUnmapped && r.MappingStatus == "未登録";
                var bg = isUnmapped ? "#d9d9d9" : (i % 2 == 0 ? "#ffffff" : "#fafafa");
                var borderTop = isNewEmp ? "border-top: 3px solid #808080;" : "";

                sb.Append("<tr>");
                sb.Append($"<td style=\"border: 1px solid #d0d0d0; padding: 7px 8px; background-color: {bg}; white-space: nowrap; {borderTop}\">{WebUtility.HtmlEncode(r.EmpId)}</td>");
                sb.Append($"<td style=\"border: 1px solid #d0d0d0; padding: 7px 8px; background-color: {bg}; {borderTop}\">{WebUtility.HtmlEncode(r.EmpName)}</td>");
                sb.Append($"<td style=\"border: 1px solid #d0d0d0; padding: 7px 8px; background-color: {bg}; {borderTop}\">{WebUtility.HtmlEncode(r.WorkName)}</td>");
                sb.Append($"<td style=\"border: 1px solid #d0d0d0; padding: 7px 8px; background-color: {bg}; text-align: right; {borderTop}\">{r.Day}</td>");
                sb.Append($"<td style=\"border: 1px solid #d0d0d0; padding: 7px 8px; background-color: {bg}; font-weight: bold; text-align: right; {borderTop}\">{r.SourceHours:F2}</td>");
                sb.Append($"<td style=\"border: 1px solid #d0d0d0; padding: 7px 8px; background-color: {bg}; font-weight: bold; text-align: right; {borderTop}\">{r.ComparisonHours:F2}</td>");
                sb.Append($"<td style=\"border: 1px solid #d0d0d0; padding: 7px 8px; background-color: {bg}; {(isUnmapped ? "font-weight: bold;" : "")} {borderTop}\">{WebUtility.HtmlEncode(r.MappingStatus)}</td>");
                sb.Append("</tr>");
                prevId = r.EmpId;
            }
        }
        sb.Append("</tbody></table>");
        return sb.ToString();
    }

    /// <summary>
    /// 勤務日がワーク予定期間外となっている明細を
    /// HTMLテーブルへ変換します。
    /// </summary>
    /// <param name="rows">表示する予定期間外の勤務明細です。</param>
    /// <returns>HTML形式のテーブルです。</returns>
    private static string BuildWorkdayTableHtml(List<WorkdayMismatch> rows)
    {
        var sb = new StringBuilder();
        sb.Append("<table style=\"border-collapse: collapse; width: 100%; margin-top: 8px; margin-bottom: 24px; font-size: 14px;\"><thead><tr>");
        string[] headers = ["社員番号", "社員名", "ワーク名", "勤務日", "ワーク開始予定日", "ワーク完了予定日"];
        foreach (var h in headers) sb.Append($"<th style=\"background-color: #f2f2f2; border: 1px solid #b7b7b7; padding: 7px 8px; font-weight: bold;\">{h}</th>");
        sb.Append("</tr></thead><tbody>");
        foreach (var r in rows)
        {
            sb.Append($"<tr><td style=\"border: 1px solid #d0d0d0; padding: 7px 8px;\">{WebUtility.HtmlEncode(r.EmpId)}</td><td style=\"border: 1px solid #d0d0d0; padding: 7px 8px;\">{WebUtility.HtmlEncode(r.EmpName)}</td><td style=\"border: 1px solid #d0d0d0; padding: 7px 8px;\">{WebUtility.HtmlEncode(r.WorkName)}</td><td style=\"border: 1px solid #d0d0d0; padding: 7px 8px;\">{WebUtility.HtmlEncode(r.WorkDate)}</td><td style=\"border: 1px solid #d0d0d0; padding: 7px 8px;\">{WebUtility.HtmlEncode(r.StartDate)}</td><td style=\"border: 1px solid #d0d0d0; padding: 7px 8px;\">{WebUtility.HtmlEncode(r.EndDate)}</td></tr>");
        }
        sb.Append("</tbody></table>");
        return sb.ToString();
    }

    /// <summary>
    /// 備考が入力されていない社内工数明細を
    /// HTMLテーブルへ変換します。
    /// </summary>
    /// <param name="rows">表示する備考未入力明細です。</param>
    /// <returns>HTML形式のテーブルです。</returns>
    private static string BuildNoNotesTableHtml(List<LocalTaskNoNote> rows)
    {
        var sb = new StringBuilder();
        sb.Append("<table style=\"border-collapse: collapse; width: 100%; margin-top: 8px; margin-bottom: 24px; font-size: 14px;\"><thead><tr>");
        string[] headers = ["社員番号", "社員名", "ワーク名", "日付"];
        foreach (var h in headers) sb.Append($"<th style=\"background-color: #f2f2f2; border: 1px solid #b7b7b7; padding: 7px 8px; font-weight: bold;\">{h}</th>");
        sb.Append("</tr></thead><tbody>");
        if (rows.Count == 0)
            sb.Append("<tr><td colspan=\"4\" style=\"border: 1px solid #d0d0d0; padding: 10px; color: #555555; background-color: #fafafa;\">該当なし</td></tr>");
        else
            foreach (var r in rows) sb.Append($"<tr><td style=\"border: 1px solid #d0d0d0; padding: 7px 8px;\">{WebUtility.HtmlEncode(r.EmpId)}</td><td style=\"border: 1px solid #d0d0d0; padding: 7px 8px;\">{WebUtility.HtmlEncode(r.EmpName)}</td><td style=\"border: 1px solid #d0d0d0; padding: 7px 8px;\">{WebUtility.HtmlEncode(r.WorkName)}</td><td style=\"border: 1px solid #d0d0d0; padding: 7px 8px; text-align: right;\">{r.Day}</td></tr>");
        sb.Append("</tbody></table>");
        return sb.ToString();
    }

    /// <summary>
    /// 社員ごとの最終勤務入力日をHTMLテーブルへ変換します。
    /// </summary>
    /// <param name="lastDays">社員番号ごとの最終勤務日です。</param>
    /// <param name="names">社員番号ごとの氏名です。</param>
    /// <returns>HTML形式のテーブルです。</returns>
    private static string BuildLastDaysTableHtml(Dictionary<string, int> lastDays, Dictionary<string, string> names)
    {
        var sb = new StringBuilder();
        sb.Append("<table style=\"border-collapse: collapse; width: 100%; margin-top: 8px; margin-bottom: 24px; font-size: 14px;\"><thead><tr><th>社員番号</th><th>社員名</th><th style=\"text-align: right;\">最終勤務日</th></tr></thead><tbody>");
        foreach (var (empId, day) in lastDays.OrderBy(x => x.Key))
            sb.Append($"<tr><td style=\"border: 1px solid #d0d0d0; padding: 7px 8px;\">{WebUtility.HtmlEncode(empId)}</td><td style=\"border: 1px solid #d0d0d0; padding: 7px 8px;\">{WebUtility.HtmlEncode(names.GetValueOrDefault(empId, ""))}</td><td style=\"border: 1px solid #d0d0d0; padding: 7px 8px; text-align: right;\">{day}</td></tr>");
        sb.Append("</tbody></table>");
        return sb.ToString();
    }

    /// <summary>
    /// チェック対象社員と社内工数対象状態を
    /// HTMLテーブルへ変換します。
    /// </summary>
    /// <param name="checkMembers">
    /// 社員番号ごとの社内工数対象フラグです。
    /// </param>
    /// <param name="names">社員番号ごとの氏名です。</param>
    /// <returns>HTML形式のテーブルです。</returns>
    private static string BuildMembersTableHtml(Dictionary<string, bool> checkMembers, Dictionary<string, string> names)
    {
        var sb = new StringBuilder();
        sb.Append("<table style=\"border-collapse: collapse; width: 100%; margin-top: 8px; margin-bottom: 24px; font-size: 14px;\"><thead><tr><th>社員番号</th><th>社員名</th><th>社内工数対象</th></tr></thead><tbody>");
        foreach (var (empId, isLocal) in checkMembers.OrderBy(x => x.Key))
            sb.Append($"<tr><td style=\"border: 1px solid #d0d0d0; padding: 7px 8px;\">{WebUtility.HtmlEncode(empId)}</td><td style=\"border: 1px solid #d0d0d0; padding: 7px 8px;\">{WebUtility.HtmlEncode(names.GetValueOrDefault(empId, ""))}</td><td style=\"border: 1px solid #d0d0d0; padding: 7px 8px;\">{(isLocal ? "対象" : "対象外")}</td></tr>");
        sb.Append("</tbody></table>");
        return sb.ToString();
    }

    /// <summary>
    /// 指定ファイルを参照するConfluence添付リンクを生成します。
    /// </summary>
    /// <param name="filePaths">添付ファイルのパス一覧です。</param>
    /// <returns>Confluence Storage Format形式の添付リンクです。</returns>
    private static string BuildAttachmentLinks(IEnumerable<string> filePaths)
    {
        var sb = new StringBuilder();
        foreach (var path in filePaths.Where(p => !string.IsNullOrWhiteSpace(p)))
        {
            var name = Path.GetFileName(path);
            sb.Append($"<p><ac:link><ri:attachment ri:filename=\"{WebUtility.HtmlEncode(name)}\"/></ac:link></p>");
        }
        return sb.ToString();
    }
    #endregion

    #region Utilities

    private string ResolvePath(string configPath, string key, DateTime targetMonth)
    {
        var raw = _configFileService.ReadScalar(configPath, "paths", key);
        if (string.IsNullOrWhiteSpace(raw))
            throw new InvalidDataException($"paths.{key}が未設定です。");
        return Path.GetFullPath(raw
            .Replace("{YYYY}", targetMonth.ToString("yyyy"), StringComparison.Ordinal)
            .Replace("{YY}", targetMonth.ToString("yy"), StringComparison.Ordinal)
            .Replace("{MM}", targetMonth.ToString("MM"), StringComparison.Ordinal)
            .Replace("{M}", targetMonth.Month.ToString(), StringComparison.Ordinal)
            .Replace("{target_month}", targetMonth.ToString("yyyy-MM"), StringComparison.Ordinal));
    }

    private static DateTime ResolveTargetMonth(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || string.Equals(text, "auto", StringComparison.OrdinalIgnoreCase))
        {
            var now = DateTime.Now;
            return new DateTime(now.Year, now.Month, 1);
        }
        var formats = new[] { "yyyy-MM", "yyyy-M", "yyyy/MM", "yyyy/M" };

        if (DateTime.TryParseExact(text, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
        {
            return new DateTime(d.Year, d.Month, 1);
        }
        else
        {
            throw new InvalidDataException("system.target_monthの形式が不正です。");
        }

    }

    private static string NormalizeEmpId(string? val)
    {
        if (string.IsNullOrWhiteSpace(val))
            return "";
        var t = val.Trim();
        return t.EndsWith(".0", StringComparison.Ordinal) ? t[..^2] : t;
    }

    private static string[] ParseCsvLine(string line)
    {
        var result = new List<string>();
        var sb = new StringBuilder();
        var inQuotes = false;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (c == '"')
            {
                if (inQuotes && i + 1 < line.Length && line[i + 1] == '"') { sb.Append('"'); i++; }
                else inQuotes = !inQuotes;
            }
            else if (c == ',' && !inQuotes)
            {
                result.Add(sb.ToString().Trim());
                sb.Clear();
            }
            else sb.Append(c);
        }
        result.Add(sb.ToString().Trim());
        return result.ToArray();
    }

    /// <summary>
    /// 工数表とWeb勤怠の工数突合における1日単位の差異情報を表します。
    /// </summary>
    /// <param name="EmpId">社員番号。</param>
    /// <param name="EmpName">社員氏名。</param>
    /// <param name="WorkName">比較対象のプロジェクト・タスク名またはワーク名。</param>
    /// <param name="Day">対象日(1〜31)。</param>
    /// <param name="SourceHours">基準側の工数（時間）。</param>
    /// <param name="ComparisonHours">比較対象側の工数（時間）。</param>
    /// <param name="MappingStatus">ワーク対応表への登録状態（「登録済み」または「未登録」）。</param>
    private sealed record WorkMismatchRow(string EmpId, string EmpName, string WorkName, int Day, double SourceHours, double ComparisonHours, string MappingStatus);

    /// <summary>
    /// 勤務日がワークの予定期間外である明細を表します。
    /// </summary>
    /// <param name="EmpId">社員番号です。</param>
    /// <param name="EmpName">社員氏名です。</param>
    /// <param name="WorkName">比較対象のワーク名です。</param>
    /// <param name="WorkDate">勤務日です。</param>
    /// <param name="StartDate">ワークの開始日です。</param>
    /// <param name="EndDate">ワークの終了日です。</param>
    private sealed record WorkdayMismatch(string EmpId, string EmpName, string WorkName, string WorkDate, string StartDate, string EndDate);

    /// <summary>
    /// 備考が入力されていない社内工数明細を表します。
    /// </summary>
    /// <param name="EmpId">社員番号です。</param>
    /// <param name="EmpName">社員氏名です。</param>
    /// <param name="WorkName">比較対象のワーク名です。</param>
    /// <param name="Day">対象日です。</param>
    private sealed record LocalTaskNoNote(string EmpId, string EmpName, string WorkName, int Day);
    #endregion
}
