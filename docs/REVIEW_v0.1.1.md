# DevDX v0.1.1 レビュー・修正・検証記録

- レビュー日：2026-12-28
- 基準：v0.1.0完全ソースとGitHub mainのコミット`13aeaf1567d79b341b000fdc9d2cfbd393de840e`
- 方針：既存の開発・テスト・レビュー・ZIP生成機能を点検し、不具合を修正する。将来連携の実装済み範囲は広げない。
- 修正版の正確なコミット：完全ソースZIP内の`SOURCE_COMMIT.txt`、GitHubのv0.1.1タグ、対応するActions runで確認する。

## 1. 結論

v0.1.0には、一般的なソースの欠落、テスト対象と候補版の不一致、長文・日本語CLI入力、停止・同時実行、配布ZIPの再作成などで修正すべき点がありました。v0.1.1で修正し、元のスモークテストを維持したうえで、独立した回帰テストを追加しました。

ローカルLinux環境では、デスクトップ全体のビルド（警告0・エラー0）、統合したC#テスト、実際の.NETビルド・別展開先での復元／実行、Python配布テスト10件、公開処理テスト16件を確認しました。GitHub Windows／Ubuntuの最終結果は、対象コミットの[Actions](https://github.com/salessystem-inc/devdx/actions)を証跡とします。公開処理は両OSの成功を必要とします。

これは認証済みの有料AI接続や実機GUI操作を検証したという意味ではありません。後述の確認範囲を区別してください。

## 2. 主な指摘と修正

優先度は修正前に該当条件が起きた場合の影響です。実運用で損失が発生したと断定するものではありません。

| ID | 優先度 | 条件・問題 | 修正と回帰確認 |
| --- | --- | --- | --- |
| R01 | P1 | `bin`・`obj`・`dist`を名前だけで除外し、`bin/console`や`dist/index.php`等の必要なソースが候補から欠落する | 一律除外を撤廃。検出した.NETプロジェクトの標準出力だけを除外。フォルダ／ZIP取込と実.NETビルドで保持を確認 |
| R02 | P1 | テストが展開先のソースを変更して成功すると、ZIPと異なるソースでの成功を候補の成功にできる | テスト後、候補に含まれた全ファイルの存在・内容・リンク状態を照合。変更・削除ではレビューへ進まない。追加のテスト出力は許可 |
| R03 | P1 | 既存`tests`へ設定ファイルを追加する経路や、`test`・`*.Tests`配下が保護範囲から漏れる | 既存テストルートを拡張し、その配下への新規ファイル注入も拒否。新規プロジェクトの初回テスト追加は許可 |
| R04 | P1 | 固定名の`<zip>.verify`が既に存在すると、検証失敗後の後始末がその既存ディレクトリを削除し得る | 固有の一時検証先を使用し、自分が作成した領域だけ後始末。既存データを保持し、既存候補ZIPの上書きも拒否 |
| R05 | P2 | 要件30,000文字に修正情報が加わり、Windowsのコマンドライン長を超える | Antigravity公式stream-jsonの1イベントをstdinへ送信。32,767文字を超える日本語・絵文字を偽CLIで往復確認 |
| R06 | P2 | Windowsの既定コードページとCLIのUTF-8が異なると日本語指示・回答が壊れる | stdin/stdout/stderrをUTF-8に統一。日本語・改行・引用符・絵文字を実子プロセスで検証 |
| R07 | P2 | レビューJSONで重複キーや追加フィールドを受理し、最後の`findings: []`等が前の内容を覆い隠す | 必須・許可プロパティ、重複、型、重要度、件数・文字長を厳密に検証。開発側の終端結果も件数・形式を確認 |
| R08 | P2 | ZIPの内容破損・重複・競合を十分に事前判定できず、展開途中で不整合が残る | 構造を展開前に検査し、データ読込時に展開長とCRCを照合。重複、大小文字競合、ファイル／ディレクトリ競合、リンク、内容破損を検証 |
| R09 | P2 | 最終レビュー直後のキャンセルが承認判定に反映されない／長いハッシュ・ZIP処理で停止要求を確認しない | 外部処理後と承認前、アーカイブ操作内でキャンセルを確認。開発・テスト・最終レビュー各境界のキャンセルを回帰確認 |
| R10 | P2 | 別のGUIプロセスから異なるジョブを起動でき、単一ジョブ前提でAI処理が並走する | 保存先共通のRunnerロックを追加。同時実行を拒否し、既存状態や試行回数を変更しないことを確認 |
| R11 | P2 | CLIがstdinを読む前に認証／利用枠エラーで終了すると、broken pipeが本来の原因を隠す | 非ゼロ終了の出力を分類に残す。大きなstdinと即時429応答で`PAUSED_QUOTA`を確認。入力失敗＋終了0は成功にしない |
| R12 | P2 | 無効なテストexeが開発AI実行後にしか判明しない／キャンセル済みでも新しいプロセスを起動し得る | 3実行ファイルを事前検査し、起動前にキャンセル確認。無効設定でCLIを呼ばないことを確認 |
| R13 | P2 | 配布版名がv0.1.0固定で、ZIPだけの配布ソースでは再梱包不能。Git export属性等でコミットとの差も生じ得る | `VERSION`から版名を取得。Git blobを直接使用し、未コミット変更を拒否。Gitなしの場合は同梱マニフェスト等の一致を検証して再梱包 |
| R14 | P2 | GUIで再実行が保存済み設定を使うことが見えず、別ジョブの成果物選択や履歴読込例外も扱いづらい | 保存済み設定を読み取り専用表示。現在のジョブを選択。UIコールバック内の履歴例外と起動失敗を処理 |

