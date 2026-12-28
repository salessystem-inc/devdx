# Changelog

## 0.3.0 — GitHub project integration / 開発対象 GitHub 連携 (2026-12-28)

- プロジェクトごとに GitHub リポジトリ・基準ブランチ・ワークフロー・必須ジョブ・push / workflow_dispatch・待機上限を設定。公式 gh CLI を使い、認証トークンはジョブへ保存しません。ローカルのみのジョブも維持します。
- 基準ソースを GitHub の全ファイル・内容・モードと照合し、候補コミットを固定。候補ごとの専用ブランチ・PR と、コミットに対応する完全ソース ZIP を作成します。
- CI のリポジトリ・head SHA・ブランチ・ワークフロー・イベント・run 試行・必須ジョブを照合。未検出・skip・neutral・中断・未完了を合格にせず、失敗のジョブ・ステップ結果を修正ループへ戻します。
- ブランチ・PR・CI 操作を永続化して復旧時にリモートと照合。結果未確定の workflow_dispatch を確認せず再送しません。
- GitHub 設定と候補・PR・CI 証跡を日英 UI へ追加。日英 README、コントリビューション、実装仕様を更新します。DB はスキーマ 3 とし、既存の有効なジョブ・チェックポイントを保持します。
- GitHub 連携は既存の通常 Git blob リポジトリが対象です。LFS・submodule・symlink・空リポジトリの初期化・PR 自動マージ・開発対象の公開／デプロイは対象外です。Windows の Unix 実行属性保持の制約を明記します。

English: optional per-project official-gh configuration; full baseline and candidate-commit matching; dedicated immutable candidate branches/PRs and commit-bound ZIPs; exact repository/SHA/workflow/event/run-attempt/required-job CI gates; failed CI repair feedback; durable external-operation reconciliation without blind dispatch replay; bilingual settings/evidence and docs; schema 3 preserving valid existing jobs. Development-project merging/publication/deployment and unsupported Git object types remain outside this prerelease.

## 0.2.1 — Auto-Loop maintenance / 復旧・整合性修正 (2026-12-28)

- 指摘一覧の重要度・状態・候補・継続回数を履歴から再構成して照合し、一覧だけの重要度変更や解決化、履歴・受領記録の欠落・逆順を拒否します。有効な v0.2.0 の履歴と基準版再試行を保持します。
- 保存済み工程に必要な CLI だけを再開時に確認。完了済み開発・テストの実行ファイルがなくても、残るレビュー・判定へ進めます。修正へ戻る場合は全 CLI を再確認し、ログイン確認時の利用枠エラーは認証エラーと区別します。
- 開発後の保護対象に Unix の実行属性照合を追加。元の基準版と前候補のテスト・CI・ルート AGENTS.md / LICENSE を照合し、前ループで追加されたテストも保護します。
- Unix のソース読込を非ブロッキング・リンク非追跡で開き、FIFO により取込・ハッシュ計算が待ち続ける問題を修正。実 FIFO を使用する回帰検証を追加しました。
- テスト・レビュー前後で元のディレクトリとルートの権限も照合。元ファイルが同じでもフォルダの権限を変更した場合は拒否します。
- 配布ソース ZIP のファイル型・モードを Git と照合。Windows ZIP の危険パス・リンク・大小文字衝突を拒否し、同梱のライセンス・日英文書をコミット済みの内容と比較します。
- 上記の回帰テストと工程別 CLI 再開テストを追加。日本語メイン README、英語版、日英コントリビューションガイド、既存 CI / 公開ゲートを維持します。

English: validate finding summaries against transition history and review receipts; probe only unfinished-stage CLIs on resume, recheck all providers on repair re-entry and preserve quota classification; protect Unix executable modes in baseline/prior-candidate tests and policy files; reject Unix FIFO reads without blocking; verify original directory/root permissions; verify source ZIP types/modes and safe Windows archive paths plus exact bundled documentation. This remains a prerelease; authenticated paid-AI calls, physical Windows GUI operation and macOS runtime behavior were not verified.


## 0.2.0 — Auto-Loop / 自動反復と復旧 (2026-12-28)

