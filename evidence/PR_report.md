# PR 報告書: P1-00/P1-01 基盤 + Phase 1 サービス層

**レビュー依頼先: Claude Code (docs/18・CLAUDE.md に基づく独立レビュー)**

| 項目 | 値 |
|---|---|
| ブランチ | `feature/p1-00-01-foundation` |
| Base SHA | `6eb7d2f` (master: 仕様パック v0.2 ベースライン) |
| Head SHA | `720c9bdc8c03c871026d9271337b6774a2317f50` |
| リモート | **なし** — git remote が未設定のため GitHub PR は作成不可。本報告書 + ブランチ差分で代替。リモート設定後に正規 PR 化が必要 |
| 環境 | Windows 11 x64, .NET SDK 10.0.402 |
| 範囲 | P1-00 (SpatiaLite PoC), P1-01 (雛形/MD3/CI相当), P1-02/03/04/05/06 のサービス層部分 |

## ビルド・テスト証跡

- `dotnet build BuildingGIS.sln` — 成功 (警告: tools/Poc の CS8604 x4 のみ)
- テスト実行証跡 (TRX): `evidence/P1-tests/`
  - UnitTests.trx — 12/12 PASS
  - IntegrationTests.trx — 33/33 PASS (実SQLiteファイル + 実SpatiaLite, in-memory不使用)
  - UiTests.trx — 2/2 PASS (FlaUI対話試験は環境変数でゲート、未実行)
- P1-00 PoC 証跡: `evidence/P1-00/poc_report.md`, `spatialite_poc_output.txt`
  - mod_spatialite NuGet **4.3.0.1** → SpatiaLite 4.3.0a ロード、空間メタデータ/R*Tree/ST_Intersects/ST_Covers/測地距離/座標変換 全PASS

## 機能トレーサビリティ更新 (機能トレーサビリティ.csv)

- `実装済(UT/IT済)` 12件: A01, A02, I03, I04, I05, O08, O16, O25, O26, O30, O39, O40
- `一部実装` 31件: サービス/リポジトリ層実装済みだが UT/IT 証跡なし、またはモック/部分機能
- `未実装` (Phase1内): A19, O06, O23 + Phase 2〜6 全件
- ST (総合試験) は全機能 ID で未実行 — UI 実画面が未整備のため

## 追加テスト管理CSV (DB-T01〜T45)

- **PASS 16件**: T01, T04, T05, T06, T09, T14, T15, T17, T22, T26, T29, T32, T34, T39, T41, T45
- **PARTIAL 7件**: T03 (DLL欠落診断: PATH強化により条件付き), T07 (4並列未実施), T08 (UI応答部分未検証), T10 (50件・取消未検証), T13 (削除/rollback未検証), T18 (添付hash: 添付未実装), T27 (migration後索引検査の一部)
- **NOT_RUN 22件**: T02 (旧版fixture不在), T11, T12, T25 (10万/100万件 性能), T16 (税丸め: 承認保留), T19 (プロセス強制終了), T20 (容量不足), T21 (破損), T23 (別Windowsユーザー), T24 (暗号化: Q12未承認), T28 (クリーンWindows配布), T30, T31 (2プロセス), T33, T35, T36〜T38 (Windows対話UI), T40, T42, T43, T44

## 未決事項・ブロッカー (docs/19)

1. **mod_spatialite 4.3.0.1 ライセンス未承認** — SpatiaLite 4.3.0a (2016年相当, MPL/GPL/LGPL デュアル + PROJ/GEOS 同梱)。docs/20 ライセンス台帳への承認登録が必須。新バージョン (5.x) がビルドできれば差替え推奨
2. **Q01〜Q05 未確定** — 基幹スキーマ・ID体系・税/受注残/配賦定義・地図契約・権限/性能値。現実装は架空 fixture + mock adapter (モック成功 ≠ 本番接続成功)
3. **DB-T16 税丸め** — 承認規則未確定のため受入保留
4. **Q12 ローカル管理者/暗号化** — 未承認、DB-T24 未実施
5. **Windows 対話セション試験未実行** — DB-T36/37/38 (UI応答/DPI/MD3切替), ST 全件。対話セッションまたは CI Windows runner が必要

## 既知の制限

- 35画面中 MainWindow (Mapsui 地図) のみ。画面 S01〜S35 の本実装は未着手
- 配賦: `allocation_ratio` 未設定時は棟数均等按分 (DB-T39 準拠)。奇数円の端数処理は Phase1 暫定
- GeoJSON は出力のみ実装 (O26 入力側未実装)
- 二重起動防止は名前付き Mutex 実装済みだが 2 プロセス検証 (DB-T31) 未実施
- 添付ファイル機能 (DB-T35/T44) は未実装
- 図形シードデータ (デモ用建物データ) 未投入

## レビュー観点 (docs/18 への対応)

- DB原子性: `src/BuildingGIS.Infrastructure/Persistence/WriteQueue.cs` (単一コンシューマ, BEGIN IMMEDIATE, 監査も同一TX)
- 金額: `long` 円INTEGER、REAL不使用 (Repositories2.cs 集計, DB-T15)
- 空間索引: `Migrations.cs` R*Tree トリガ + SpatialRepository (DB-T13/T29/T45)
- 権限: `ServiceBase.cs` scope 必須 + BranchFilter (DB-T34)
- 外部通信: mock adapter のみ、既定無効 (DB-T40 未実施)
- 注入: 全クエリパラメータ化、検索文字列は値扱い (DB-T22)
- MVVM: CommunityToolkit.Mvvm, UIスレッド非ブロック (async サービス層)
