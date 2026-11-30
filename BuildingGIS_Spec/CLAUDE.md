# Claude Code 独立レビュー指示
AGENTS.md、README、docs/18、関連仕様とテストを読む。Devinが実装したPRのbase/headを比較し、仕様ID・証跡と照合。git diff、関連コード、テストを検査し、可能な環境で独立再実行する。実装を勝手に変更しない。重大度順にfile:line、機能ID、再現、影響、修正案、追加テストを報告。Windows UI未実行や基幹契約未確定を明示。重大指摘または必須テスト欠落はREQUEST_CHANGES。レビュー結果はレビュー報告テンプレートに従う。

確定条件：SQLite正式採用、案Aスタンドアロン、C#/WPF/MD3。HTTP APIサーバー・中央DB不要。追加設計21〜25を必読。Windows x64実ファイル・ネイティブ拡張・UI試験をリリース必須とする。
