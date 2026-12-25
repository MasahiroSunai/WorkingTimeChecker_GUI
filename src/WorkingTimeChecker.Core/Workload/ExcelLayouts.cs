namespace WorkingTimeChecker.Core.Workload;

/// <summary>
/// 工数集計で使用するExcelの行・列位置を定義します。
/// 行番号と列番号は1始まりです。
/// </summary>
internal static class ExcelLayouts
{
    /// <summary>
    /// 個人工数表のレイアウトです。
    /// </summary>
    internal static class Member
    {
        public const int FirstWorkRow = 13;
        public const int LastWorkRow = 100;
        public const int WorkRowInterval = 2;

        public const int FirstSourceColumn = 2;  // B列
        public const int LastSourceColumn = 42;  // AP列

        public const int ProjectColumn = 7;     // G列
        public const int TaskColumn = 7;        // G列
        public const int NoteColumn = 9;        // I列
        public const int TotalColumn = 42;      // AP列

        public const string OvertimeCell = "AQ2";
        public const string TravelCostCell = "G417";
    }

    /// <summary>
    /// 工数集計ブックの工数一覧表のレイアウトです。
    /// </summary>
    internal static class WorkList
    {
        public const string SheetName = "工数一覧表";

        public const uint FirstDataRow = 7;

        public const int FirstDataColumn = 4;   // D列
        public const int LastDataColumn = 44;      // AR列

        public const int EmployeeNumberColumn = 2;
        public const int EmployeeNameColumn = 3;
        public const int ProjectColumn = 9;
        public const int TaskColumn = 10;
        public const int NoteColumn = 11;
        public const int FirstDayColumn = 13;
        public const int LastDayColumn = 43;
        public const int TotalColumn = 44;

        public const int UpdateTimeRow = 2;

        public const int UpdateTimeColumn = 7; // G列
    }

    /// <summary>
    /// 工数集計ブックの残業・社内工数時間シートのレイアウトです。
    /// </summary>
    internal static class Overtime
    {
        public const string SheetName = "残業・社内工数時間";

        public const uint FirstDataRow = 3;
        public const int FirstDataColumn = 2; // B列
        public const int LastDataColumn = 6;  // F列
    }

    /// <summary>
    /// 工数集計ブックの設定シートのレイアウトです。
    /// </summary>
    internal static class Settings
    {
        public const string SheetName = "工数集計表_設定シート";
        public const string YearCell = "B8";
        public const string MonthCell = "C8";
        public const string ServerPathCell = "G8";
        public const string NameCell = "D8";
        public const string EmployeeNumberCell = "H8";
        public const string FullNameCell = "I8";
    }
}
