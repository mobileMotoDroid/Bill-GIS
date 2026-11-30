# AIエージェント協業手順
DevinはREADME、AGENTS、DEVIN、01〜25、CSVを読む。P1-00のPoCと未決事項一覧を最初にPR化。実装前に機能IDごとの具体的入力・期待値・異常をテストとして確定。WPF実行が不可能ならWindows runnerへ引き渡し、未実行を報告。モック成功と本番接続成功を区別する。
Claude CodeはCLAUDEと18を読み、base/head SHAを固定してgit diffと関連コードを独立確認。テストの期待値が仕様から導かれているか、SQLite実ファイルテストか、native DLL/ACL/WAL/復元/金額/座標の負例があるか確認。コード変更や勝手なマージをせず、file:line、機能ID、再現、重大度、修正案、再試験を報告。Devinは指摘ごとに修正し再テスト、Claudeは差分再レビュー。人間が承認後にmerge。
レビュー承認条件：Blocker/Highなし、必須実行証跡あり、未決事項が対象範囲を妨げない。必須Windows試験が未実行ならREQUEST_CHANGES。APPROVE_WITH_LIMITATIONSは非必須の残課題のみ。
## Devin開始プロンプト
「AGENTS.md、DEVIN.md、docs/01〜25と機能トレーサビリティ.csvを読み、SQLiteスタンドアロンを変更せずP1-00から実装・テストしてください。Windows実行証跡を保存し、未実行を明示してください。基幹書戻し・常駐サーバーは実装禁止。PR単位でClaude Codeへ引き渡してください。」
## Claude Code開始プロンプト
「CLAUDE.md、docs/18、21〜24と対象機能仕様を読み、DevinのPRを独立レビューしてください。特にDB原子性、金額、空間索引、権限、外部通信、MD3、Windows試験を確認し、コードを変更せず重大度付き報告を出してください。」
