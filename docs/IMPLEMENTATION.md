# DevDX v0.3.0 — 実装範囲 / Implementation scope

設計基準は DevDX 基本設計 v1.0 です。v0.3.0 は、Auto-Loop、指摘管理、最終レビュー、標準ソース ZIP、復旧に、開発対象の GitHub ブランチ・PR・Actions 連携を追加するプレリリースです。GitHub 連携はプロジェクトごとに明示的に有効化します。

The baseline is DevDX Basic Design v1.0. This prerelease adds opt-in development-project GitHub branches, pull requests and Actions to Auto-Loop, findings, final review, standard source packages and recovery.

## 構成 / Components

| 構成 | 責務 / Responsibility |
|---|---|
| `DevDX.Desktop` | 日英・テーマ切替、設定、実行・停止・復旧、品質と履歴 / bilingual settings, execution, recovery, quality/history |
| `JobStore` / `RunState` | SQLite のジョブ・状態・チェックポイント / persisted jobs, state and checkpoints |
| `Engine` | 開発→候補固定→テスト→独立レビュー→最終レビュー、反復・復旧 / candidate-bound loop and recovery |
| `FindingTracker` | 指摘 ID、状態遷移、証跡、解決の独立確認 / IDs, lifecycle, evidence and independently verified fixes |
| `CliAgents` / `ProcessRunner` | 公式 CLI、厳格 JSON、認証・利用枠・タイムアウト・停止 / provider transport, validation and bounded subprocess control |
| `SourceArchive` / `SourcePackage` / `WorkspaceIntegrity` | ソース保護、標準梱包形式、再取込検証 / source protection, standard packaging and verified import |
| `GitHubProjects` / `GitHubOptions` | 開発対象の GitHub ソース・専用ブランチ・PR・同一コミット CI / project GitHub source, candidate branches/PRs and same-commit CI |
| `scripts/package.py` / `release.py` | DevDX 本体の配布物作成と GitHub 公開 / DevDX distribution and repository release |

## 開発対象 GitHub・Actions / Development-project GitHub and Actions

### 設定と認証 / Configuration and authentication

`JobConfig.GitHub` を指定したジョブだけが GitHub へ接続します。設定は `Repository`（owner/repository）、`BaseBranch`、`Workflow`（.github/workflows/ 内のパス）、必須ジョブ名の配列、公式 `gh` の絶対パス、`Event`（push / workflow_dispatch）、確認間隔と CI 待機上限です。画面の有効化操作で、そのリポジトリへの候補送信・専用ブランチ・PR 作成・CI 起動を承認します。資格情報や任意 API URL は設定に保存しません。

Only jobs with `JobConfig.GitHub` connect to GitHub. Options specify repository, base branch, workflow path, exact required job names, the absolute official gh executable, push/workflow_dispatch event, polling interval and CI wait timeout. Enabling the UI setting authorizes candidate uploads, dedicated branches/PRs and CI in that repository. Credentials and arbitrary API URLs are not stored in job configuration.

GitHub の通信は公式 `gh api` を使い、引数配列と標準入力 JSON を使用します。シェル文字列を実行しません。認証は `gh auth login` など公式の経路で事前に行います。AI・テストへ GitHub 認証トークンを渡しません。gh 自体の認証権限と、Actions ワークフロー内で使われる資格情報・権限は別のものです。

The transport uses official `gh api` with argument arrays and JSON stdin, not shell commands. Sign in through official procedures such as `gh auth login` beforehand. GitHub tokens are not passed to AI/test subprocesses. gh authentication and workflow-runner credentials/permissions are separate concerns.

### 基準版と候補固定 / Baseline and frozen candidates

開発 AI を呼び出す前に、リポジトリ・ワークフロー・基準ソースを読み取りで確認します。最初の候補では、指定された基準ブランチの Git tree と取り込んだソースの全パス・内容・モードを照合します。一部だけを一致させて残りを上書きする動作はありません。通常ファイルの Git blob が対象で、symlink、submodule、Git LFS を使うソースは対応対象外です。Windows 上の取込は Unix の実行属性を保持できないため、実行属性付き基準ファイルはモード照合で停止します。空リポジトリの作成・初期化機能はありません。基準コミットと信頼済みの CI を用意してから登録します。