追加の整合性改善として、環境設定テンプレート3種の許可、Unix実行権限の保持、ソース領域内への梱包出力拒否、コピー／梱包中の元ソース変化の再確認、入力文字列の厳密化、Windows配布ZIPへのLICENSE・NOTICE・日英README同梱も行いました。

### プロセス停止の限界

タイムアウト、出力上限、キャンセル、親終了後のパイプ保持を区別し、待機・後始末に上限を設けました。`PROCESS_OUTPUT_NOT_CLOSED`は不合格です。ただし、親から切り離された孤立プロセスまで必ず終了するOS制御は追加していません。回帰テストで意図的に作成した孤立プロセスは、テスト側で回収します。

## 3. 配布・公開処理の改善

### 正確なソースを配布する

`package.py`は`VERSION`と、コミット済みファイルの正確なblob内容・モードを使用します。固定されたZIPメタデータと非圧縮`ZIP_STORED`により、圧縮ライブラリやチェックアウトの改行差がソースZIPに入りません。Windows／LinuxのCI成果物同士を比較します。

この再現性はDevDX本体のソース配布用です。Windows実行バイナリの再現可能ビルドや、アプリが作る任意の候補ZIPの同一バイト再現は主張しません。Windows配布ZIPには圧縮を使用します。

Gitなしの再梱包では、配布ソースの全ファイルと`SOURCE_MANIFEST.sha256`・`SOURCE_TREE.txt`・`SOURCE_COMMIT.txt`を確認します。変更・削除・追加されたソースを以前のコミットの成果物として再配布しません。変更した場合はGitにコミットしてから梱包します。

### 不完全な公開を成功にしない

公開処理は次の順序です。

1. 両OSのテスト成功を前提に、ローカル成果物とコミット、ファイル別マニフェスト、ZIPのCRC・SHA-256、必要な配布ファイルを照合する。
2. Windows／LinuxのソースZIPが一致すること、mainと版タグがテスト済みコミットを指すことを確認する。
3. ドラフトを作成するか、同じコミットの整合するドラフトに不足ファイルのみを追加する。
4. GitHub上の全3ファイルについて名前・状態・サイズ・SHA-256を確認する。
5. main・タグを再確認して公開し、公開後のリリースを読み戻して照合する。

既存タグ・ファイルは上書きしません。途中アップロード失敗はドラフトに留めます。公開済みリリースの不足・相違・余分なファイルを「既にあるため成功」とは扱いません。mainが先へ進んだ場合も古い実行からの新規公開を抑止します。これはスクリプトの規則であり、GitHub設定のimmutable releases機能を有効にしたという意味ではありません。

## 4. 回帰テストと確認範囲

| 検証 | 実際に確認すること | ローカル確認 |
| --- | --- | --- |
| Desktopビルド | GUIとCoreのコンパイル、依存関係警告 | Linux・.NET 10.0.405、警告0／エラー0 |
| 既存Smoke | 修正ループ、最終レビュー、元ソース保護、quota停止／再試行、上限、停止 | PASS |
| `ArchiveRegression` | 一般ソースと.NET生成物の区別、テンプレート、競合ZIP、CRC、権限、既存検証領域保持、テストルート、キャンセル | PASS |
| `EngineRegression` | テスト／レビュー／ZIP変更の拒否、最終レビューのP2、未完了レビュー、キャンセル境界、基準の固定、同時起動拒否、設定検証 | PASS |
| `ProviderRegression` | 実子プロセスによる長文・UTF-8・CLI引数・構造化応答、即時quota、実行前検査、停止・タイムアウト・出力上限・継承パイプ | PASS |
| `RealBuildRegression` | 実.NETコンパイル→候補化→別展開先でrestore/run→レビュー／最終判定。生成物の除外と手書きソースの保持 | PASS |
| `scripts/test_package.py` | Git blob一致、改行／export属性、再現性、Gitなし再梱包、変更・破損拒否、配布文書、失敗時の出力 | 10件PASS |
| `scripts/test_release.py` | ドラフト公開、途中アップロード再試行、欠落／破損／余分／重複asset、タグ・mainの変化、注釈付きタグ、公開後照合 | 16件PASS、GitHub APIは模擬 |
| GitHub Actions | Windows／Ubuntuで上記を再実行し、配布物を作成・照合する | 対象コミットのActions runを確認 |

