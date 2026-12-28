# DevDX v0.1.1 プレリリース

[English](README.md) · [レビュー・修正内容](docs/REVIEW_v0.1.1.md) · [実装範囲](docs/IMPLEMENTATION.md)

セールスシステム株式会社の、MITライセンスによるローカルAI統合開発管理OSSです。Antigravityによる開発、利用者が指定したローカルテスト、Codexによる独立レビュー、修正ループ、別セッションでの最終レビューを経て、整合性の証跡を付けた候補版ソースZIPを保存します。

v0.1.1では、既存プレリリースのソース保持、候補版とテスト対象の一致、長い日本語指示、レビューJSON、停止処理、同時実行、配布ZIPを改善しました。開発対象のGitHub、Google Drive／MCP、TestDX、デプロイ連携は今回のアプリには含みません。

## Windows 11 x64で起動する

1. Windows x64配布ZIPを展開し、`DevDX.exe`を実行します。ポータブル版には.NETランタイムを含みます。SDKはソースからビルドする場合に必要です。
2. 公式のAntigravity CLIとCodex CLIのネイティブ実行ファイルを別途インストールします。`agy login`・`codex login`で認証し、絶対パスを指定します。Windowsでは`.exe`が必要です。CodexはChatGPTログインを使用します。
3. 信頼済みのテスト実行ファイルと、JSON文字列配列の引数を指定します。例：`dotnet.exe`の絶対パスと`["test","My.sln"]`。
4. 専用テストVMまたは非管理者アカウントを使います。ソースを確認し、認証情報・顧客情報を取り除いたうえで、実行環境とAIへの送信を確認するチェック欄を選択してください。

Antigravityには、公式の`stream-json`入出力モードが必要です。認証・モデルの利用可否・利用量は、インストールしたCLIと契約に依存します。ブラウザ操作、アカウント自動切替、利用枠の回避、有料APIへの自動切替は行いません。子プロセスからAPIキー関連の環境変数とGitHubトークンを除去しますが、保存済み認証やプロバイダー設定は利用者側でも確認してください。

### v0.1.0からの更新

旧アプリを終了し、v0.1.1を別のアプリ用フォルダへ展開してください。`%LOCALAPPDATA%\SalesSystem\DevDX`のSQLite履歴とジョブは継続利用できます。データの初期化やDBスキーマ変更は行いません。

再実行は、**保存済みのジョブ設定と基準ソース**を使用します。現在の入力欄や、後から変更した元ソースを取り込み直す動作ではありません。選択ジョブの設定は読み取り専用で確認できます。設定変更や、改善した取込処理で元ソースを検証し直す場合は、新規ジョブを作成してください。旧基準ZIPは自動再生成せず、更新だけで既存の`APPROVAL_REQUIRED`の結果を再検証することもありません。

## 開発ループと証跡

プロジェクト名、元フォルダ／ZIP（新規なら空欄）、開発指示、数値形式の目標版、CLI・テストのパス、実行上限を指定します。新規実行で専用作業フォルダへコピーし、元フォルダは変更しません。同じ履歴保存先では、複数のアプリを起動しても実行できるジョブは1件です。

各ループで候補ZIPを作り、テスト・レビュー・最終レビュー用にそれぞれ別のフォルダへ展開します。テストの成功終了、テスト対象ソースが変更されていないこと、2回のレビューの完了とP0・P1・P2の指摘がないこと、候補ZIPのハッシュ一致を確認して`APPROVAL_REQUIRED`へ進みます。P3は証跡に残る場合があります。これは人間が確認する承認待ち候補であり、自動公開や完全性の保証ではありません。

成果物は`%LOCALAPPDATA%\SalesSystem\DevDX\jobs\<id>`に、試行・ループごとに保存します。ZIP、SHA-256、ファイル別マニフェスト、レビュー回答、`candidate.json`を含みます。停止はキャンセルを要求し、再実行は基準ソースから新しい試行を開始します。認証・利用枠のエラー、処理上限、同じ阻害要因の繰り返しでも停止します。

### ソースの取込規則

- `bin`・`obj`・`dist`はソースを含む場合があるため一律除外しません。`.git`・`node_modules`・`.venv`・`__pycache__`・`.vs`は除外します。
- .NETプロジェクトと`obj/project.assets.json`・`obj/project.nuget.cache`の両方がある場合に限り、そのプロジェクト配下の標準`Debug`／`Release`出力と対応するNuGet生成ファイルを除外します。それ以外のソースは保持します。異なるビルド構成では不要な生成物を除いて取り込んでください。
- `.env.example`・`.env.sample`・`.env.template`を許可し、実際の`.env`各種や代表的な認証・鍵のファイル名は拒否します。これは**ファイル名の規則であり、内容の秘密情報スキャンではありません**。許可したテンプレートにも本物の秘密情報を入れないでください。
- 危険なパス、リンク／reparse point、競合するZIPエントリ、CRC不一致は拒否します。既存テスト、CI、ルートの`AGENTS.md`・`LICENSE`を基準と照合しますが、あらゆるテスト基盤・設定を網羅するものではありません。

