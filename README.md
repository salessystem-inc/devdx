<p align="right">
  <b>日本語</b> | <a href="./README.en.md">English</a>
</p>

# DevDX

[![CI and gated preview release](https://github.com/salessystem-inc/devdx/actions/workflows/ci.yml/badge.svg)](https://github.com/salessystem-inc/devdx/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/salessystem-inc/devdx?include_prereleases)](https://github.com/salessystem-inc/devdx/releases)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](./LICENSE)
[![.NET 10](https://img.shields.io/badge/.NET-10.0-512BD4)](https://dotnet.microsoft.com/download/dotnet/10.0)

**AI による開発・レビュー・修正をつなぎ、確認できるソースを残す。**

DevDX は、セールスシステム株式会社のローカル AI 開発管理 OSS です。Antigravity による開発、利用者が指定したローカルテスト、Codex による独立レビュー、修正ループ、別セッションの最終レビューを統括し、証跡付きの完全ソース ZIP を承認待ち候補として保存します。

- **Version**: `v0.3.0` プレリリース
- **配布対象**: Windows 11 x64（コア・配布処理の CI は Windows／Ubuntu）
- **開発元**: [セールスシステム株式会社](https://salessystem.co.jp/)
- **Repository**: [salessystem-inc/devdx](https://github.com/salessystem-inc/devdx)
- **License**: [MIT License](./LICENSE)

## v0.3.0 の追加機能

開発対象プロジェクトの **GitHub 専用ブランチ・PR・GitHub Actions** を開発ループに接続しました。候補ソースを Git コミットとして固定し、同じコミットの CI とレビューが通った候補を、コミット情報付きの完全ソース ZIP として承認待ちにします。CI の不合格は修正ループへ戻します。GitHub 連携は任意で、従来のローカル開発も利用できます。

詳細は [v0.3.0 リリースノート](./docs/releases/v0.3.0.md) と [実装範囲](./docs/IMPLEMENTATION.md) を参照してください。

## 主な機能 — Auto-Loop

| 機能 | 内容 |
|---|---|
| **開発・テスト・独立レビューの反復** | 要件と前回の検証結果を開発 AI に渡し、候補ごとにテスト・レビューします。最大ループ数と同じ阻害要因の継続で停止します。 |
| **開発対象の GitHub・CI 連携** | 公式 GitHub CLI の認証で候補ごとの専用ブランチ・PR を作成し、指定ワークフローと必須ジョブを同じコミットで確認します。 |
| **P0〜P3 の指摘管理** | 指摘の識別子、重要度、根拠、状態と履歴を保存します。開発 AI の「修正した」という回答だけでは解決にしません。 |
| **別セッションの最終レビュー** | ローカルテストと独立レビューの通過後に、新しいレビューを実行します。最終レビューで重要な指摘が出た場合も修正ループへ戻します。 |
| **完全ソース ZIP の標準化** | ソースに対応するファイル一覧・ハッシュ・候補情報を残し、展開して照合します。既存プロジェクトのライセンスや文書を無断で置き換えません。 |
| **途中停止・異常終了からの復旧** | 保存済みのチェックポイントと成果物を照合して再開します。確認不能な途中の AI 処理を、成功したものとして引き継ぎません。 |
| **日本語／英語・ライト／ダーク** | 設定、実行状況、指摘・履歴、成果物へのアクセスをデスクトップ画面で確認できます。 |

## ダウンロード・起動

[Releases](https://github.com/salessystem-inc/devdx/releases) から、Windows 版または完全ソースを取得できます。

| ファイル | 用途 |
|---|---|
| `DevDX_v0.3.0_Windows_x64.zip` | .NET ランタイム同梱のポータブル実行版 |
| `DevDX_v0.3.0_COMPLETE_SOURCE.zip` | ソース、テスト、CI、配布スクリプト、日英文書 |
| `SHA256SUMS.txt` | 配布 ZIP のハッシュ確認 |

Windows 版 ZIP を展開し、`DevDX.exe` を実行します。アプリの起動に .NET SDK は不要です。開発対象のビルド・テストに必要な SDK やツールは、そのプロジェクトに合わせて別途用意してください。署名済みインストーラーは含みません。

### 最初のジョブ

1. 公式 Antigravity CLI と Codex CLI をインストールし、公式手順でログインします。DevDX にはネイティブ実行ファイルの絶対パスを指定します。Windows では `.exe` が必要です。
2. プロジェクト名、ソースフォルダ／ZIP、数値形式の目標バージョン、開発指示・受入条件を入力します。新規プロジェクトではソースを空欄にします。
3. 信頼済みのテスト実行ファイルと、JSON 文字列配列の引数を指定します。例：`dotnet.exe` の絶対パスと `["test","My.sln"]`。
4. 実行上限を設定し、専用の実行環境・テスト・AI へのソース送信を確認して「新規実行」を選びます。
5. 指摘と検証結果を確認し、`APPROVAL_REQUIRED` になった候補を成果物フォルダから確認します。

Antigravity には公式の `stream-json` 入出力モードが必要です。Codex は ChatGPT ログインを使用します。認証・モデル・利用枠は、インストールした CLI と契約に依存します。ブラウザチャットの操作、アカウントの自動切替、利用枠の回避、有料 API への自動切替は行いません。

## 開発対象の GitHub・Actions 連携

「新規ジョブ」の **GitHub・Actions 連携** を開くと、プロジェクトごとの設定を入力できます。チェックを入れることで、指定リポジトリへの候補ソース送信、専用ブランチ・PR の作成、CI 起動を承認します。GitHub 連携を使わない場合はチェック不要です。

1. 公式 [GitHub CLI](https://cli.github.com/) をインストールし、`gh auth login` で `github.com` にログインします。DevDX には `gh.exe` の絶対パスを指定します。認証トークンを DevDX の入力欄やプロジェクトに保存する必要はありません。
2. `owner/repository` 形式のリポジトリと基準ブランチを指定します。取り込むフォルダ／ZIP は、基準ブランチの Git 管理対象ファイルと内容・ファイルモードが一致する必要があります。改行変換や不足ファイル、未コミットの変更があれば開始できません。
3. `.github/workflows/ci.yml` などのワークフローパスと `push` または `workflow_dispatch` を選びます。`push` では専用ブランチ `devdx/**` を対象にするワークフローが必要です。`workflow_dispatch` は、そのイベントが有効な既存ワークフローで使用します。
4. 必須 CI ジョブ名を 1 行に 1 つ入力します。matrix の場合は `build (windows-latest)` のような **展開後の完全なジョブ名**を指定します。少なくとも 1 件必要です。
5. 新規実行後、「ジョブ・品質」の **GitHub 候補・CI の確認結果** で、候補コミット、専用ブランチ、PR、CI run と各ジョブの結果を確認します。

[設定ガイドと .NET 用ワークフロー例](./docs/GITHUB_SETUP.md) を用意しています。例として `push` 対応ワークフローのトリガーは、次のように既存の信頼済み CI に設定できます。CI の変更は開発開始前に管理者が確認してください。AI が既存のテストやワークフローを弱めて合格させることは許可しません。

```yaml
on:
  push:
    branches: ["devdx/**"]
  workflow_dispatch:
```

候補ごとに `devdx/<job-id>/a<attempt>/i<iteration>` 形式の新しいブランチと PR を作成します。失敗した候補も確認できるように残し、以前の候補を上書きしません。PR は人による変更確認・マージのために作成し、品質ゲートには選択した `push`／`workflow_dispatch` の CI を使います。`pull_request` のマージ用コミットで成功しただけでは、候補コミットの成功として扱いません。

GitHub 連携では、通常の Git blob からなる既存リポジトリが対象です。Git LFS、submodule、symlink は対応対象外です。Windows のソース取込では Unix 実行属性を保持できないため、実行属性付きファイルを持つ基準版はモード一致を満たせず停止します。これらを無視して上書きする動作はありません。

連携先は GitHub.com です。1 候補は最大 5,000 ファイル、1 ファイルは 16,000,000 バイトまでです。API の一覧取得は種類ごとに最大 1,000 件で、取得上限や省略された tree を成功として扱いません。過去候補のブランチ・PR は自動削除・クローズしません。

**同一コミットの確認**では、リポジトリ、ブランチ、コミット SHA、ワークフロー、起動イベント、run の試行番号、必須ジョブの結果を照合します。スキップ・未検出・中断・未完了は成功になりません。CI 失敗時にはジョブ・ステップの検証情報を修正へ渡します。生ログの自動取得・AI への転送はありません。

ブランチ・PR・CI の外部処理は保存済み状態と照合して復旧します。起動要求が送られたか不明な `workflow_dispatch` を、確認せず二重送信しません。認証切れ・利用制限・通信断・待機時間超過では、原因を確認して再開してください。

この版は **承認待ち候補を作るところまで**です。アプリからの PR マージ、正式リリース公開、デプロイは行いません。マージ後にコミットが変わった場合は、新しいソースから再検証してください。

## 品質ゲートと指摘

P0 はデータ消失・重大なセキュリティ問題、P1 は主要機能の停止、P2 は実用上重要な不具合、P3 は軽微な問題・改善提案です。通常の合格条件では **未解決の P0・P1・P2 を残せません**。P3 は履歴に残る場合があります。

候補は毎回別の ZIP として保存し、テスト・独立レビュー・最終レビューに別々の展開先を使います。テスト成功だけでなく、テスト対象の元ファイルの内容・権限属性と元フォルダ・ルートの権限が変わっていないこと、レビュー対象のファイル・フォルダ構成も変わっていないこと、候補 ZIP と証跡が一致することを確認します。重要な範囲を確認できなかったレビューや不正な応答は合格にしません。指摘一覧の重要度・状態・回数は、保存された遷移履歴とレビュー受領記録にも照合します。

`APPROVAL_REQUIRED` は、人間が確認するための承認待ち候補です。無欠陥の保証や、公開・デプロイの完了を表す状態ではありません。

### 保存先・更新

Windows の履歴とジョブは `%LOCALAPPDATA%\SalesSystem\DevDX` に保存します。旧版を終了し、新版を別のアプリ用フォルダへ展開してください。既存データを削除する必要はありません。旧ジョブの状態や成果物が、更新だけで新版の合格結果に置き換わることはありません。

ジョブの設定と取り込んだ基準ソースは保存されます。入力欄の変更は既存ジョブに反映しません。要件・テストコマンド・元ソースを変更する場合は新規ジョブを作成してください。同じ保存領域で実行できるジョブは、アプリを複数起動しても 1 件です。

復旧時の照合対象、再実行される工程、旧版ジョブの扱いは [実装範囲](./docs/IMPLEMENTATION.md) を参照してください。

### 再開・再試行・梱包テンプレート

「ジョブ・品質」画面では、未解決の P0〜P3 件数、指摘ごとの根拠と履歴、保存済み設定を確認できます。

- **中断地点から再開**：保存済みチェックポイントとソースを照合し、同じ試行の次工程から進みます。結果未確定の工程は新しい作業領域で再実行します。起動しただけで AI を呼び出すことはありません。再開では残る工程に必要な CLI を確認し、修正工程へ戻る場合は開発 CLI も改めて確認します。
- **基準版から再試行**：保存済み基準ソースから新しい試行を開始します。指摘履歴を引き継ぎ、過去の解決確認は再確認します。チェックポイントのない v0.1 ジョブはこちらを使います。
- **標準テンプレート**：ソースに `.devdx-package/` の梱包情報を付けます。**OSS テンプレート**は `README.md`・`LICENSE`・`VERSION`・`CHANGELOG.md` を必須とし、追加の必須ファイルも指定できます。既存のライセンス・文書は上書きしません。

標準 ZIP にはファイル一覧、SHA-256 マニフェスト、ファイルモード、ジョブ・候補情報を含みます。再取り込み時は梱包情報を検証し、ソース本体だけを開発・テストへ渡します。改変した標準 ZIP の古いマニフェストを、現在の内容の証明として再利用することはできません。

### ソースの取込規則

- `bin`・`obj`・`dist` はソースを含む場合があるため一律除外しません。`.git`・`node_modules`・`.venv`・`__pycache__`・`.vs` は除外します。
- .NET プロジェクトと `obj/project.assets.json`・`obj/project.nuget.cache` の両方がある場合に限り、対応する標準 `Debug`／`Release` 出力と NuGet 生成ファイルを除外します。異なる構成では不要な生成物を除いて取り込んでください。
- `.env.example`・`.env.sample`・`.env.template` を許可し、実際の `.env` 各種や代表的な認証・鍵ファイル名は拒否します。**ファイル名の規則であり、内容の秘密情報スキャンではありません。** 許可したテンプレートにも本物の秘密情報を入れないでください。
- 危険なパス、リンク／reparse point、競合する ZIP エントリ、CRC 不一致は拒否します。Unix FIFO は読込待ちに入る前に拒否します。既存テスト、CI、ルートの `AGENTS.md`・`LICENSE` は内容に加え Unix の実行属性も基準版・前候補と照合しますが、あらゆるテスト基盤・設定を網羅するものではありません。

## ソースからビルド・検証

.NET 10 SDK を使用します。配布 ZIP・リリースのテストには Git と Python 3.11 以上も必要です。CI は Python 3.12 を使用します。

```text
git clone https://github.com/salessystem-inc/devdx.git
cd devdx
dotnet build src/DevDX.Desktop/DevDX.Desktop.csproj -c Release
dotnet run --project tests/DevDX.Smoke/DevDX.Smoke.csproj -c Release
python scripts/test_package.py
python scripts/test_release.py
```

Windows の `BUILD_AND_SETUP.bat` はビルド・C# テスト後にアプリを起動します。`BUILD_USER_RELEASE.bat` は C# テスト後、自己完結型実行ファイルを `publish` に出力します。SDK は別途インストールしてください。

```text
python scripts/package.py
python scripts/package.py --binary publish
```

本体配布用パッケージャーは `VERSION` を読み、`dist` へ出力します。Git 環境では変更・追加ソースを先にコミットしてください。ZIP には **コミット済み Git blob の正確なバイト列**を使います。`.git` のない完全ソース ZIP からも、同梱マニフェスト・ファイル一覧・コミット情報と内容が一致すれば再梱包できます。変更したソースを配布する場合は Git 管理してコミットしてください。

本体ソース ZIP は `SOURCE_COMMIT.txt`・`SOURCE_TREE.txt`・`SOURCE_MANIFEST.sha256` を含みます。固定メタデータと `ZIP_STORED` により、同一 Git コミット・モードから作る本体ソース ZIP を OS の改行変換や圧縮ライブラリの差に依存させません。Windows バイナリの再現可能ビルドを保証するものではありません。

## GitHub Actions・プレリリース公開

main push と pull request で Windows／Ubuntu のビルドと回帰テストを実行します。NuGet の High／Critical 脆弱性警告はビルド失敗として扱います。main push の公開は、両 OS の CI、配布物と Git blob の照合、両 OS で作った本体ソース ZIP の一致を確認してから進みます。

公開前にソース ZIP のファイル型・モードを Git と照合し、Windows ZIP の安全なパス・型・重複と同梱文書の内容も確認します。ドラフトとして作成し、GitHub 上のファイル名・サイズ・SHA-256 を照合して公開します。整合する途中ドラフトでは不足ファイルだけを追加し、既存のタグ・ファイルは上書きしません。実行結果は [Actions](https://github.com/salessystem-inc/devdx/actions)、公開物は [Releases](https://github.com/salessystem-inc/devdx/releases) で確認できます。

この CI は **DevDX 本体の開発・配布**に使います。上記の「開発対象の GitHub・Actions 連携」とは別の経路です。Google Drive／MCP、TestDX、FTPDX・SSHDX・RemoDX 連携は後続版の範囲です。

## 検証の範囲

- 自動テストは偽 AI とテスト用子プロセスを使用します。認証済み有料 AI への実接続と Windows 実機 GUI 操作の確認は別途必要です。
- ローカルテストは終了コードで判定します。テスト件数・すべてのスキップ・カバレッジの独立判定はありません。生ログを別 AI に転送せず、失敗時は終了コードを記録します。
- 停止はプロセスツリーの終了を試み、後始末の時間も制限します。切り離された孤立プロセスまで終了する保証はありません。専用 VM／非管理者アカウントを使用してください。
- AI・テストの子プロセスから API キー関連環境変数と GitHub トークンを除去します。GitHub 連携用の gh は公式の認証を使用します。保存済み認証や CLI 設定は利用者側でも確認してください。プロンプトや作業ディレクトリは完全な OS 隔離にはなりません。

## ドキュメント・参加方法

| ドキュメント | 日本語 | English |
|---|---|---|
| README | このページ | [README.en.md](./README.en.md) |
| コントリビューションガイド | [CONTRIBUTING.md](./CONTRIBUTING.md) | [CONTRIBUTING.en.md](./CONTRIBUTING.en.md) |
| 実装範囲・復旧仕様 | [IMPLEMENTATION.md](./docs/IMPLEMENTATION.md) | [IMPLEMENTATION.md](./docs/IMPLEMENTATION.md) |
| 変更履歴 | [CHANGELOG.md](./CHANGELOG.md) | [CHANGELOG.md](./CHANGELOG.md) |

バグ報告・機能提案・翻訳・PR を歓迎します。[コントリビューションガイド](./CONTRIBUTING.md) を確認してください。

公式仕様：[Antigravity headless mode](https://antigravity.google/docs/cli/headless/) · [Codex noninteractive mode](https://developers.openai.com/codex/noninteractive/)。

## Author & License

Copyright (c) 2026 **salessystem-inc**

Released under the [MIT License](./LICENSE).
