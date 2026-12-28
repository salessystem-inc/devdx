# DevDX v0.3.0 — 実装・公開前検証記録

- 対象版: v0.3.0 プレリリース
- 作業日: 2026-12-28（Asia/Tokyo）
- 基準ソース: v0.2.1 / `1c48fff5da6551c4425ca7729815e90fceddd882`
- 対象: 開発対象プロジェクトの GitHub ブランチ・PR・Actions 連携

## 1. 実装範囲

GitHub 連携を有効にした新規ジョブでは、公式 gh CLI の認証を使い、次の順序で処理します。

1. リポジトリ権限・既存ワークフロー・基準ソースの全ファイル/内容/モードを、開発 AI の呼出し前に照合。
2. AI が実装した候補から、同一内容の Git tree/commit を作成。元ソース・基準ブランチは変更しない。
3. 完全ソース ZIP の梱包情報に repository/commit SHA を記録し、ローカルテストを実施。
4. ローカルテスト成功後に、候補固有の `devdx/<job>/a<attempt>/i<iteration>` ブランチと PR を作成。
5. 指定された push / workflow_dispatch の CI を確認。repository、branch、SHA、workflow ID/path、event、最新 run/attempt、必須 job 名を照合。
6. CI 失敗をジョブ・ステップ情報として修正へ戻す。成功候補は独立レビューと別セッションの最終レビューを実施。
7. 承認待ちにする直前に、リモートの基準・候補ブランチ・PR・最新 CI を再取得する。

GitHub 未設定ジョブは従来のローカル処理を維持します。本体リポジトリの CI と、アプリが扱う開発対象プロジェクトの CI は別の処理です。

## 2. 実装中レビューで確認・修正した境界条件

| 項目 | 対応 |
|---|---|
| 過去の成功 run / attempt の再利用 | 新しい失敗・未完了 run を優先し、記録済み run の削除後も古い成功へ戻らない |
| 最終検証中の再実行 | ジョブ取得後にも最新 run とリモート識別子を確認し、途中で発生した新しい失敗を検出 |
| 新 attempt への切替中の中断 | 新識別子を保存するときに旧 CI 証跡を無効化し、最終確認から再開 |
| candidate.json 保存直後の中断 | 同じソースの新しい CI 証跡を再取得した場合は旧確認記録を別ファイルへ保持し、CI 部分だけ更新 |
| CI エラーが毎回別 run として発生 | 停滞判定から SHA/run ID/時刻を除外し、同じ失敗が続く場合は設定回数で停止 |
| 旧版の途中ジョブ | null の GitHub 設定を JSON に追加出力せず、v0.2.1 の設定ハッシュを維持 |
| 接続先や基準ソースの不一致 | 開発前の確認で停止し、不一致を調べるための有料開発呼出しを行わない |
| 外部操作の応答喪失 | branch/PR/dispatch の実行意図を先に保存し、結果を照合。結果不明の dispatch は再送しない |
| CI 定義の追加・変更 | GitHub 連携時は `.github/` の追加・変更・削除・実行属性変更を基準版と照合して拒否 |

## 3. 公開前の検証

Linux 上の .NET 10.0.405 で Desktop Release ビルドを実施し、警告 0・エラー 0 を確認しました。既存の統合回帰に、以下の GitHub 回帰を追加しています。

- REST フィクスチャ: 基準ソース、Git blob/tree/commit、同一 SHA、リポジトリ・ブランチ・workflow/event/attempt の不一致、必須ジョブの欠落・重複・skip・neutral・failure、ページング。
- 外部操作: 受理後に応答を失った branch/PR/dispatch の復旧、結果不明 dispatch の再送防止。
- 最終確認: 新しい失敗・未完了 run、最新 run 削除、確認中の再実行、候補・基準ブランチの変更。
- 実プロセス: gh 相当のネイティブ子プロセスで UTF-8、HTTP ヘッダー、JSON 標準入力、固定ホスト、201/204、認証・権限・利用枠・通信失敗、停止を検証。生の秘密情報を含むエラーを利用者向け詳細へ出さないことも確認。
- Engine: CI 失敗からの修正、新コミット、ZIP/レビュー/CI の対応、最終再取得、停滞、ローカル失敗時の公開抑止、CI 定義保護、途中再開、確認記録保存後の再実行。
- 互換性: 旧 JobConfig の厳密な JSON 往復とハッシュを照合。既存の ZIP、指摘台帳、復旧、CLI、実 .NET ビルドの回帰も維持。