A read-only repository/workflow/baseline preflight runs before developer AI. The imported baseline must match every path, content and mode in the selected base Git tree. A partial match cannot authorize overwriting other files. Only ordinary Git blobs are supported; symlinks, submodules and Git LFS are outside this release. Windows import cannot retain Unix executable bits, so executable base files fail mode matching. Repository creation/bootstrap is not implemented: prepare a base commit and trusted CI before registration.

開発後の候補は固定コミットとして記録し、候補ごとに `devdx/<job-id>/a<attempt>/i<iteration>` の新しいブランチと PR を作成します。基準ブランチや過去候補の ref を書き換えません。修正ループでは新しい候補を作り、各候補のコミット・ブランチ・PR・CI を保存します。元のファイル・ライセンス・テスト・CI の保護は引き続き適用します。

Each developed candidate is recorded as a fixed commit and receives a new `devdx/<job-id>/a<attempt>/i<iteration>` branch and PR. Base and previous-candidate refs are not rewritten. Repair creates a new candidate with its own saved commit, branch, PR and CI evidence; existing source/license/test/workflow protection remains active.

ZIP の梱包情報とレビュー指示には GitHub の候補コミットを対応付けます。候補ソースのハッシュと Git tree の一致を確認し、テスト・独立レビュー・最終レビュー・CI が同じ候補に対応することを合格条件にします。ZIP の自己ハッシュは Git コミットとは別に検証します。

Package context and review instructions identify the GitHub candidate commit. Source hashes and the Git tree are checked, binding local tests, independent/final reviews and CI to the same candidate. The whole-ZIP hash is verified separately from its Git commit.

接続先は GitHub.com に固定します。候補は最大 5,000 ファイル、1 ファイル 16,000,000 バイトまでです。PR・run・job の一覧は各 1,000 件まで取得し、上限超過や省略された tree は停止します。過去の候補ブランチ・PR の自動削除・クローズはありません。

The endpoint is fixed to GitHub.com. Candidates support at most 5,000 files and 16,000,000 bytes per file. PR/run/job listings are bounded to 1,000 items each; exceeded limits and truncated trees stop processing. Earlier candidate branches/PRs are not automatically deleted or closed.

### CI の選択と判定 / CI selection and evaluation

`push` は専用ブランチを対象としたワークフローが必要です。`workflow_dispatch` はそのイベントに対応する既存のワークフローで使います。`pull_request` はマージ用コミットをテストする場合があるため、この版の品質ゲートのイベントには選べません。PR は人間による確認と後のマージのために作成します。

Push mode requires a workflow targeting the dedicated branches. Workflow-dispatch mode requires an existing workflow supporting that event. Pull-request workflows can test synthetic merge commits, so `pull_request` is not a selectable gate event in this release. PRs support human review and subsequent merging.

CI は、対象リポジトリ、候補の head SHA、専用ブランチ、ワークフロー ID・パス、イベント、run の試行番号を照合します。必須ジョブは matrix 展開後の名前を完全一致で指定します。指定ジョブの未検出・重複・skip・neutral・cancelled・未完了を通常成功にしません。ページをまたぐ結果を取得し、時間上限と停止要求に従います。CI 不合格のジョブ・ステップ情報は修正フィードバックに含めますが、生ログの取得・別 AI への転送は行いません。

CI is matched by repository, candidate head SHA, branch, workflow ID/path, event and run attempt. Required jobs use exact expanded matrix names. Missing, duplicate, skipped, neutral, cancelled or unfinished required jobs cannot pass. Result pagination, deadlines and cancellation are bounded. Failed job/step information enters repair feedback; raw CI logs are not downloaded or forwarded to another AI.

この照合は GitHub run の head SHA と候補を対応付けるものです。ワークフロー内で別 ref を checkout したり別のソースを取得したりする処理まで、API の head SHA だけで証明することはできません。登録する信頼済み CI は `github.sha` の checkout を実際にビルド・テストしてください。[設定例](./GITHUB_SETUP.md) に明示的な checkout を含めています。

The gate binds GitHub run head SHA to the candidate. API metadata cannot prove a workflow did not explicitly check out another ref or fetch unrelated source. The configured trusted CI must actually build/test its `github.sha` checkout; the [setup example](./GITHUB_SETUP.md) pins checkout explicitly.

### 外部処理と復旧 / External operations and recovery

