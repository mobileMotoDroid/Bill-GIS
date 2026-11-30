# 開発計画・CI/CD
Phase1 GIS基盤/基幹読取/MD3; Phase2 業務分析; Phase3 外部市場防災; Phase4 物流施工; Phase5 CAD/BIM/3D; Phase6 AI/経営。機能ごとの所属は02。各Phase開始時にデータ契約・ライセンス・受入例・画面を確定。小さい縦断スライスでPR。
Phase1順序: P1-00 接続契約とPoC、P1-01 solution/CI/MD3 shell、P1-02 DB/seed/認可、P1-03 sync/住所確定、P1-04 地図検索/一覧詳細、P1-05 基幹サマリ/集計、P1-06 CSV/監査/運用、P1-07 Windows総合/受入。
CI Windows runnerで restore --locked-mode（lock生成後）、build -c Release --no-restore、dotnet test -c Release --no-build --logger trx、format --verify-no-changes。DB結合はWindows x64の実SQLite/SpatiaLite、各テスト一時ディレクトリ。Docker不要。WPF UIAはログオン済みWindows対話セッション（Linux headless不可）。Devin環境がLinuxなら移植可能な共通ロジックのテストのみ、Windows runnerへ移管し未実行明示。PRで依存・秘密・ライセンス・内部サービス契約差分チェック、成果物署名は承認済み環境。リリースはClaudeレビューと人間承認後。
