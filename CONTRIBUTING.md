<p align="right">
  <b>日本語</b> | <a href="./CONTRIBUTING.en.md">English</a>
</p>

# DevDX へのコントリビューションガイド

バグ報告、機能提案、日英ドキュメントの改善、テスト、プルリクエストを歓迎します。DevDX は、AI による開発・レビュー・修正と、その成果物の確認を支援する MIT ライセンスの OSS です。

## 開発環境

- .NET 10 SDK
- Git
- Python 3.11 以上（配布 ZIP・リリース用スクリプトのテストに使用。CI は Python 3.12）
- Windows 11 x64 がデスクトップ配布対象です。コアと配布処理の CI は Windows／Ubuntu で実行します。

自動テストは偽 AI、偽 GitHub 応答とテスト専用の子プロセスを使用します。Antigravity／Codex の有料アカウントや、実 GitHub リポジトリへの書込み権限は不要です。実 CLI・GitHub を使った確認は、専用のテスト環境と利用者が許可したリポジトリ・認証で行ってください。

## ローカルビルド・テスト

```text
git clone https://github.com/salessystem-inc/devdx.git
cd devdx
dotnet build src/DevDX.Desktop/DevDX.Desktop.csproj -c Release
dotnet run --project tests/DevDX.Smoke/DevDX.Smoke.csproj -c Release
python scripts/test_package.py
python scripts/test_release.py
```

Windows の `BUILD_AND_SETUP.bat` はビルド・C# テスト後にアプリを起動します。SDK は別途インストールしてください。`BUILD_USER_RELEASE.bat` は C# テスト後、自己完結型の Windows x64 実行ファイルを `publish` に出力します。

## 不具合報告・機能提案

[Issues](https://github.com/salessystem-inc/devdx/issues) に、次の情報を含めてください。

- DevDX のバージョン、OS、再現した工程と状態コード
- 最小限の再現手順、期待する動作、実際の動作
- 使用した CLI の名称・バージョン（実 CLI で発生する場合）
- 個人情報・認証情報・顧客ソースを除いたログや、再現用の小さなサンプル

公開してはいけない情報を Issue や PR に貼り付けないでください。認証情報が含まれる可能性のあるデータベース、ジョブフォルダ、CLI 設定やログの丸ごとの添付は避けてください。

## プルリクエストの流れ

1. リポジトリをフォークし、`main` から作業ブランチを作成します（例：`fix/recovery-checkpoint`）。
2. [AGENTS.md](./AGENTS.md) と [実装範囲](./docs/IMPLEMENTATION.md) を確認して、変更の対象を絞ります。
3. 不具合修正には再現を確認できる回帰テストを追加し、既存のテストと品質ゲートを維持します。
4. 上記のビルド・テストを実行します。ZIP・公開処理に関係する変更では、Python のテストも必ず実行します。
5. 日英 README と日英コントリビューションガイドの関連箇所を揃えます。
6. 問題、変更内容、確認結果、未確認事項を説明して Pull Request を作成します。

テストを通すためのアサーション削除、品質ゲートの無効化、ライセンスや利用者データの変更は行わないでください。CI で確認できる事実と、実機・実アカウントによる確認を分けて記載してください。

## 翻訳・ドキュメント

GitHub の入口は日本語の `README.md`、英語版は `README.en.md` です。各ページ上部の相互リンクを維持してください。`README.ja.md` は旧リンク向けの案内として残しています。コントリビューションガイドも `CONTRIBUTING.md`／`CONTRIBUTING.en.md` を対にします。

アプリの日本語／英語文言は現在 `src/DevDX.Desktop/Program.cs` にあります。UI の変更では両言語を更新し、長い文言の折り返しやボタンの表示も確認してください。外部言語パックの追加機能はありません。

## 認証情報と実行環境

- API キー、ブラウザ Cookie、CLI のログイン情報、実顧客データをコミットしないでください。
- ブラウザチャットの自動操作、認証情報の抽出、利用制限の回避、有料 API への無断切替を追加しないでください。
- 対象ソースと AI の返答は信頼できない入力として扱い、パス・ZIP・JSON・復旧処理の検証を保ってください。
- 実コードの実行には専用 VM や非管理者アカウントを使用してください。作業ディレクトリやプロンプトだけでは OS の隔離になりません。

## 配布・公開

PR では Windows／Ubuntu のビルドとテストを実行します。main push からのプレリリースは、両 OS の CI と配布物の整合性検証に成功した場合に限り進みます。既存のタグ・配布ファイルを上書きする変更は行いません。バージョン更新や公開操作はメンテナーが実施します。

提供するコード・文書は、本プロジェクトの [MIT License](./LICENSE) で配布可能なものに限ってください。
