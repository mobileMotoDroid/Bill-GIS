# SQLite実装詳細・データ契約
## 初期化順序
1. ローカル絶対パスを正規化し、共有ドライブ・再解析ポイントによる逃避を拒否。空き容量・ACL確認、DB単位Mutex取得。
2. SQLite providerとSpatiaLiteのx64バイナリ、依存DLLを固定しハッシュ・バージョン・ライセンスを検証。拡張ロードは専用ConnectionFactory内だけ許可し終了後無効化。EF Coreと直接SQLで同一providerを使用。
3. 新規DBは空間メタデータを初期化、既存DBはschema version・空間メタデータ検査。移行前バックアップ。migration履歴は一意で再実行安全。
4. WAL、foreign_keys、busy_timeout、synchronousを確認。書込キュー開始、読み取り専用セッション作成。失敗時は復旧案内のみ。
## DDLの最小例（実装時にmigrationとして検証）
```sql
CREATE TABLE buildings (
 id TEXT PRIMARY KEY NOT NULL, name TEXT NOT NULL,
 address_raw TEXT, address_normalized TEXT,
 source_system TEXT NOT NULL, source_id TEXT NOT NULL,
 row_version INTEGER NOT NULL DEFAULT 0 CHECK(row_version >= 0),
 updated_at TEXT NOT NULL, UNIQUE(source_system, source_id)
);
SELECT AddGeometryColumn('buildings','location',4326,'POINT','XY');
SELECT CreateSpatialIndex('buildings','location');
CREATE TABLE projects (
 id TEXT PRIMARY KEY NOT NULL, branch_id TEXT NOT NULL,
 code TEXT NOT NULL, name TEXT NOT NULL, status TEXT NOT NULL,
 source_system TEXT NOT NULL, source_id TEXT NOT NULL,
 UNIQUE(source_system,source_id)
);
CREATE TABLE project_buildings (
 project_id TEXT NOT NULL REFERENCES projects(id) ON DELETE RESTRICT,
 building_id TEXT NOT NULL REFERENCES buildings(id) ON DELETE RESTRICT,
 PRIMARY KEY(project_id,building_id)
);
CREATE TABLE sales_records (
 id TEXT PRIMARY KEY NOT NULL, project_id TEXT NOT NULL REFERENCES projects(id),
 accounting_date TEXT NOT NULL, amount_yen INTEGER NOT NULL CHECK(typeof(amount_yen)='integer'),
 cost_yen INTEGER CHECK(cost_yen IS NULL OR typeof(cost_yen)='integer'),
 source_system TEXT NOT NULL, source_id TEXT NOT NULL, UNIQUE(source_system,source_id)
);
CREATE INDEX ix_sales_project_date ON sales_records(project_id,accounting_date);
```
例は全テーブルの完成DDLではない。SpatiaLite初期化・戻り値・トランザクション互換性をPoCで検証。全列の型、NULL、FK、unique、index、migrationは07から生成しレビュー。
## 取込ファイル契約（PoC）
UTF-8（BOM許容）、RFC4180相当CSV、ヘッダ必須、日付ISO、整数円、nullは空欄、source_systemとsource_id必須。buildings: source_id,name,address_raw,lon,lat; projects: source_id,code,name,branch_id,status; sales: source_id,project_source_id,accounting_date,amount_yen,cost_yen。関係は取込順で解決、未解決FKは隔離。実基幹の列名・値・削除仕様は承認後にadapterを追加。
同一ハッシュとidempotency keyの再投入は結果再利用。異なる内容の同じキーは拒否。検証からコミットまでファイルhashと権限を再検査。重大エラーは全体rollback、行隔離を許す契約は対象・件数・金額を記録し明示承認。
## 具体例
P1はB1/B2の2棟、売上1000円・原価600円なら案件合計1000円、利益400円、率40%。棟別配賦不明なら棟ごとに1000円を計上しない。P2位置NULLは一覧に残し、地域不明集計。請求1000円、入金充当400円なら残600円（相殺なしのfixture）。金額未取得は0と区別。
## 空間検索
bboxによるR*Tree候補抽出後にST_Intersects等で正確判定。境界上は含む。4326の軸順を統一し、距離・面積は投影または測地線計算。地図3857は表示専用。妥当でない形状は隔離し自動修復時は元データと処理を記録。