C#テストは複数のシナリオ・assertionを含むコンソール型スイートです。Pythonのテスト件数と合算して「総テスト件数」とは表現しません。プロセスの偽CLIと偽AIレビューは、実モデルの推論品質や有料アカウント互換性の証明ではありません。

再実行コマンド：

```text
dotnet build src/DevDX.Desktop/DevDX.Desktop.csproj -c Release
dotnet run --project tests/DevDX.Smoke/DevDX.Smoke.csproj -c Release
python scripts/test_package.py
python scripts/test_release.py
```

.NET 10 SDK、Git、Python 3.11以上を使用します。CIのPythonは3.12です。

## 5. 未検証・未実装の境界

- 認証済みAntigravity／Codexを用いた有料AIの実往復と、Windows実機でのGUI操作・停止・アクセシビリティ確認は未実施です。
- ローカルテストは終了コード基準です。0件検出、全スキップ、網羅不足を自動的に不合格にはできません。テスト用コマンド側で受入基準を実装してください。
- 生ログは保存・別AI転送しません。失敗情報は終了コードが中心であり、原因調査の詳細は外部で確認する必要があります。
- 保護対象は既知のパス規則です。別ディレクトリの設定や特殊なテスト構成、秘密情報の内容検出まで網羅する機構ではありません。
- プロジェクトソースやAI出力は信頼できない入力です。専用VM／非管理者環境が必要で、CLI sandboxや指示文は完全な権限隔離ではありません。
- GitHub／ActionsによるDevDX本体の公開と、アプリ内の開発対象プロジェクト連携は別です。後者、Google Drive／MCP、TestDX、FTPDX／SSHDX／RemoDX／CRM連携は今後の実装です。

## 6. 更新・互換性

DBスキーマと設定recordの構造は維持します。v0.1.0の履歴を消去する必要はありません。ジョブの再実行は保存済みの基準ZIPから新しい試行を開始します。v0.1.1の取込改善や変更した設定を反映するには、元の完全ソースから新規ジョブを作成してください。元フォルダを後から変更しても、旧ジョブの基準を自動更新しません。

## 7. 仕様確認の一次資料

- [Antigravity headless mode](https://antigravity.google/docs/cli/headless/)：stdinのstream-json、1件のuserイベント、resultイベント、EOF後の終了。
- [Antigravity CLI reference](https://antigravity.google/docs/cli/reference/)：各CLIフラグ。
- [Microsoft CreateProcessW](https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-createprocessw)：Windowsのコマンドライン長上限。
- [.NET 10 Process.Windows.cs](https://github.com/dotnet/runtime/blob/v10.0.0/src/libraries/System.Diagnostics.Process/src/System/Diagnostics/Process.Windows.cs)：標準ストリームの既定コードページ。

Codexのレビューフラグは、作業環境の`codex --help`・`codex exec --help`でも確認しました。実アカウントへの認証・課金を伴う動作は、この確認に含みません。

## English summary

v0.1.1 corrects source omission, candidate/test mismatch, protected-test injection, unsafe fixed verification-directory cleanup, long Windows prompts, UTF-8 transport, ambiguous JSON, archive corruption checks, cancellation boundaries, cross-instance execution and distribution provenance. The original suites are retained and expanded with native-process fixtures and an actual .NET build/test-clone pipeline.

Local Linux verification passed the desktop build (zero warnings/errors), all C# suites, 10 packaging tests and 16 offline release tests. The exact commit's Windows/Ubuntu Actions run is the remote build evidence. Publication verifies a draft's exact assets before making it public and reads back the published result. These are repository release capabilities, not product GitHub/Drive integrations.

Paid real-provider runs, physical GUI operation, independent test discovery/coverage, comprehensive secret scanning and guaranteed detached-child termination remain outside the verified scope. Existing v0.1.0 storage is preserved; retries use the saved baseline rather than re-importing edited original source.