ブランチ・PR・dispatch の処理状態と識別子をチェックポイントへ保存し、再開時にリモートの結果と照合します。候補ブランチが別コミットを指すなど、不一致の外部状態を上書きして修復しません。送信結果が不明な `workflow_dispatch` は、対応する run を探してから扱い、確認できないまま二重送信しません。ネットワーク断や認証・利用制限・待機時間超過で停止しても、古い成功結果を現在の候補の合格に使いません。

Branch/PR/dispatch states and identifiers are persisted and reconciled on resume. Conflicting remote state, such as a candidate branch pointing elsewhere, is not overwritten. An uncertain workflow dispatch is reconciled with matching runs and is never blindly resent. Connectivity, authentication, rate-limit and wait-timeout pauses do not allow stale success to certify the current candidate.

`APPROVAL_REQUIRED` は、設定された GitHub ゲートを含めて合格した候補の承認待ちです。PR の自動マージ、開発対象の正式リリース公開、デプロイはありません。マージ後に SHA が変わる場合は、その結果から新しいジョブを作成して検証してください。

`APPROVAL_REQUIRED` means the candidate has passed its configured gates, including GitHub where enabled, and awaits human assessment. Automatic PR merging, development-project release publication and deployment are not implemented. If merging changes the SHA, create a new job from the resulting source and validate it.

## 指摘の状態と合格ゲート / Findings and quality gates

指摘には `F000001` 形式の ID を割り当て、重要度・件名・パス・根拠・状態、初回／最終候補の ZIP ハッシュ、ループ番号、未解決の継続回数を保存します。状態は `OPEN`（未解決）、`FIX_CLAIMED`（修正工程完了・検証待ち）、`VERIFIED_FIXED`（独立レビューで解決確認）です。

Findings store an `F000001`-style ID, severity, title, path, evidence, state, first/last candidate ZIP hashes, iteration numbers and unresolved counts. States are `OPEN`, `FIX_CLAIMED` and `VERIFIED_FIXED`.

- 開発 AI の終了だけでは解決にしません。独立レビューが ID と根拠を指定して修正を確認します。
- 前回の指摘を今回の配列から省略しても未解決のままです。未知・重複・矛盾する ID、根拠不足、不完全レビューからの解決宣言は拒否します。
- 重要度を下げて阻害条件を回避する応答を拒否します。人間による例外承認・リスク受容の編集機能はありません。
- 同じ候補・工程の同一レビューの再適用は二重計上しません。最終レビューは先行する独立レビューと同じ候補に対応します。
- 最終レビューは過去の P0〜P2 の解決も ID と根拠で再確認します。新しい重要指摘は修正ループに戻します。

Developer completion is not verification. Reviewers must explicitly identify resolved IDs with evidence; omission leaves issues unresolved. Unknown/duplicate/conflicting IDs, missing evidence, incomplete-review resolutions and severity downgrades are rejected. Identical review replay is idempotent; final review must follow an independent review of the same candidate and re-confirm every historical P0–P2 fix. No human risk-waiver editor is implemented.

v0.2.1 以降は、履歴を順に再構成し、指摘一覧の重要度・状態・候補・回数と一致することを確認します。レビュー履歴には対応する候補・工程の受領記録が必要です。不整合な保存データを正常な合格根拠として採用しません。有効な v0.2.0 の修正申告・基準版再試行の履歴形式は保持します。

Since v0.2.1, DevDX reconstructs transitions to check summary severity, state, provenance and counts; review transitions require matching candidate/stage receipts. Inconsistent persisted summaries cannot serve as passing evidence. Valid v0.2.0 repair-claim and baseline-retry histories remain compatible.

通常の合格条件は、ローカルテスト成功、元の候補ファイルがテストで書き換わっていないこと、独立レビュー完了、未解決 P0〜P2 なし、別セッションの最終レビューと過去の重要指摘の解決再確認、ZIP・証跡の整合性です。P3 は残る場合があります。未実行・中断・解析失敗は合格になりません。

Approval requires successful local tests, unchanged original candidate files after testing, complete independent review, no unresolved P0–P2, a fresh final review with prior blocker resolution confirmations, and consistent artifacts/evidence. P3 may remain. Unexecuted, interrupted or invalid results do not pass.