配布用 Python テストは `scripts/test_package.py` の 15 件と `scripts/test_release.py` の 16 件が成功しています。CI は main push 時に Windows/Ubuntu でビルド・統合回帰・配布検証を実行し、両 OS の成功と同一コミットのソース ZIP 一致を確認してからプレリリースを公開します。

このソース同梱文書は公開前の検証記録です。公開されたコミット、Windows/Ubuntu の実行結果、配布物は [Actions](https://github.com/salessystem-inc/devdx/actions)、[v0.3.0 Release](https://github.com/salessystem-inc/devdx/releases/tag/v0.3.0)、ZIP 内 `SOURCE_COMMIT.txt` と公開 `SHA256SUMS.txt` を照合してください。納品用の検証記録には公開後の実測結果を追加します。

## 4. 更新とデータ

保存先は `%LOCALAPPDATA%\SalesSystem\DevDX` を維持し、DB user_version は 3 に更新します。旧 jobs/events/checkpoints を削除しません。旧版アプリは新しいスキーマを拒否するため、更新後のデータを旧アプリで開くダウングレードはできません。既存のローカルジョブに GitHub を自動追加しません。接続先や要件の変更は新規ジョブとして登録します。

GitHub の完全ソース ZIP は `.devdx-package/package.json` に対象 repository/commit を含みます。ソース内容のハッシュと ZIP 全体のハッシュは別々に確認します。これらは整合性情報であり、電子署名ではありません。

## 5. 対応範囲と未確認事項

- コネクターの新規書込み・復旧経路は REST フィクスチャと gh 相当の実プロセスで検証しています。認証済み gh による利用者の開発対象リポジトリへの一連の操作は、この作業環境では実施していません。
- Antigravity/Codex の認証済み有料 AI 呼出し、物理 Windows PC の GUI 操作、macOS の実行は未確認です。Windows CI のビルド・プロセス検証と混同しません。
- GitHub.com の既存リポジトリと事前登録された信頼済み workflow が対象です。push または workflow_dispatch を使い、追加の dispatch inputs は送りません。
- 基準ソースは remote の全追跡ファイル・バイト列・モードに一致する必要があります。5,000 ファイル、1 ファイル 16,000,000 bytes、API 一覧各 10 ページ/1,000 件までです。上限超過は未検証部分を成功扱いせず停止します。
- LFS、submodule、symlink、空リポジトリの初期化は非対応です。Windows で保持できない Unix 実行属性がある基準版は一致確認で停止します。
- 同一 SHA ゲートは workflow run の識別情報とソースを照合します。設定された CI が実際にその SHA を checkout してテストする必要があります。別 ref の checkout やテスト定義の正当性を run メタデータだけで証明するものではありません。サンプルでは `ref: ${{ github.sha }}` を明示しています。
- CI の生ログを自動転送しません。修正材料は job/step 名・状態・結論です。詳細なエラーログが必要な障害は利用者による確認が必要になる場合があります。
- アプリ内のマージ・開発対象の正式 Release 公開・デプロイは未実装です。`APPROVAL_REQUIRED` は人間が確認する候補です。マージ後に SHA が変わった場合は再検証してください。
- 既存の source/agent/test 実行は完全な OS 隔離ではありません。AI レビューやテスト成功は無欠陥を保証しません。

## 6. 文書

日本語メインの README、English 切替、日英 CONTRIBUTING を維持し、[GitHub CI 設定](GITHUB_SETUP.md)、[設定例](examples/devdx-ci.yml)、[実装範囲](IMPLEMENTATION.md)、[リリースノート](releases/v0.3.0.md) を同梱します。

## English verification summary

v0.3.0 adds optional development-project GitHub integration: exact baseline preflight, frozen source commits, candidate-specific branches and PRs, Actions gates, repair feedback and final remote revalidation. Legacy local-job configuration hashes remain compatible; database schema 3 blocks unsafe downgrade to older apps.

The new connector, native gh transport fixture and engine tests cover identity mismatches, required jobs, pagination, lost responses, uncertain dispatches, latest-run races, stale-result rejection and recovery. Desktop Release built with zero warnings/errors. Packaging tests (15) and release tests (16) passed. The main-push workflow independently builds/tests Windows and Ubuntu and validates distribution artifacts before publishing.

Authenticated gh writes through the application, paid AI calls, physical Windows GUI use and macOS execution were not performed here. Supported target CI must actually build the selected commit; metadata matching alone does not attest what arbitrary workflow code executed. Raw CI logs, merge/release/deployment automation, LFS/submodules/symlinks and empty-repository bootstrap remain outside this release. Consult the delivered review report and Actions run for final publication evidence.