## ビルド・検証

.NET 10 SDKを使用します。配布ZIP・リリースの回帰テストにはGitと**Python 3.11以上**も必要です。CIはPython 3.12を使用します。Windowsのビルド・起動用バッチにPythonは不要です。

```text
dotnet build src/DevDX.Desktop/DevDX.Desktop.csproj -c Release
dotnet run --project tests/DevDX.Smoke/DevDX.Smoke.csproj -c Release
python scripts/test_package.py
python scripts/test_release.py
```

`BUILD_AND_SETUP.bat`はビルド・C#テスト後にアプリを起動します。`BUILD_USER_RELEASE.bat`はC#テスト後、自己完結型の実行ファイルを`publish`へ出力します。配布ZIPの作成は次のコマンドです。

```text
python scripts/package.py
python scripts/package.py --binary publish
```

`VERSION`を読み、`dist`へ出力します。Git環境では変更・追加ソースを先にコミットしてください。ZIPには改行変換後のチェックアウトファイルではなく、**コミット済みGit blobの正確なバイト列**を使います。`.git`のない完全ソースZIPからも、同梱マニフェスト・ファイル一覧・コミット情報と内容が一致すれば再梱包できます。変更したソースを配布する場合は、Git管理してコミットしてください。

ソースZIPには`SOURCE_COMMIT.txt`・`SOURCE_TREE.txt`・`SOURCE_MANIFEST.sha256`を含みます。ZIPメタデータを固定し、非圧縮の`ZIP_STORED`で格納することで、同一Gitコミット・ファイルモードから生成するソースZIPをOSのチェックアウト変換や圧縮ライブラリの差に依存させません。これはDevDX本体のソース配布に対する性質であり、Windowsバイナリや任意の開発対象候補ZIPの再現性を保証するものではありません。Windows配布ZIPは圧縮し、`LICENSE`・`NOTICE`・日英READMEを含めます。

## リポジトリのCI・プレリリース公開

main pushとpull requestでWindows／Ubuntuのビルドと、偽AI・ネイティブのテスト用子プロセスによる回帰テストを実行します。NuGetのHigh／Critical脆弱性警告はビルド失敗として扱います。main pushからの公開は両OS成功後に進み、配布物とGit blob・マニフェスト・必要ファイルの一致、両OSのソースZIPの一致、main／タグとテスト済みコミットの一致を確認します。

公開前はドラフトとして作成し、GitHub上の配布ファイルを照合してから公開します。同じコミットの整合する途中ドラフトは不足ファイルのみ再送し、既存ファイル・タグは上書きしません。既存の公開済みプレリリースや公開結果も、ファイル名・サイズ・SHA-256と照合します。対象コミットの結果は[Actions](https://github.com/salessystem-inc/devdx/actions)、公開済みファイルは[Releases](https://github.com/salessystem-inc/devdx/releases)で確認できます。

これは**DevDX本体を公開する仕組み**です。DevDXアプリの開発ループに、開発対象のGitHub／ActionsやDrive操作を追加するものではありません。

## 検証の範囲

- 認証済み有料AIへの接続とWindows実機GUI操作は、自動テストの対象外です。仕様・フラグ確認と偽CLIの検証だけでは、実アカウントでの互換性確認は完了しません。
- ローカルテストは終了コードで判定します。テスト件数、すべてのスキップ、カバレッジの独立判定はありません。生ログは保存せず、別AIへ転送しません。失敗時は終了コードを記録するため、原因調査が別途必要な場合があります。
- キャンセルは可能な範囲で実行中のプロセスツリーを終了し、パイプの後始末も時間制限します。ただし、切り離された孤立プロセスまで終了する保証はありません。専用OS環境を使い、指示文やCLIのsandbox設定だけを完全な隔離と考えないでください。
- 役割はAntigravityが開発、Codexがレビューです。SQLite履歴と基準からの再実行は実装済みですが、独立Runner、厳密な途中復旧、全面的なMVVM化は今後の範囲です。
- 開発対象のGitHub／Actions、Google Drive／MCP、TestDX実機テスト、FTPDXデプロイ、SSHDX運用、RemoDX・CRM連携は今後の範囲です。署名済みインストーラーは含みません。

公式仕様：[Antigravity headless mode](https://antigravity.google/docs/cli/headless/) · [Codex noninteractive mode](https://developers.openai.com/codex/noninteractive/)。

ライセンス：[MIT](LICENSE)。