最大ループは 1〜20（既定 10）。同じ重要指摘または阻害証跡が改善しない場合の停止上限は 2〜10（既定 3）です。同一候補の通常・最終レビューや復旧での再適用は別ループに数えません。判定工程の復旧でも同じ候補の停滞回数を二重計上しません。指摘・フィードバックの容量上限も設けます。

The loop limit is 1–20 (default 10). Stagnation stops at 2–10 unresolved/repeated blocker iterations (default 3). Normal/final review of one candidate and replay after recovery are not extra iterations. Replaying a decision after interruption does not increment stagnation twice for the same candidate. Finding and feedback size limits also apply.

`APPROVAL_REQUIRED` は人間が評価する承認待ち候補です。AI レビューの網羅性や無欠陥の保証ではなく、この版にはアプリからの公開・デプロイ機能はありません。

`APPROVAL_REQUIRED` is a candidate for human assessment, not exhaustive coverage or a defect-free guarantee. In-app publication/deployment is not implemented.

## 永続化・復旧 / Persistence and recovery

Windows 保存先は `%LOCALAPPDATA%\SalesSystem\DevDX` です。旧版の jobs・events・チェックポイントと成果物を保持し、DB user_version を 3 に更新します。より新しいスキーマは拒否します。旧版の履歴を削除する必要はありません。既存の承認待ち結果を更新だけで再認定しません。

Windows data remains in `%LOCALAPPDATA%\SalesSystem\DevDX`. Existing jobs/events/checkpoints/artifacts are retained; DB user_version is updated to 3. Newer schemas are rejected. Upgrading does not re-certify previously approved candidates.

チェックポイントには設定・基準ソースのハッシュ、試行・ループ・工程、入力候補、凍結候補、完了済みテスト・レビュー、指摘台帳、前回の修正材料・停滞判定を保存します。試行番号、次工程、結果、ジョブ状態、イベントを SQLite のトランザクションで記録します。CLI 呼出し前に `InFlight` を記録し、結果を確定するまで成功にしません。

Checkpoints store configuration/baseline hashes, attempt/iteration/phase, input/frozen candidates, completed tests/reviews, finding ledger, feedback and stagnation state. Attempt/stage/result/job status/event changes are transactional in SQLite. `InFlight` is recorded before external calls; an uncommitted call is never counted as success.

| 操作 / Action | 動作 / Behavior |
|---|---|
| 起動・履歴更新 / startup or refresh | 実行ロックが空いている場合だけ中断ジョブを復旧待ちにする。AI・テストを起動しない / marks interrupted jobs only if no runner holds the store lease; never launches AI/tests |
| 中断地点から再開 / resume checkpoint | 同じ試行・ループで設定、基準 ZIP、入力候補、凍結候補を再検証。完了済み結果を保持して次工程へ / revalidates and continues the same attempt/iteration with committed results |
| 結果未確定の工程 / interrupted operation | 部分作業を採用せず新しい作業領域で同じ工程を再実行 / reruns the stage in a fresh workspace, discarding partial work |
| 基準版から再試行 / restart baseline | 保存済み基準ソースから新しい試行を開始。指摘履歴は保持し、過去の修正確認は無効化して再確認 / starts a new attempt from the saved baseline, retaining findings/history but invalidating prior fix verification |
| 旧 v0.1 ジョブ / legacy job | チェックポイントがないので途中再開不可。基準版からの再試行が可能 / no checkpoint resume; baseline retry remains available |

再開は明示操作です。未確定な外部処理の二重実行が絶対に起きない保証はありません。再実行されるテストや AI の対象は専用環境に限定してください。停止・異常終了時の切り離された子プロセスまで必ず回収する OS 隔離はありません。

Resume is explicit. Exactly-once execution of an uncertain external operation is not guaranteed; use dedicated execution environments. Detached child processes are not guaranteed to be terminated after cancellation/crash.

再開時は次工程に必要な実行ファイルと認証を確認します。`LOCAL_VERIFY` はテストとレビュー、`GITHUB_CI` / `REVIEW` / `FINAL_REVIEW` はレビューを確認します。`DECIDE` / `GITHUB_FINAL_VERIFY` / `COMPLETE` の継続では AI・テスト CLI を呼びませんが、GitHub 連携を有効にしたジョブは外部状態の照合に gh を使用します。修正工程へ戻る時点で開発・レビュー・テストの事前確認を行います。新規実行・基準版からの再試行は従来どおり AI・テスト CLI を確認します。

