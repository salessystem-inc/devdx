# 開発対象の GitHub CI 設定 / Development-project CI setup

## 日本語

DevDX v0.3.0 は、登録済みのワークフローを候補コミットで実行・確認します。対象プロジェクトのテスト定義と `.github/workflows/` は、開発ジョブを登録する前にメンテナーが用意してください。

### .NET プロジェクトの例

[devdx-ci.yml](./examples/devdx-ci.yml) は、GitHub の Windows／Ubuntu ランナーで .NET 10 ソリューションをビルド・テストする例です。本番用の資格情報、デプロイ処理、書込み権限は含みません。

1. 例を対象リポジトリの `.github/workflows/devdx-ci.yml` へコピーします。
2. `MyApp.sln` を実際の信頼済みソリューションの相対パスへ変更し、テスト失敗時にコマンドが非ゼロで終了することを確認します。Node.js や Python など別の技術では、セットアップとビルド・テスト処理を置き換えてください。
3. CI の変更を確認して基準ブランチへコミットし、そのコミットと一致するソースを DevDX へ登録します。DevDX の開発 AI は、既存の `.github` を変更して CI を弱めることはできません。
4. DevDX で次のように設定します。

| 項目 | 入力例 |
|---|---|
| リポジトリ | `your-owner/your-project` |
| 基準ブランチ | `main` |
| ワークフロー | `.github/workflows/devdx-ci.yml` |
| イベント | `push` または `workflow_dispatch` |
| 必須ジョブの 1 行目 | `build (windows-latest)` |
| 必須ジョブの 2 行目 | `build (ubuntu-latest)` |

ソリューション名や job の `name` を変えた場合は、それに合わせて設定してください。`build` だけでは matrix 展開後の名前と一致しません。例のソリューション名のまま実行すると失敗するため、必ず対象プロジェクトへ合わせてから登録します。

### 起動方法の選択

既定の **push** では、候補ブランチ `devdx/<job-id>/a<attempt>/i<iteration>` の作成によって対象の CI が起動する構成を使います。`push.branches` が `main` だけのワークフローでは起動しません。パスによる除外や job の条件で必須テストがスキップされる場合も、DevDX の合格条件を満たしません。

**workflow_dispatch** では、候補ブランチに対する明示的な起動要求を DevDX が送ります。ワークフローは事前に GitHub に登録され、既定ブランチ上に存在し、`workflow_dispatch` に対応している必要があります。この版は追加の workflow inputs を送らないため、必須入力のない定義にしてください。push と dispatch の両方に対応する例でも、DevDX は設定したイベントの run を確認します。余分な CI 実行を避けたい場合は、選択する方式に合わせてトリガーを整理してください。

PR は人による確認とマージのために作成します。`pull_request` はマージ用コミットをテストする場合があるため、この版の候補 CI ゲートには使いません。PR のマージに別の必須チェックを設定しているリポジトリでは、そのルールも引き続き満たす必要があります。DevDX はリポジトリの保護ルールや PR 用 CI を自動変更しません。

### 認証と実行場所

公式 GitHub CLI の認証を使います。対象リポジトリの読み取り、候補コミット・ブランチ・PR の作成、Actions の結果参照、および dispatch を使用する場合はその実行が許可されたアカウントを用意してください。組織側のポリシーによって追加の承認が必要な場合があります。

この例は GitHub-hosted runner と `contents: read` を使い、checkout の資格情報を残しません。元のプロジェクトにある既存ワークフローの権限・秘密情報・外部処理は、メンテナーが確認してください。DevDX の CI ゲートは、任意のワークフローを隔離する機能ではありません。

## English

DevDX v0.3.0 runs and checks an existing workflow for each candidate commit. Maintainers must prepare trusted tests and `.github/workflows/` before registering a development job.

### .NET example

[devdx-ci.yml](./examples/devdx-ci.yml) builds/tests a .NET 10 solution on GitHub-hosted Windows and Ubuntu runners, with no production credentials, deployment or write permission.

1. Copy it to `.github/workflows/devdx-ci.yml` in the target repository.
2. Replace `MyApp.sln` with the actual trusted solution path. Verify that failing tests produce a nonzero exit. Replace setup/build/test steps for other stacks such as Node.js or Python.
3. Review and commit the CI definition to the base branch, then import matching source into DevDX. The developer AI cannot weaken existing `.github` files.
4. Set workflow `.github/workflows/devdx-ci.yml`, event `push` or `workflow_dispatch`, and required jobs `build (windows-latest)` and `build (ubuntu-latest)`, one per line. Set your repository and base branch explicitly.

If job names change, update the required-job configuration too. Plain `build` does not match expanded matrix names. The placeholder solution must be replaced before this example can run successfully.

### Trigger choice

Default **push** mode relies on CI triggered for `devdx/<job-id>/a<attempt>/i<iteration>` branches. A workflow accepting only `main` will not run. Path filters or job conditions that skip required tests also prevent approval.

**workflow_dispatch** sends an explicit request against the candidate branch. The workflow must already be registered, exist on the repository's default branch and support this event. This release sends no additional workflow inputs, so use a definition without required inputs. If both triggers are enabled, DevDX checks the configured event; remove an unused trigger if you want to avoid extra CI runs.

PRs support human review and merging. `pull_request` may test a synthetic merge commit and is not a candidate gate event in this release. Any separate checks required for merging by repository protection rules still apply. DevDX does not change those rules or PR workflows.

### Authentication and execution

Use official gh authentication with access to read the selected repository, create candidate commits/branches/PRs, read Actions results and dispatch workflows when configured. Organization policies may require additional authorization.

The example uses GitHub-hosted runners, `contents: read` and checkout without persisted credentials. Maintainers must inspect the target's other workflows, permissions, secrets and external operations. The DevDX CI gate does not sandbox arbitrary workflows.
