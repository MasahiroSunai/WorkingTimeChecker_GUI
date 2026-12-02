# -*- coding: utf-8 -*-
"""
WebAttendanceDownload.py

Salesforce CLI を使用してWeb勤怠レポートを取得し、CSVファイルへ保存します。
"""

import argparse
import csv
import json
import os
import shutil
import subprocess
import sys
from datetime import datetime
from utils.config_loader import load_config
from utils.logger_utils import setup_logger

logger = setup_logger("WebAttendanceDownload")


def run_sf_command(cmd_args: list[str], timeout: int = 60) -> dict:
    """
    Salesforce CLI コマンドを実行し、JSON出力をパースして返します。
    """
    sf_command = (
        shutil.which("sf.cmd")
        or shutil.which("sf.exe")
        or shutil.which("sf")
    )

    if not sf_command:
        raise FileNotFoundError(
            "Salesforce CLIが見つかりません。"
            "sf CLIをインストールし、PATHを設定してください。"
        )

    full_cmd = [sf_command] + cmd_args + ["--json"]
    logger.info(f"CLI実行: {' '.join(full_cmd)}")

    try:
        result = subprocess.run(
            full_cmd,
            capture_output=True,
            text=True,
            encoding="utf-8",
            errors="replace",
            timeout=timeout,
            shell=False,
        )
    except subprocess.TimeoutExpired:
        raise TimeoutError(f"Salesforce CLI コマンドがタイムアウトしました ({timeout}秒)")
    except Exception as e:
        raise RuntimeError(f"Salesforce CLI の起動に失敗しました: {e}")

    if not result.stdout:
        error_msg = result.stderr.strip() if result.stderr else "出力がありません。"
        raise RuntimeError(f"CLI実行エラー: {error_msg}")

    try:
        data = json.loads(result.stdout)
    except json.JSONDecodeError as error:
        raise ValueError(
            "CLI出力のJSONパースに失敗しました: "
            f"{result.stdout[:500]}"
        ) from error

    cli_status = data.get("status")
    api_result = data.get("result") or {}
    http_status = api_result.get("statusCode")

    if cli_status not in (None, 0) or (
        isinstance(http_status, int)
        and http_status >= 400
    ):
        error_body = api_result.get("body")
        message = data.get("message")

        if error_body:
            message = json.dumps(
                error_body,
                ensure_ascii=False,
            )

        if not message:
            message = (
                result.stderr.strip()
                if result.stderr
                else "不明なエラー"
            )

        raise RuntimeError(
            "Salesforce CLI/APIエラー: "
            f"cliStatus={cli_status}, "
            f"httpStatus={http_status}, "
            f"details={message}"
        )

    return data


def download_report_data(target_org: str, report_id: str, timeout: int) -> dict:
    """
    Reports and Dashboards API を呼び出してレポートの実行結果を取得します。
    """
    endpoint = f"/services/data/v68.0/analytics/reports/{report_id}?includeDetails=true"
    cmd_args = [
        "api", "request", "rest", endpoint,
        "--target-org", target_org,
        "--method", "GET"
    ]
    response = run_sf_command(
        cmd_args,
        timeout=timeout,
    )

    api_result = response.get("result") or {}
    response_body = api_result.get("body")

    if response_body is None:
        raise ValueError(
            "Salesforce APIレスポンスにbodyがありません。"
        )

    if not isinstance(response_body, dict):
        raise ValueError(
            "SalesforceレポートAPIのbody形式が不正です: "
            f"{type(response_body).__name__}"
        )

    return response_body


def convert_report_json_to_csv(report_json: dict, output_csv_path: str, encoding: str = "utf-8-sig"):
    """
    Salesforce レポート API の JSON レスポンスをパースし、フラットな CSV ファイルとして出力します。
    """
    metadata = report_json.get("reportMetadata", {})
    extended_metadata = report_json.get("reportExtendedMetadata", {})

    # 列ヘッダー情報の取得
    detail_columns = metadata.get("detailColumns", [])
    column_info_map = extended_metadata.get("detailColumnInfo", {})

    headers = [
        column_info_map.get(col, {}).get("label", col)
        for col in detail_columns
    ]

    # 行データの取得 (FactMap: 'T!T' はサマリーなしの表形式レポート)
    fact_map = report_json.get("factMap", {})
    rows_data = []

    for key, fact in fact_map.items():
        rows = fact.get("rows", [])
        for r in rows:
            data_cells = r.get("dataCells", [])
            row_values = [cell.get("label", "") for cell in data_cells]
            rows_data.append(row_values)

    if not rows_data:
        raise ValueError(
            "Salesforceレポートの明細が0件です。"
            "レポート条件と参照権限を確認してください。"
    )

    # 出力先ディレクトリの作成
    os.makedirs(os.path.dirname(os.path.abspath(output_csv_path)), exist_ok=True)

    with open(output_csv_path, mode="w", newline="", encoding=encoding) as f:
        writer = csv.writer(f)
        writer.writerow(headers)
        writer.writerows(rows_data)

    logger.info(f"[OK] レポートデータを保存しました: {output_csv_path} (行数: {len(rows_data)})")


def main():
    parser = argparse.ArgumentParser(description="Salesforce レポートダウンロード (CLI版)")
    parser.add_argument("--config", required=True, help="config.yaml のパス")
    args = parser.parse_args()

    config = load_config(args.config)

    salesforce_cfg = config.get("salesforce", {})
    target_org = salesforce_cfg.get("target_org")
    report_id = salesforce_cfg.get("report_id")
    timeout = salesforce_cfg.get("timeout_seconds", 60)

    if not target_org or not report_id:
        logger.error("[NG] config.yaml に salesforce.target_org または salesforce.report_id が設定されていません。")
        sys.exit(1)

    # 出力ファイルパスの解決
    output_path = config.get("paths", {}).get("web_attendance_file")
    if not output_path:
        logger.error("[NG] paths.web_attendance_file が未設定です。")
        sys.exit(1)

    # 年月プレースホルダーの展開
    target_month = config.get("system", {}).get("target_month", "auto")
    if target_month == "auto":
        now = datetime.now()
        yyyy = f"{now.year:04d}"
        mm = f"{now.month:02d}"
        yy = f"{now.year % 100:02d}"
    else:
        parsed = datetime.strptime(target_month.replace("/", "-"), "%Y-%m")
        yyyy = f"{parsed.year:04d}"
        mm = f"{parsed.month:02d}"
        yy = f"{parsed.year % 100:02d}"

    output_path = output_path.replace("{YYYY}", yyyy).replace("{MM}", mm).replace("{YY}", yy)

    logger.info("===== Web勤怠データ取得 (Salesforce CLI) 開始 =====")
    logger.info(f"Target Org: {target_org}")
    logger.info(f"Report ID : {report_id}")
    logger.info(f"Output CSV: {output_path}")

    try:
        report_json = download_report_data(target_org, report_id, timeout)
        convert_report_json_to_csv(report_json, output_path, encoding="cp932")
        logger.info("===== [OK] Web勤怠データ取得 正常終了 =====")
        sys.exit(0)
    except Exception as e:
        logger.error(f"[NG] 取得処理に失敗しました: {e}")
        sys.exit(1)


if __name__ == "__main__":
    main()