Resume probes remaining dependencies: test/reviewer at `LOCAL_VERIFY`, reviewer at `GITHUB_CI` / `REVIEW` / `FINAL_REVIEW`, and no AI/test CLI at `DECIDE` / `GITHUB_FINAL_VERIFY` / `COMPLETE`. GitHub-enabled jobs still use gh to reconcile remote state. Re-entering development performs the complete developer/reviewer/test preflight. New runs and baseline restarts retain the AI/test preflight.

同じ保存領域では `runner.lock`、ジョブごとに `run.lock` を使います。別アプリ画面で動いているジョブを起動時の復旧処理で変更しません。別保存領域間の排他はありません。元の入力欄や元ソースを変更しても保存済みジョブは変わらないため、設定変更には新規ジョブを作成します。

Store-wide `runner.lock` and per-job `run.lock` protect execution. Startup recovery leaves live jobs in other app instances untouched. Different stores are outside this lock. Form/original-source edits do not change saved jobs; create a new job to change settings.

## 完全ソース ZIP / Complete source ZIP

実行時候補は `DevDX.CompleteSource/v1` 形式です。既存のソースを保持し、予約領域 `.devdx-package/` に次の 5 ファイルを収録します。

Runtime candidates use `DevDX.CompleteSource/v1`, preserving source payload and adding five generated files under `.devdx-package/`.

| ファイル / File | 内容 / Content |
|---|---|
| `README.txt` | 梱包・再取込の説明 / envelope and import guide |
| `SOURCE_MANIFEST.sha256` | ソース本体の相対パスと SHA-256 / payload hashes |
| `SOURCE_TREE.txt` | 同じソースのファイル一覧 / matching file list |
| `SOURCE_MODES.txt` | 正規化したファイルモード / normalized file modes |
| `package.json` | 形式版、ジョブ、試行、ループ、候補版、ソースのハッシュ、必須ファイル条件、任意の GitHub コミット / format, job, attempt, iteration, version, source digest, required-file contract, optional GitHub commit |

ソースのハッシュは UTF-8・LF のマニフェストから計算し、ZIP 全体の SHA-256 と区別します。ZIP 外部の `.sha256` と `.manifest.sha256` も保存します。これらは改変・破損の検知情報であり、電子署名ではありません。

The source digest hashes the exact UTF-8/LF manifest bytes, separately from the whole-ZIP SHA-256. External `.sha256` and `.manifest.sha256` sidecars are also written. These are integrity checks, not signatures.

**標準テンプレート**はソースに梱包情報を付加します。**OSS テンプレート**は `README.md`・`LICENSE`・`VERSION`・`CHANGELOG.md` を必須とします。どちらも追加の必須相対パスを設定でき、統合後 100 パスまでです。足りないファイルは梱包を停止し、ライセンスを推測して生成したり既存文書を上書きしたりしません。

The **standard** template adds metadata with no mandatory payload paths. The **OSS** template requires `README.md`, `LICENSE`, `VERSION` and `CHANGELOG.md`. Both accept additional required relative paths, with up to 100 combined paths. Missing files block packaging; DevDX does not invent licenses or overwrite existing documents.

標準 ZIP、展開済み標準 ZIP フォルダ、通常のフォルダ／ZIP を取り込めます。標準梱包はメタデータ・全ファイル・モードを照合してから、ソース本体だけを開発・テスト・レビューに展開します。標準 ZIP を外部で編集した場合、古いマニフェストとの不一致を拒否します。明示的に古い梱包情報を外して通常ソースとして取り込むか、未変更の標準 ZIP を取り込んでから開発してください。

Import accepts standard ZIPs, extracted standard-package folders and plain source folders/ZIPs. Standard packages are checked against metadata, all files and modes before source-only extraction. Externally edited extracted packages fail stale-manifest validation; explicitly remove obsolete metadata for a plain-source import, or import the unchanged package before development.

予約領域 `.devdx-package` と同名の利用者データを上書きしません。ZIP の順序・時刻は固定し、格納形式を標準化します。Unix の実行属性を保持し、権限を 644／755 に正規化します。Windows 上の編集を経た Unix 実行属性や、任意プロジェクトのビルド結果の再現性は保証しません。