- P0〜P3の指摘に永続IDを付与し、根拠・候補ハッシュ・状態・履歴を保存。開発完了やレビューからの省略では解決せず、独立レビューの明示的な解決根拠を要求します。
- 最終レビューは別セッションで実行し、過去のP0〜P2の修正も再確認。同じ候補へのレビュー再適用は二重計上せず、未解決指摘と阻害証跡の停滞を制限します。
- 完全ソースZIPを `DevDX.CompleteSource/v1` 形式で標準化。`.devdx-package/` にファイル一覧・ハッシュ・モード・候補情報を保存し、標準/OSSテンプレートと追加必須ファイルを設定可能にしました。既存ソースとライセンスは保持します。
- SQLiteのチェックポイントから同じ試行・工程を再開。完了済み結果と成果物を再検証し、未確定工程だけを新しい作業領域で再実行します。起動時の自動AI実行はありません。
- 基準版からの再試行は履歴を保持して過去の修正確認をやり直します。試行番号と初期チェックポイントの同時保存、候補ごとの停滞判定の一度だけの適用、基準ソースの同一性確認を追加しました。
- テスト・レビュー前後のソース内容に加えて権限の変化も検証。新規ジョブと品質確認の画面、重要度別件数、指摘の絞り込み・根拠・履歴、再開/基準再試行を追加しました。
- Windowsでのビルド後EXE起動に備えて生成作業パスを短縮。旧形式の候補パスも読み込めます。Windowsテスト用DBの解放と例外診断も修正しました。
- READMEを日本語メインに変更し、英語版との言語切替を追加。日英コントリビューションガイドと復旧・梱包仕様を整備し、Windows配布物にも同梱します。
- 指摘管理・標準ZIP・異常終了/再開・旧DB移行の回帰テストを追加。既存の実.NETビルド、CLI子プロセス、Windows/Ubuntu CI、配布・公開検証を維持します。

English: persistent finding IDs and explicit independent resolution; final reconfirmation of historical blockers; deterministic source packages and templates; transactional checkpoints with explicit resume; baseline retries retaining history; idempotent decision accounting; source content/permission guards; quality/history UI; Japanese-first bilingual README and contribution guides. Authenticated paid-AI operation and physical Windows GUI testing remain separate verification tasks.

## 0.1.1 — Preview maintenance (2026-12-28)

- Preserve generic source under `bin`, `obj` and `dist`; exclude only recognized .NET build outputs under detected project roots. Permit named `.env` templates while retaining credential filename checks.
- Reject conflicting archives and CRC corruption; preserve Unix executable permissions, support archive cancellation, and use unique verification directories without deleting existing user paths.
- Reject changed/deleted candidate source after tests. Broaden existing test-root guards and reject injected files in protected test directories.
- Check cancellation after external operations and before approval; prevent concurrent runs across application instances sharing a store; validate configuration without changing the DB schema.
- Send long developer prompts through stream-json stdin; use UTF-8; validate review/result JSON; preflight all executables; preserve early quota/auth errors despite broken input pipes.
- Bound process/pipe cleanup and distinguish cancellation, timeout, output overflow and inherited-pipe failure. Detached-process termination is not guaranteed.
- Show saved retry settings read-only, select the active job's artifacts, handle UI history/startup errors, and derive the window version from the assembly.
- Read distribution names from `VERSION`; package exact Git blobs with deterministic source ZIP metadata and `ZIP_STORED`; support verified unchanged ZIP-only repackaging; include license/NOTICE/READMEs in compressed Windows binary ZIPs.
- Verify source against the tested commit and compare Windows/Linux source ZIP bytes. Publish through a verified draft, verify remote assets by name/state/size/SHA-256, resume only missing draft assets, and never replace existing tags/assets.
- Expand C# engine/archive/fake-agent/native-process regressions, a real .NET build/test pipeline regression, and Python packaging/release regressions. Retain Windows/Ubuntu CI and NuGet high/critical audit gates.
- Authenticated paid-provider runs, physical GUI operation and product GitHub/Drive/TestDX/deployment integrations remain outside this preview's verified scope.

## 0.1.0 — Preview
- Local single-job Antigravity development and independent Codex review/repair loop.
- SQLite persistence, per-job lease, cancellation and baseline retry.
- Source import, candidate ZIP and SHA-256 verification, protected source checks, local test and final review gates.
- Avalonia Windows desktop, bilingual labels and theme toggle.
- Main push CI and gated prerelease packaging. Authenticated real-provider smoke and physical GUI verification remain outside CI.

- Before publication, upgraded Avalonia to 11.3.18 and SQLitePCLRaw bundle to 3.0.3 / Microsoft.Data.Sqlite 10.0.12 to address high-severity transitive dependency warnings; NuGet high/critical audit warnings now fail CI.
- Fixed Windows SQLite file handle retention by disabling connection pooling for short-lived job-store connections. Original smoke assertions and cleanup retained.
