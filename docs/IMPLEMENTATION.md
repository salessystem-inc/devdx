# DevDX v0.1.1 implementation scope / 実装範囲

Design baseline: **DevDX Basic Design v1.0**. This maintenance release strengthens the v0.1 preview; it does not implement the complete future architecture.

設計基準はDevDX基本設計v1.0です。今回の修正版はv0.1を安定化するもので、将来構想の全機能を実装した版ではありません。

## Components / 構成

| Component | Implemented responsibility / 実装済みの責務 |
| --- | --- |
| `DevDX.Desktop` | Avalonia GUI, JP/EN labels, themes, new-job form, read-only saved retry settings, status/history, cancellation, artifacts |
| `Models.cs` / `JobStore` | Validated configuration, SQLite jobs/events and attempt numbers; v0.1.0 schema retained |
| `Engine.cs` | Baseline import, per-store/per-job leases, bounded repair loop, test/review copies, candidate evidence and approval gate |
| `Agents.cs` | Native processes, UTF-8 pipes, preflight, Antigravity stream-json, Codex structured review, exit-code local test |
| `SourceArchive.cs` | Copy/import, scoped exclusions, CRC/manifests/hashes, protected source, candidate ZIPs and cancellation |
| `scripts/package.py` | DevDX distribution from exact committed Git blobs or a verified unchanged source delivery |
| `scripts/verify_release.py`, `scripts/release.py` | CI artifact verification, cross-OS source comparison, verified GitHub draft publication |

The UI is programmatic Avalonia, not full MVVM. The engine runs in the desktop process, not an independent service. Native executables use the user's account. Separate source directories and CLI sandbox flags do not establish a separate OS security identity.

## States and gates / 状態と判定

Normal progression: `IMPORT → PROBE → DEVELOP → PACKAGE → LOCAL_VERIFY → REVIEW`, then `FINAL_REVIEW → APPROVAL_REQUIRED` when preceding gates pass. Failed tests/reviews feed `FIX_REQUIRED` and another iteration. Limits, three identical blocking fingerprints, oversized feedback, protected-file changes, cancellation or provider failures produce blocked/paused/failed states.

候補版名は`<target>-rc.<attempt>.<iteration>`です。同じZIPからテスト・レビュー・最終レビュー用に別々に展開します。テストによる候補ファイルの変更・削除は`TEST_WORKSPACE_CHANGED`で失敗し、追加レポートやビルド出力は許可します。レビュー対象や候補ZIPの変更も検出します。

A review passes only with `complete=true` and no findings above P3. Both reviews and the local test must pass. Cancellation is checked after external operations and before approval. Provider JSON rejects duplicate/unknown keys, invalid types/severities and excessive sizes. `APPROVAL_REQUIRED` ends this preview; there is no in-app publication or deployment.

レビュー完了はモデルの報告であり、検証の網羅性の証明ではありません。テストは終了コードで判定し、テスト件数やスキップを独立判定しません。利用者が不合格時に非ゼロを返すテストコマンドを設定します。

## Persistence and retry / 保存・再実行

Data remains in `%LOCALAPPDATA%\SalesSystem\DevDX`. Schema/configuration record shape is unchanged. Existing v0.1.0 history can be opened without reset/migration. Stricter validation can reject an invalid saved configuration; create a corrected new job.

再実行は保存済み設定と基準ZIPから新しい試行を開始します。途中工程の再開、元ソースの自動再取込、旧基準ZIPの自動再生成ではありません。v0.1.1の取込改善を反映するには元ソースから新規ジョブを作成します。既存の承認待ち候補も更新だけで再審査しません。

`runner.lock` prevents multiple jobs on the same store across GUI instances; `run.lock` protects each job. A rejected concurrent run leaves attempt/status unchanged. Different stores are outside this lock. Exact-step crash recovery and a runner daemon are deferred.

## Import rules / 取込規則

Generic `bin`, `obj`, `dist` source is retained. `.git`, `node_modules`, `.venv`, `__pycache__`, `.vs` are excluded. A `.csproj`/`.fsproj`/`.vbproj` plus both standard NuGet restore markers enables exclusion of that project's recognized `bin/Debug`, `bin/Release`, `obj/Debug`, `obj/Release` and matching NuGet-generated files. Custom build layouts are not inferred.

`.env.example`・`.env.sample`・`.env.template`は許可します。実設定の`.env`各種や代表的な鍵・認証ファイル名は拒否しますが、内容スキャンではありません。パス長・展開サイズ・件数を制限し、危険なパス、リンク、特殊エントリ、重複、ファイル／ディレクトリ競合、大小文字競合を拒否します。構造は展開前、展開長・CRCは読込時に検査します。内容破損で失敗した作業用展開先は再利用しません。

Existing protected test roots are path segments `test`, `tests` or ending in `.Tests`. Their existing files cannot change/delete, and new files cannot be injected into those existing roots. New projects can add initial tests. Existing `.github` files cannot change and new workflow files are blocked; root `AGENTS.md`/`LICENSE` are compared. Unconventional test paths and external framework configuration are not comprehensively protected.

## Processes / プロセス

The developer receives one stream-json user event on stdin; Codex also receives stdin prompts. UTF-8 streams avoid Windows code-page corruption and long prompts avoid its argv limit. All three executable paths are checked before provider probes. There is no shell interpolation.

キャンセル済みなら起動せず、実行中の停止・タイムアウト・出力超過ではプロセスツリーの終了を試みます。子孫がパイプを保持しても無制限に待たず失敗にします。ただし、孤立したプロセスを必ず回収するOS機構はありません。生ログは保存・別AI転送せず、テスト証跡は終了コードです。

## Distribution versus candidate ZIPs / 配布物と候補ZIP

`SourceArchive.Package` makes compressed runtime project candidates and verifies their manifest. It does not promise identical ZIP bytes across separate builds.

本体配布用`package.py`は別経路です。コミット済みGit blobとモードを読み、改行変換・export属性等による差を避けます。固定ZIPメタデータと`ZIP_STORED`でソース配布ZIPを再現可能にし、CIでWindows／Linuxの生成物を比較します。Windowsバイナリの再現可能ビルドは主張しません。Gitなし再梱包は同梱メタデータと配布ソースが一致する場合に限ります。

Packaging/release tooling requires Python 3.11+; CI uses 3.12. Source ZIPs include commit/tree/hash metadata. Compressed binary ZIPs include license, NOTICE and both READMEs. Invalid binary input is rejected before new output files are published.

## Repository publication / リポジトリ公開

Both OS jobs must pass. Source content is checked against exact tested Git blobs; Windows/Linux source ZIPs must match. Publication checks main/tag, creates or resumes a draft, verifies three assets by name/state/size/SHA-256, checks main/tag again, publishes and reads back the result.

失敗したドラフトは非公開のままです。同じコミットの整合するドラフトに限り、不足ファイルだけ追加できます。既存タグ・配布物は上書きせず、公開済み同名プレリリースも照合後に成功扱いとします。これはスクリプト側の規則であり、GitHub設定のimmutable releasesを有効化するものではありません。

## Future work / 今後の範囲

Product project Git/GitHub Actions, Google Drive API/MCP, richer quality history/recovery, scheduling/budgets, TestDX real-machine testing, FTPDX/SSHDX deployment/operations and RemoDX/CRM DX Connect remain deferred. No customer project is pushed/released/deployed by this preview. Repository CI for DevDX itself must not be described as implemented project integration.

認証済みAI接続・実機GUIは別途検証が必要です。設計の開発・営業DX連携構想は、後続版で段階的に実装する範囲です。