User data cannot be overwritten in the reserved namespace. ZIP ordering/timestamps and storage are standardized; Unix executable bits are preserved with normalized 644/755 modes. Windows editing cannot guarantee Unix permission fidelity, and arbitrary project builds are not claimed reproducible.

## ソース取込・保護 / Source import and protection

`bin`・`obj`・`dist` の通常ソースを保持します。`.git`・`node_modules`・`.venv`・`__pycache__`・`.vs` は除外します。.NET プロジェクトと両方の NuGet restore マーカーがある場合だけ、認識できる標準生成物を除外します。独自のビルド配置は推測しません。

Generic `bin`/`obj`/`dist` source is retained. `.git`, `node_modules`, `.venv`, `__pycache__` and `.vs` are excluded. Recognized standard .NET output exclusions require a project and both NuGet restore markers; custom layouts are not inferred.

`.env.example`・`.env.sample`・`.env.template` は許可します。実 `.env` や代表的な鍵・認証ファイル名は拒否しますが、内容スキャンではありません。危険パス、リンク、特殊エントリ、重複、大小文字衝突、ファイル／ディレクトリ競合、展開長・CRC 不一致を拒否します。

Environment templates are allowed; real `.env` variants and common credential/key names are rejected. This is not secret-content scanning. Unsafe paths, links, special/duplicate entries, case collisions, file/directory conflicts, expanded-length and CRC mismatches are rejected.

Unix のソース読込では非ブロッキング・リンク非追跡でファイルを開き、seek できない入力を拒否します。FIFO を通常ファイルとして開いて書込側を無期限に待つことを防ぎます。実 FIFO の回帰テストは Linux で確認し、macOS 用分岐の実行は未確認です。

Unix source reads use nonblocking/no-follow opens and reject non-seekable input, avoiding indefinite waits on FIFO writers. Real FIFO regression tests were exercised on Linux; the macOS branch has not been run.

既存の `test`／`tests`／末尾 `.Tests` の領域、`.github`、ルートの `AGENTS.md`・`LICENSE` を保護します。既存テスト領域への新規ファイル追加も検出します。新規プロジェクトで最初のテストを作ることはできますが、独自のテスト配置や外部設定をすべて検出する機能ではありません。

Existing `test`/`tests`/`*.Tests` roots, `.github`, root `AGENTS.md` and `LICENSE` are protected, including new-file injection into existing test roots. New projects can create initial tests; unconventional paths/configuration are not comprehensively covered.

開発後は、保護対象の内容と正規化した Unix 実行属性（100644 / 100755）を基準版・前候補の両方と照合します。前候補で初めて作られたテストも、後のループでは保護対象です。Windows 上の梱包は Unix 実行属性を保持できないため 644 に正規化する既存仕様です。

After development, protected content and canonical Unix executable modes (100644 / 100755) are checked against both baseline and previous candidate. Tests first created in an earlier candidate are protected on later iterations. Windows packaging retains the existing 644 normalization because it cannot preserve Unix executable metadata.

`WorkspaceIntegrity` は工程前後で、元の各ファイルの SHA-256 と権限属性、元の各ディレクトリと作業ルートの権限を比較します。Unix は所有者・グループ・その他の read/write/execute と setuid／setgid／sticky ビット（0xFFF）、Windows は ReadOnly 属性です。テストは追加の出力・キャッシュを許容しますが、元ファイルの変更・削除・リンクへの差し替えを拒否します。独立レビュー・最終レビューでは、空フォルダや除外対象キャッシュを含め、ファイル・フォルダ構成の追加も拒否します。

`WorkspaceIntegrity` compares original file hashes/permission attributes and original directory/root permissions before/after each stage: all owner/group/other read/write/execute plus setuid/setgid/sticky bits (0xFFF) on Unix, and ReadOnly on Windows. Tests may add outputs/caches but cannot alter/delete/replace original files with links. Independent/final reviews additionally require identical file/directory inventories, including empty folders and normally excluded caches.

これは処理前後のスナップショット照合です。途中の変更を検査前に元へ戻した場合の検出や、完全な OS 隔離を提供するものではありません。

This is a before/after snapshot comparison; it cannot detect transient changes reverted before checking or provide full OS isolation.

## CLI・プロセス / CLI and subprocesses

開発 CLI には UTF-8 の stream-json ユーザーイベントを標準入力で送り、Codex にも標準入力で指示します。シェル展開を使いません。各実行ファイルは AI 呼び出し前に確認します。JSON の重複・未知キー、型・重要度・件数・長さ違反を拒否します。

