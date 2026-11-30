# Devin 実装・テスト指示
AGENTS.mdとREADMEを読み、Phase1から開始。最初のPRはP1-00/P1-01、WPFのWindowsビルド、MD3テーマ、SQLite/SpatiaLiteネイティブ配布PoCとCIを確認する。機能ごとに仕様ID→受入例→失敗テスト→実装→成功テスト→文書を更新。未確定APIはfixtureとinterfaceで分離し、本番接続を作らない。実装範囲をPRに列挙し機能トレーサビリティの状態を証跡に基づき更新。Windows実行不可なら明示し、対話型runnerでUIテストを実施する手順を添付。Phaseを跨がずレビューを受ける。
PR報告: base/head SHA、機能ID、実装内容、変更ファイル、実行コマンドと結果、未実行、既知課題、画面証跡、migration/rollback、ライセンス。Claude Codeにレビュー依頼し、指摘単位で修正と再テストを行う。

確定条件：SQLite正式採用、案Aスタンドアロン、C#/WPF/MD3。HTTP APIサーバー・中央DB不要。追加設計21〜25を必読。Windows x64実ファイル・ネイティブ拡張・UI試験をリリース必須とする。