The developer receives a UTF-8 stream-json user event on stdin; Codex prompts also use stdin. There is no shell interpolation. Executables are validated before AI calls. JSON rejects duplicate/unknown keys, wrong types/severities and excessive counts/lengths.

ログイン状態確認の応答でも利用枠・レート制限を `PAUSED_QUOTA` として保持し、`PAUSED_AUTH` と区別します。再開時に完了済み工程のプロバイダーへ不要な認証確認をしません。

Login probes retain quota/rate-limit failures as `PAUSED_QUOTA`, separately from `PAUSED_AUTH`. Resume does not unnecessarily authenticate providers whose stages have already completed.

停止・タイムアウト・出力超過ではプロセスツリーの終了を試み、子孫が保持するパイプの終了も時間制限します。生ログは保存・別 AI 転送せず、テスト証跡は終了コードです。独立した Runner サービスはありません。

Cancellation, timeouts and output limits attempt process-tree termination; inherited-pipe cleanup is bounded. Raw logs are not saved/forwarded and test evidence records the exit code. There is no independent runner service.

## 本体配布・公開 / DevDX distribution and publication

`package.py` は実行時候補とは別の本体配布経路です。Git blob とモードから正確なソースを読み、固定 ZIP メタデータと `ZIP_STORED` で同一コミットのソース ZIP を作ります。Windows／Linux の生成物を CI で比較します。Git なし再梱包は同梱メタデータとソースが一致する場合に限ります。Windows バイナリの再現可能ビルドを保証しません。

`package.py` is a separate DevDX distribution path. Exact Git blobs/modes, fixed metadata and `ZIP_STORED` reproduce source archives for the same commit; CI compares Windows/Linux outputs. Git-free repackaging requires matching embedded metadata/source. Reproducible Windows binaries are not claimed.

配布ツールは Python 3.11 以上を使用します。両 OS の CI 成功後、Git blob、必要ファイル、main／タグを照合し、ドラフトへ登録したファイル名・状態・サイズ・SHA-256 を確認して公開します。整合する途中ドラフトは不足ファイルのみ再送します。既存タグ・配布物を上書きしません。

Distribution tools require Python 3.11+. After both CI jobs pass, scripts verify Git blobs, required files, main/tag and draft asset names/state/size/SHA-256 before publication. Compatible partial drafts upload missing assets only. Existing tags/assets are not overwritten.

`verify_release.py` は、ソース ZIP の各エントリを通常ファイルに限定し、Git と同じファイル型・モードを要求します。Windows ZIP も危険パス、リンク、重複、大小文字衝突、ファイル／ディレクトリ競合を拒否します。同梱のライセンス、README、コントリビューションガイド、CHANGELOG、docs の内容を対象コミットと比較します。バイナリ実行コードそのものを Git blob と比較するものではありません。

`verify_release.py` requires ordinary source entries with exact Git file types/modes. Windows ZIPs reject unsafe paths, links, duplicates, case collisions and file/directory conflicts. Bundled license, README, contribution guides, CHANGELOG and docs are compared with the target commit. Executable binary bytes are not compared with source Git blobs.

## 今後の範囲・未確認事項 / Deferred and unverified behavior

Google Drive API／MCP、キュー・予算管理、TestDX 実機検証、FTPDX／SSHDX、RemoDX／CRM の DX Connect は後続版です。開発対象の GitHub 連携と、DevDX 本体の配布 CI はそれぞれ別の経路です。

Google Drive API/MCP, queues/budgets, TestDX real-machine testing, FTPDX/SSHDX and RemoDX/CRM DX Connect remain deferred. Development-project GitHub integration and DevDX distribution CI are separate paths.

認証済み有料 AI の実接続、Windows 実機の画面操作は別途確認が必要です。テストコマンドの終了コードだけでは、件数・スキップ・網羅性を独立判定できません。利用者が不合格時に非ゼロで終了する信頼済みコマンドを設定してください。プロンプトや作業ディレクトリは完全な OS 隔離になりません。

Live paid-provider calls and physical Windows GUI interaction need separate validation. Exit codes cannot establish test counts, skips or coverage; configure a trusted command that returns nonzero on failure. Prompts and working directories do not provide OS isolation.
