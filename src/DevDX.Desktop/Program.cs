using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using DevDX.Core;
using System.Text;
using System.Text.Json;

namespace DevDX.Desktop;
internal static class Program
{
    [STAThread] public static void Main(string[] args)=>AppBuilder.Configure<App>().UsePlatformDetect().StartWithClassicDesktopLifetime(args);
}
public sealed class App:Application
{
    public override void Initialize(){Styles.Add(new FluentTheme());RequestedThemeVariant=ThemeVariant.Light;}
    public override void OnFrameworkInitializationCompleted()
    {
        if(ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            try { desktop.MainWindow=new MainWindow(); }
            catch(Exception error)
            {
                desktop.MainWindow=new Window {Title="DevDX",Width=650,Height=240,Content=new TextBlock {Margin=new Thickness(24),TextWrapping=TextWrapping.Wrap,
                    Text="DevDXを起動できません。履歴データ保存先の権限・空き容量を確認し、再起動してください。\nCannot start DevDX. Check job storage permissions and free disk space, then restart.\n"+error.GetType().Name}};
            }
        }
        base.OnFrameworkInitializationCompleted();
    }
}
public sealed class MainWindow:Window
{
    readonly JobStore store=new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"SalesSystem","DevDX"));
    readonly TextBox name=new(){Watermark="FTPDX"};
    readonly TextBox source=new(){Watermark="C:\\Projects\\app or C:\\source.zip"};
    readonly TextBox version=new(){Text="0.1.0"};
    readonly TextBox prompt=new(){AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,MinHeight=110};
    readonly TextBox agy=new(){Watermark="C:\\...\\agy.exe"};
    readonly TextBox codex=new(){Watermark="C:\\...\\codex.exe"};
    readonly TextBox agyModel=new(){Watermark="Provider default"};
    readonly TextBox codexModel=new(){Watermark="Provider default"};
    readonly TextBox test=new(){Watermark="C:\\...\\dotnet.exe"};
    readonly TextBox testArgs=new(){Text="[\"test\"]"};
    readonly TextBox loops=new(){Text="10"};
    readonly TextBox timeout=new(){Text="30"};
    readonly TextBox stagnation=new(){Text="3"};
    readonly ComboBox packageTemplate=new(){SelectedIndex=0,HorizontalAlignment=HorizontalAlignment.Stretch};
    readonly TextBox requiredFiles=new(){AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,MinHeight=70,Watermark="README.md\nLICENSE"};
    readonly CheckBox githubEnabled=new();
    readonly TextBlock githubEnabledText=new(){TextWrapping=TextWrapping.Wrap};
    readonly Expander githubSettingsPanel=new();
    readonly StackPanel githubFields=new(){Spacing=8,IsEnabled=false};
    readonly TextBlock githubHelp=new(){TextWrapping=TextWrapping.Wrap};
    readonly TextBox githubExe=new(){Watermark="C:\\Program Files\\GitHub CLI\\gh.exe"};
    readonly TextBox githubRepository=new(){Watermark="owner/repository"};
    readonly TextBox githubBase=new(){Text="main"};
    readonly TextBox githubWorkflow=new(){Text=".github/workflows/ci.yml"};
    readonly ComboBox githubEvent=new(){ItemsSource=new[]{"push","workflow_dispatch"},SelectedIndex=0,HorizontalAlignment=HorizontalAlignment.Stretch};
    readonly TextBox githubRequiredJobs=new(){AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,MinHeight=70,Watermark="build (windows-latest)\nbuild (ubuntu-latest)"};
    readonly TextBox githubPoll=new(){Text="10"};
    readonly TextBox githubTimeout=new(){Text="30"};
    readonly CheckBox consent=new();
    readonly TextBlock consentText=new(){TextWrapping=TextWrapping.Wrap};
    readonly TextBlock status=new(){TextWrapping=TextWrapping.Wrap};
    readonly TextBlock historyHelp=new(){TextWrapping=TextWrapping.Wrap};
    readonly TextBox savedConfig=new(){IsReadOnly=true,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,MinHeight=100,MaxHeight=260};
    readonly Expander savedPanel=new();
    readonly ListBox jobs=new(){MinHeight=180};
    readonly Button start=new(),resume=new(),restart=new(),stop=new(),theme=new(),language=new(),open=new(),refresh=new();
    readonly TextBlock recoveryHelp=new(){TextWrapping=TextWrapping.Wrap};
    readonly TextBlock qualitySummary=new(){TextWrapping=TextWrapping.Wrap,FontSize=18,FontWeight=FontWeight.SemiBold};
    readonly ListBox findings=new(){MinHeight=120,MaxHeight=250};
    readonly ComboBox findingFilter=new(){SelectedIndex=0,MinWidth=240};
    readonly TextBox findingDetail=new(){IsReadOnly=true,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,MinHeight=120,MaxHeight=340};
    readonly TextBox eventDetail=new(){IsReadOnly=true,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,MinHeight=100,MaxHeight=280};
    readonly Expander findingPanel=new(),eventPanel=new();
    readonly Expander githubEvidencePanel=new();
    readonly TextBox githubEvidence=new(){IsReadOnly=true,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,MinHeight=100,MaxHeight=360};
    readonly TabControl tabs=new();
    readonly TabItem newTab=new(),historyTab=new();
    readonly StackPanel fields=new(){Spacing=8};
    readonly List<(TextBlock Label,string Ja,string En)> labels=[];
    JobRow[] rows=[];CancellationTokenSource? active;string? activeId;bool ja=true,refreshing,refreshingFindings,closed;
    FindingLedger ledger=FindingLedger.Empty;
    TrackedFinding[] visibleFindings=[];
    RecoveryInfo? recovery;
    string? jobStatusCode,jobStatusDetail,jobStatusRendered;
    enum RunMode { New, Resume, Restart }
    string T(string j,string e)=>ja?j:e;
    public MainWindow()
    {
        Title="DevDX "+(typeof(MainWindow).Assembly.GetName().Version?.ToString(3)??"Preview")+" • Preview";Width=1100;Height=850;MinWidth=760;MinHeight=620;
        var layout=new Grid{RowDefinitions=new RowDefinitions("Auto,*,Auto"),Margin=new Thickness(24)};
        var header=new StackPanel{Spacing=8,Margin=new Thickness(0,0,0,12)};
        header.Children.Add(new TextBlock{Text="DevDX",FontSize=32,FontWeight=FontWeight.Bold});
        var top=new StackPanel{Orientation=Orientation.Horizontal,Spacing=8};top.Children.Add(language);top.Children.Add(theme);top.Children.Add(refresh);header.Children.Add(top);layout.Children.Add(header);
        fields.Margin=new Thickness(0,8,12,12);
        Field("プロジェクト名","Project name",name);Field("ソースフォルダ / ZIP（空欄は新規）","Source folder / ZIP (empty = new)",source);
        Field("目標バージョン","Target version",version);Field("開発指示・受入条件","Requirements and acceptance criteria",prompt);
        Field("Antigravity CLI の実行ファイル","Antigravity CLI executable",agy);Field("Gemini モデル（任意）","Gemini model (optional)",agyModel);
        Field("Codex CLI の実行ファイル","Codex CLI executable",codex);Field("Codex モデル（任意）","Codex model (optional)",codexModel);
        Field("承認済みテスト実行ファイル","Approved test executable",test);Field("テスト引数（JSON配列）","Test arguments (JSON array)",testArgs);
        Field("最大ループ数 1–20","Maximum loops 1–20",loops);Field("各処理の制限時間（分）","Per-process timeout (minutes)",timeout);
        Field("改善しない重要指摘で停止する回数 2–10","Unresolved-blocker stagnation limit 2–10",stagnation);
        Field("完全ソース ZIP のテンプレート","Complete source ZIP template",packageTemplate);
        Field("追加の必須ファイル（任意、1 行に相対パスを 1 つ）","Additional required files (optional, one relative path per line)",requiredFiles);
        var githubSettings=new StackPanel{Spacing=10};githubEnabled.Content=githubEnabledText;githubSettings.Children.Add(githubEnabled);githubSettings.Children.Add(githubHelp);githubSettings.Children.Add(githubFields);
        Field("GitHub CLI の実行ファイル","GitHub CLI executable",githubExe,githubFields);
        Field("GitHub リポジトリ（owner/repository）","GitHub repository (owner/repository)",githubRepository,githubFields);
        Field("基準ブランチ","Base branch",githubBase,githubFields);
        Field("CI ワークフロー（.github/workflows/ 内のパス）","CI workflow (path under .github/workflows/)",githubWorkflow,githubFields);
        Field("CI の起動イベント","CI trigger event",githubEvent,githubFields);
        Field("必須 CI ジョブ名（完全一致、1 行に 1 つ）","Required CI job names (exact names, one per line)",githubRequiredJobs,githubFields);
        Field("CI 確認間隔（秒）","CI polling interval (seconds)",githubPoll,githubFields);
        Field("CI 待機の制限時間（分）","CI wait timeout (minutes)",githubTimeout,githubFields);
        githubSettingsPanel.Content=githubSettings;fields.Children.Add(githubSettingsPanel);
        githubEnabled.PropertyChanged+=(_,e)=>{if(e.Property.Name=="IsChecked")githubFields.IsEnabled=githubEnabled.IsChecked==true;};
        newTab.Content=new ScrollViewer{Content=fields};
        var history=new StackPanel{Spacing=12,Margin=new Thickness(0,8,12,12)};
        history.Children.Add(historyHelp);jobs.MaxHeight=230;history.Children.Add(jobs);history.Children.Add(recoveryHelp);history.Children.Add(qualitySummary);
        history.Children.Add(findingFilter);history.Children.Add(findings);findingPanel.Content=findingDetail;findingPanel.IsExpanded=true;history.Children.Add(findingPanel);
        githubEvidencePanel.Content=githubEvidence;githubEvidencePanel.IsExpanded=true;history.Children.Add(githubEvidencePanel);
        eventPanel.Content=eventDetail;history.Children.Add(eventPanel);savedPanel.Content=savedConfig;history.Children.Add(savedPanel);
        historyTab.Content=new ScrollViewer{Content=history};tabs.ItemsSource=new[]{newTab,historyTab};tabs.SelectedIndex=0;Grid.SetRow(tabs,1);layout.Children.Add(tabs);
        var footer=new StackPanel{Spacing=8,Margin=new Thickness(0,12,0,0)};status.MaxHeight=90;footer.Children.Add(status);consent.Content=consentText;footer.Children.Add(consent);
        var actions=new WrapPanel{Orientation=Orientation.Horizontal};foreach(var b in new[]{start,resume,restart,stop,open}){b.Margin=new Thickness(0,0,8,8);actions.Children.Add(b);}footer.Children.Add(actions);
        Grid.SetRow(footer,2);layout.Children.Add(footer);Content=layout;
        start.Click+=async(_,_)=>await Execute(RunMode.New);resume.Click+=async(_,_)=>await Execute(RunMode.Resume);restart.Click+=async(_,_)=>await Execute(RunMode.Restart);stop.Click+=(_,_)=>active?.Cancel();
        refresh.Click+=(_,_)=>RefreshHistory();
        open.Click+=(_,_)=>{try{if(jobs.SelectedIndex>=0&&jobs.SelectedIndex<rows.Length)System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(store.JobPath(rows[jobs.SelectedIndex].Id)){UseShellExecute=true});}catch{status.Text=T("フォルダを開けません","Cannot open folder");}};
        language.Click+=(_,_)=>
        {
            var translateStatus=jobStatusCode!=null&&status.Text==jobStatusRendered;
            ja=!ja;Localize();if(Refresh()&&translateStatus)SetJobStatus(jobStatusCode!,jobStatusDetail??"");
        };
        theme.Click+=(_,_)=>{if(Application.Current is{} a)a.RequestedThemeVariant=a.RequestedThemeVariant==ThemeVariant.Dark?ThemeVariant.Light:ThemeVariant.Dark;};
        jobs.SelectionChanged+=(_,_)=>{if(!refreshing){ShowSavedConfig();ShowQuality();SetBusy(active!=null);}};
        findingFilter.SelectionChanged+=(_,_)=>{if(!refreshingFindings)ShowFindings();};
        findings.SelectionChanged+=(_,_)=>{if(!refreshingFindings)ShowFindingDetail();};
        Closing+=(_,e)=>{if(active!=null){e.Cancel=true;active.Cancel();status.Text=T("停止処理中です。停止完了後に閉じてください。","Stopping. Close after the job has stopped.");}};
        Closed+=(_,_)=>closed=true;
        Localize();RefreshHistory();SetBusy(false);
    }
    void Field(string j,string e,Control c,StackPanel? panel=null){var label=new TextBlock{FontWeight=FontWeight.SemiBold,TextWrapping=TextWrapping.Wrap};labels.Add((label,j,e));(panel??fields).Children.Add(label);(panel??fields).Children.Add(c);}
    void Localize()
    {
        foreach(var l in labels)l.Label.Text=T(l.Ja,l.En);
        language.Content=T("English","日本語");theme.Content=T("テーマ切替","Toggle theme");refresh.Content=T("履歴更新","Refresh history");
        newTab.Header=T("新規ジョブ","New job");historyTab.Header=T("ジョブ・品質","Jobs and quality");
        start.Content=T("新規実行","Start new job");resume.Content=T("中断地点から再開","Resume checkpoint");restart.Content=T("基準版から再試行","Restart from baseline");stop.Content=T("停止","Stop");open.Content=T("成果物フォルダ","Artifacts");
        agyModel.Watermark=codexModel.Watermark=T("CLI の既定値","Provider default");
        consentText.Text=T("専用 VM / アカウントで、信頼済みソース・テストの実行と AI への送信を承認します。","I authorize trusted source, test execution and AI transfer in a dedicated VM/account.");
        historyHelp.Text=T("再開は保存済みの工程・成果物と外部処理の状態を照合し、未完了の工程から進みます。基準版からの再試行は新しい試行を開始します。どちらも保存済み設定を使用します。入力欄の変更は既存ジョブに反映されません。","Resume checks saved stages/artifacts and external-operation state before continuing unfinished stages. Restart begins a new attempt from the saved baseline. Both use saved settings; form edits do not change existing jobs.");
        savedPanel.Header=T("選択ジョブの保存済み設定","Selected job's saved settings");findingPanel.Header=T("選択指摘の詳細・履歴","Selected finding and history");eventPanel.Header=T("ジョブの工程履歴","Job stage history");
        githubSettingsPanel.Header=T("GitHub・Actions 連携（任意）","GitHub and Actions integration (optional)");
        githubEnabledText.Text=T("GitHub 連携を有効にし、指定リポジトリへの候補ソース送信・専用ブランチ・PR 作成・CI 起動を承認します。","Enable GitHub integration and authorize uploading candidates, creating dedicated branches and pull requests, and triggering CI in the selected repository.");
        githubHelp.Text=T("公式 gh CLI で事前にログインしてください。基準ソースは指定ブランチの内容と一致させます。必須ジョブには matrix 展開後の名前を指定します。候補ごとに別ブランチ・PR を作成し、main へのマージ・公開・デプロイは行いません。","Sign in with the official gh CLI first. Source must match the selected base branch. Use expanded matrix job names for required checks. Each candidate gets its own branch and PR; the app does not merge to main, publish or deploy.");
        githubEvidencePanel.Header=T("GitHub 候補・CI の確認結果","GitHub candidate and CI evidence");
        var template=Math.Max(0,packageTemplate.SelectedIndex);
        packageTemplate.ItemsSource=new[]{T("標準（ソース＋梱包情報）","Standard (source + metadata)"),T("OSS（README.md / LICENSE / VERSION / CHANGELOG.md 必須）","OSS (requires README.md / LICENSE / VERSION / CHANGELOG.md)")};packageTemplate.SelectedIndex=template;
        var filter=Math.Max(0,findingFilter.SelectedIndex);refreshingFindings=true;
        try{findingFilter.ItemsSource=new[]{T("未解決の指摘（P0〜P3）","Unresolved findings (P0–P3)"),T("未解決の重要指摘（P0〜P2）","Unresolved blockers (P0–P2)"),T("すべて（解決確認済みを含む）","All (including verified fixes)")};findingFilter.SelectedIndex=filter;}
        finally{refreshingFindings=false;}
    }
    string StatusName(string value)=>value switch
    {
        "DRAFT"=>T("未実行","Draft"),"IMPORT"=>T("ソース取込","Importing"),"PROBE"=>T("CLI 確認","Checking CLIs"),
        "DEVELOP"=>T("開発・修正","Developing"),"PACKAGE"=>T("ソース梱包","Packaging"),"LOCAL_VERIFY"=>T("ローカルテスト","Local tests"),
        "REVIEW"=>T("独立レビュー","Independent review"),"FINAL_REVIEW"=>T("最終レビュー","Final review"),"FIX_REQUIRED"=>T("修正待ち","Repair required"),
        "GITHUB_BASELINE"=>T("GitHub 基準版確認","Checking GitHub baseline"),"GITHUB_PREPARE"=>T("GitHub コミット固定","Freezing GitHub commit"),"GITHUB_FREEZE"=>T("GitHub コミット固定","Freezing GitHub commit"),
        "GITHUB_PUBLISH"=>T("専用ブランチ・PR 作成","Creating branch and PR"),"GITHUB_CI"=>T("GitHub Actions 確認","Checking GitHub Actions"),
        "GITHUB_FINAL_VERIFY"=>T("GitHub 最終状態確認","Rechecking GitHub before approval"),
        "PAUSED_GITHUB_AUTH"=>T("GitHub 認証待ち","GitHub authentication required"),"PAUSED_GITHUB_QUOTA"=>T("GitHub 利用制限待ち","GitHub rate-limit pause"),
        "PAUSED_GITHUB_OFFLINE"=>T("GitHub 接続待ち","GitHub connection pause"),"PAUSED_GITHUB_TIMEOUT"=>T("CI 待機時間の上限","CI wait timeout"),
        "PAUSED_GITHUB_UNCERTAIN"=>T("GitHub 処理結果の確認待ち","GitHub operation needs reconciliation"),
        "PAUSED_GITHUB_CHANGED"=>T("GitHub の最新状態を再確認してください","Recheck the latest GitHub state"),
        "BLOCKED_GITHUB_PERMISSION"=>T("GitHub 権限不足","GitHub permission required"),"BLOCKED_GITHUB_BASELINE"=>T("GitHub 基準ソースの不一致","GitHub baseline mismatch"),
        "BLOCKED_GITHUB_BASE_CHANGED"=>T("GitHub 基準ブランチの変更を検出","GitHub base branch changed"),"BLOCKED_GITHUB_BRANCH_CHANGED"=>T("候補ブランチの変更を検出","Candidate branch changed"),
        "BLOCKED_GITHUB_PR_CHANGED"=>T("候補 PR の変更を検出","Candidate PR changed"),"BLOCKED_GITHUB_WORKFLOW"=>T("CI ワークフローを確認してください","Check CI workflow configuration"),
        "BLOCKED_GITHUB_RESPONSE"=>T("GitHub 応答を検証できません","Invalid GitHub response"),"BLOCKED_GITHUB_STATE"=>T("GitHub 保存状態の不一致","GitHub state mismatch"),
        "BLOCKED_GITHUB_EVIDENCE"=>T("GitHub CI 証跡の不一致","GitHub CI evidence mismatch"),"BLOCKED_GITHUB_SOURCE_CHANGED"=>T("GitHub 候補ソースの変更を検出","GitHub candidate source changed"),
        "BLOCKED_GITHUB_TREE_LIMIT"=>T("GitHub ファイル一覧の上限","GitHub tree limit"),"BLOCKED_GITHUB_FILE_LIMIT"=>T("GitHub 連携のファイル上限","GitHub file limit"),
        "BLOCKED_GITHUB_UNSUPPORTED_FILE"=>T("GitHub 連携の対象外ファイル","Unsupported GitHub source file"),"BLOCKED_GITHUB_REQUEST"=>T("GitHub 操作を確認してください","Check the GitHub operation"),
        "BLOCKED_GITHUB_PAGE_LIMIT"=>T("GitHub 一覧取得の上限","GitHub result limit"),"BLOCKED_GITHUB_RUN_MISMATCH"=>T("CI の対象・試行の不一致","CI identity or attempt mismatch"),
        "APPROVAL_REQUIRED"=>T("承認待ち候補","Candidate awaiting approval"),"PAUSED"=>T("停止中","Paused"),"PAUSED_AUTH"=>T("認証待ち","Authentication required"),
        "PAUSED_QUOTA"=>T("利用枠待ち","Quota pause"),"RECOVERY_REQUIRED"=>T("復旧待ち","Recovery required"),"INTERRUPTED"=>T("中断・復旧待ち","Interrupted"),
        "PAUSED_RECOVERY"=>T("復旧待ち","Recovery required"),"RECOVERING"=>T("復旧・整合性照合","Verifying recovery"),"DECIDE"=>T("品質ゲート判定","Evaluating gates"),"COMPLETE"=>T("検証完了","Verification complete"),
        "BLOCKED_POLICY"=>T("保護対象の変更で停止","Protected-file change"),"BLOCKED_STAGNATION"=>T("改善がないため停止","Stagnation limit"),
        "BLOCKED_INTEGRITY"=>T("整合性の不一致で停止","Integrity mismatch"),
        "BLOCKED_LIMIT"=>T("ループ上限で停止","Loop limit"),"BLOCKED_REVIEW_SIZE"=>T("レビュー容量の上限で停止","Review size limit"),
        "FAILED"=>T("処理失敗","Failed"),"FAILED_INFRA"=>T("実行環境の問題","Infrastructure failure"),
        "OPEN"=>T("未解決","Open"),"FIX_CLAIMED"=>T("修正工程完了・確認待ち","Repair awaiting verification"),"VERIFIED_FIXED"=>T("解決確認済み","Verified fixed"),_=>value
    };
    string DisplayState(string value)=>StatusName(value)==value?value:StatusName(value)+" ["+value+"]";
    void SetJobStatus(string code,string detail)
    {
        jobStatusCode=code;jobStatusDetail=detail;
        jobStatusRendered=DisplayState(code)+(detail.Length>0?" — "+detail:"");status.Text=jobStatusRendered;
    }
    string RecoveryDetail(RecoveryInfo info)
    {
        if(info.CanResume&&info.Phase.StartsWith("GITHUB_",StringComparison.Ordinal))
            return T("保存済みの候補・PR・CI の識別子と GitHub の状態を照合して再開します。結果未確定の CI 起動を確認せず再送しません。","Resume reconciles saved candidate, PR and CI identifiers with GitHub. An uncertain CI trigger is not blindly resent.");
        if(ja)return info.Detail;
        return info.Detail switch
        {
            "保存済みの再開地点はありません。基準版から再試行できます。"=>"No saved checkpoint. You can restart from the baseline.",
            "この候補は全ゲートを通過しています。"=>"This candidate has passed all gates.",
            "停止理由を確認してください。再試行は基準版から新しい試行を開始します。"=>"Inspect the stop reason. Restart begins a new attempt from the baseline.",
            "保存済みの成果物を照合し、未完了の工程から再開します。"=>"Saved artifacts will be checked before resuming the next unfinished stage.",
            "保存された再開情報が不正です。自動で成功扱いや再実行はしません。"=>"The saved checkpoint is invalid. It cannot be treated as success or replayed automatically.",
            "試行番号と保存済みの再開情報が一致しません。保存領域を確認してください。"=>"The attempt number does not match the saved checkpoint. Inspect the job storage before continuing.",
            _ when info.Detail.StartsWith("前回の ",StringComparison.Ordinal)=>"The previous operation has no committed result. Partial work is discarded and the stage runs in a fresh workspace.",
            _=>info.Detail
        };
    }
    JobRow? SelectedJob=>jobs.SelectedIndex>=0&&jobs.SelectedIndex<rows.Length?rows[jobs.SelectedIndex]:null;
    static bool RunningState(string value)=>value is "IMPORT" or "PROBE" or "DEVELOP" or "PACKAGE" or "LOCAL_VERIFY" or "REVIEW" or "FINAL_REVIEW" or "FIX_REQUIRED" or "RECOVERING" or "DECIDE" or "GITHUB_BASELINE" or "GITHUB_PREPARE" or "GITHUB_FREEZE" or "GITHUB_PUBLISH" or "GITHUB_CI" or "GITHUB_FINAL_VERIFY";
    static string LocalTime(string value)=>DateTimeOffset.TryParse(value,out var time)?time.ToLocalTime().ToString("yyyy/MM/dd HH:mm:ss zzz"):value;
    void RefreshHistory()
    {
        try{var count=store.RecoverInterrupted();if(count>0)status.Text=T($"中断された {count} 件のジョブを復旧待ちにしました。ジョブを選んで再開してください。",$"Marked {count} interrupted jobs for recovery. Select a job to resume.");}
        catch(Exception error){status.Text=T("復旧状態を確認できません: ","Cannot inspect recovery state: ")+error.GetType().Name;}
        Refresh();
    }
    bool Refresh(string? selectId=null)
    {
        if(closed)return false;
        var selected=selectId??(jobs.SelectedIndex>=0&&jobs.SelectedIndex<rows.Length?rows[jobs.SelectedIndex].Id:null);
        try
        {
            var latest=store.List();refreshing=true;rows=latest;
            jobs.ItemsSource=rows.Select(r=>r.Name+" | "+DisplayState(r.Status)+" | #"+r.Attempt+" | "+r.Detail).ToArray();
            var index=Array.FindIndex(rows,r=>r.Id==selected);jobs.SelectedIndex=index>=0?index:rows.Length>0?0:-1;
        }
        catch(Exception error){status.Text=T("履歴を更新できません: ","Cannot refresh history: ")+error.GetType().Name;return false;}
        finally{refreshing=false;}
        ShowSavedConfig();ShowQuality();SetBusy(active!=null);return true;
    }
    void ShowSavedConfig()
    {
        if(jobs.SelectedIndex<0||jobs.SelectedIndex>=rows.Length){savedConfig.Text="";return;}
        try
        {
            var c=store.Config(rows[jobs.SelectedIndex].Id);
            savedConfig.Text=T("名前: ","Name: ")+c.Name+"\n"+T("元ソース: ","Original source: ")+c.Source+"\n"+T("目標版: ","Target: ")+c.Version+
                "\nAntigravity: "+c.Agy+"\nGemini model: "+c.AgyModel+"\nCodex: "+c.Codex+"\nCodex model: "+c.CodexModel+
                "\n"+T("テスト: ","Test: ")+c.TestExe+"\n"+JsonSerializer.Serialize(c.TestArgs)+"\n"+
                T("最大ループ / 制限時間（分）/ 停滞上限: ","Max loops / timeout (minutes) / stagnation limit: ")+c.MaxLoops+" / "+c.TimeoutMinutes+" / "+c.StagnationLimit+
                "\n"+T("梱包テンプレート: ","Package template: ")+c.PackageTemplate+"\n"+T("追加の必須ファイル: ","Additional required files: ")+JsonSerializer.Serialize(c.RequiredFiles??[])+"\n"+T("開発指示: ","Requirements: ")+c.Prompt;
            savedConfig.Text+="\n\n"+T("GitHub 連携: ","GitHub integration: ")+(c.GitHub is null?T("無効","Disabled"):T("有効（専用ブランチ・PR・CI の実行を承認済み）","Enabled (dedicated branches, PRs and CI authorized)"));
            if(c.GitHub is {} g)savedConfig.Text+="\n"+g.Repository+"\n"+T("基準ブランチ: ","Base branch: ")+g.BaseBranch+"\n"+T("ワークフロー: ","Workflow: ")+g.Workflow+"\n"+T("イベント: ","Event: ")+g.Event+"\n"+T("必須ジョブ: ","Required jobs: ")+string.Join(", ",g.RequiredJobs)+"\ngh: "+g.GhExe+"\n"+T("確認間隔（秒）/ 待機上限（分）: ","Polling (seconds) / timeout (minutes): ")+g.PollSeconds+" / "+g.TimeoutMinutes;
        }
        catch(Exception error){savedConfig.Text=T("設定を読み込めません: ","Cannot read saved settings: ")+error.GetType().Name;}
    }
    void ShowQuality()
    {
        var row=SelectedJob;recovery=null;ledger=FindingLedger.Empty;
        if(row is null)
        {
            eventDetail.Text="";githubEvidence.Text="";recoveryHelp.Text=T("ジョブを選択してください。","Select a job.");
            qualitySummary.Text=T("指摘情報なし","No finding information");ShowFindings();return;
        }
        try
        {
            recovery=store.Recovery(row.Id);
            var detail=row.Status=="APPROVAL_REQUIRED"&&recovery.Phase.Length==0?
                T("保存済みの承認待ち候補です。v0.2 の再開情報はありません。","A saved candidate awaits approval; it has no v0.2 checkpoint."):RecoveryDetail(recovery);
            recoveryHelp.Text=T("保存済み工程: ","Saved stage: ")+(recovery.Phase.Length==0?"—":DisplayState(recovery.Phase))+"\n"+detail+"\n"+
                (RunningState(row.Status)?T("ジョブは実行中です。再開操作は停止・中断後に行えます。","The job is running. Resume becomes available after it pauses or is interrupted."):
                    recovery.CanResume?T("再開時に保存済み成果物と工程の状態を照合します。","Saved artifacts and stage state are checked on resume."):
                    row.Status=="APPROVAL_REQUIRED"?T("承認待ち候補です。成果物と証跡を確認してください。","This candidate awaits approval. Inspect its artifacts and evidence."):
                    T("この状態では中断地点から再開できません。旧版のジョブなどは、保存済み基準版から再試行できます。","Checkpoint resume is unavailable in this state. Legacy jobs can be restarted from the saved baseline."));
        }
        catch(Exception error){recoveryHelp.Text=T("復旧情報を読み込めません: ","Cannot read recovery information: ")+error.GetType().Name;}
        try
        {
            ledger=store.Ledger(row.Id);var unresolved=ledger.Findings.Where(x=>x.Status!=FindingTracker.VerifiedFixed).ToArray();
            qualitySummary.Text=(ledger.Receipts?.Length??0)==0&&ledger.Findings.Length==0?
                T("レビュー結果は未記録です（v0.2 の指摘管理）。","No review results are recorded in the v0.2 finding ledger."):
                T("未解決  ","Unresolved  ")+string.Join("  /  ",new[]{"P0","P1","P2","P3"}.Select(severity=>severity+": "+unresolved.Count(x=>x.Severity==severity)))+
                T("   ·   解決確認済み: ","   ·   Verified fixed: ")+ledger.Findings.Count(x=>x.Status==FindingTracker.VerifiedFixed);
        }
        catch(Exception error){qualitySummary.Text=T("品質情報を読み込めません: ","Cannot read quality information: ")+error.GetType().Name;}
        ShowFindings();
        ShowGitHubEvidence(row.Id);
        try
        {
            var events=store.Events(row.Id);
            eventDetail.Text=(events.Length>200?T("直近 200 件を表示します。\n","Showing the latest 200 events.\n"):"")+
                string.Join("\n\n",events.OrderByDescending(x=>x.Sequence).Take(200).Select(x=>LocalTime(x.Time)+"  "+DisplayState(x.Status)+"\n"+x.Detail));
        }
        catch(Exception error){eventDetail.Text=T("工程履歴を読み込めません: ","Cannot read stage history: ")+error.GetType().Name;}
    }
    void ShowGitHubEvidence(string id)
    {
        try
        {
            var c=store.Config(id);
            if(c.GitHub is null){githubEvidence.Text=T("このジョブはローカル開発です。GitHub 連携は設定されていません。","This is a local development job; GitHub integration is not configured.");return;}
            var cp=store.Checkpoint(id);
            var text=new StringBuilder();text.AppendLine(c.GitHub.Repository+" | "+c.GitHub.BaseBranch);text.AppendLine(c.GitHub.Workflow+" | "+c.GitHub.Event);
            text.AppendLine(T("必須ジョブ: ","Required jobs: ")+string.Join(", ",c.GitHub.RequiredJobs));
            if(cp?.GitHub is null)text.AppendLine(T("GitHub 候補はまだ固定されていません。","No GitHub candidate has been frozen yet."));
            else
            {
                var candidate=cp.GitHub;text.AppendLine();text.AppendLine(T("候補コミット: ","Candidate commit: ")+candidate.CommitSha);
                text.AppendLine(T("基準コミット: ","Base commit: ")+candidate.BaseSha);text.AppendLine(T("専用ブランチ: ","Dedicated branch: ")+candidate.Branch);
                text.AppendLine(T("ソースの SHA-256: ","Source SHA-256: ")+candidate.SourceSha256);
                text.AppendLine(T("ブランチ作成: ","Branch creation: ")+candidate.PublishState+" / PR: "+candidate.PullRequestState);
                if(!string.IsNullOrWhiteSpace(candidate.PullRequestUrl))text.AppendLine(candidate.PullRequestUrl);
                text.AppendLine(T("CI 起動: ","CI trigger: ")+candidate.Event+" / "+candidate.DispatchState);
            }
            if(cp?.GitHubCi is null)text.AppendLine(T("CI 結果は未記録です。未実行・確認待ちは合格になりません。","No CI result is recorded; unexecuted or pending checks do not pass."));
            else
            {
                var ci=cp.GitHubCi;text.AppendLine();text.AppendLine(T("CI 判定: ","CI gate: ")+(ci.Passed?T("成功","Passed"):T("不合格","Not passed")));
                text.AppendLine(T("CI 対象コミット: ","CI commit: ")+ci.CommitSha);text.AppendLine("Run "+ci.RunId+" / "+T("試行 ","attempt ")+ci.RunAttempt+" | "+ci.Status+" / "+ci.Conclusion);
                text.AppendLine(ci.RunUrl);text.AppendLine(T("確認時刻: ","Checked: ")+LocalTime(ci.CheckedAt));
                text.AppendLine(T("ジョブ結果","Job results"));foreach(var job in ci.Jobs)text.AppendLine("• "+job.Name+" | "+job.Status+" / "+job.Conclusion);
                if(!string.IsNullOrWhiteSpace(ci.Summary))text.AppendLine(ci.Summary);
            }
            githubEvidence.Text=text.ToString();
        }
        catch(Exception error){githubEvidence.Text=T("GitHub の確認結果を読み込めません: ","Cannot read GitHub evidence: ")+error.GetType().Name;}
    }
    void ShowFindings()
    {
        var selectedId=findings.SelectedIndex>=0&&findings.SelectedIndex<visibleFindings.Length?visibleFindings[findings.SelectedIndex].Id:null;
        var list=ledger.Findings.AsEnumerable();
        if(findingFilter.SelectedIndex!=2)list=list.Where(x=>x.Status!=FindingTracker.VerifiedFixed);
        if(findingFilter.SelectedIndex==1)list=list.Where(x=>x.Severity!="P3");
        visibleFindings=list.OrderBy(x=>x.Severity,StringComparer.Ordinal).ThenBy(x=>x.Id,StringComparer.Ordinal).ToArray();refreshingFindings=true;
        try
        {
            findings.ItemsSource=visibleFindings.Select(x=>x.Id+" | "+x.Severity+" | "+StatusName(x.Status)+" | "+x.Title).ToArray();
            var index=Array.FindIndex(visibleFindings,x=>x.Id==selectedId);findings.SelectedIndex=index>=0?index:visibleFindings.Length>0?0:-1;
        }
        finally{refreshingFindings=false;}
        ShowFindingDetail();
    }
    void ShowFindingDetail()
    {
        if(findings.SelectedIndex<0||findings.SelectedIndex>=visibleFindings.Length)
        {
            findingDetail.Text=T("表示条件に合う指摘はありません。未実行や未確認の工程は、指摘 0 件でも合格にはなりません。","No findings match this filter. Zero findings do not pass unexecuted or unverified stages.");return;
        }
        var finding=visibleFindings[findings.SelectedIndex];var text=new StringBuilder();
        text.AppendLine(finding.Id+" | "+finding.Severity+" | "+DisplayState(finding.Status));text.AppendLine(finding.Title);text.AppendLine(finding.Path);text.AppendLine();text.AppendLine(finding.Evidence);
        text.AppendLine();text.AppendLine(T("初回候補: ","First candidate: ")+finding.FirstCandidate);text.AppendLine(T("最終候補: ","Last candidate: ")+finding.LastCandidate);
        text.AppendLine(T("初回 / 最終ループ: ","First / last iteration: ")+finding.FirstIteration+" / "+finding.LastIteration);
        text.AppendLine(T("未解決の継続回数: ","Unresolved iterations: ")+finding.UnresolvedIterations);
        var entries=ledger.History.Where(x=>x.Id==finding.Id).ToArray();text.AppendLine();text.AppendLine(T("履歴（新しい順）","History (newest first)"));
        if(entries.Length>50)text.AppendLine(T("直近 50 件を表示します。全履歴はジョブの保存データに保持されています。","Showing the latest 50 entries; the job's persisted data retains the full history."));
        foreach(var entry in entries.TakeLast(50).Reverse())
        {
            text.AppendLine("#"+entry.Iteration+" "+DisplayState(entry.Stage)+" | "+StatusName(entry.FromStatus)+" → "+StatusName(entry.ToStatus));
            text.AppendLine(entry.Evidence);text.AppendLine(entry.Candidate);text.AppendLine();
        }
        findingDetail.Text=text.ToString();
    }
    void SetBusy(bool busy)
    {
        var selected=SelectedJob;var idle=selected!=null&&!RunningState(selected.Status)&&selected.Status!="APPROVAL_REQUIRED";
        start.IsEnabled=!busy;resume.IsEnabled=!busy&&idle&&recovery?.CanResume==true;
        restart.IsEnabled=!busy&&idle;
        stop.IsEnabled=busy;jobs.IsEnabled=!busy;fields.IsEnabled=!busy;refresh.IsEnabled=!busy;open.IsEnabled=selected!=null;
    }
    static void Preflight(JobConfig c){JobStore.Validate(c);ProcessRunner.ValidateExecutable(c.Agy);ProcessRunner.ValidateExecutable(c.Codex);ProcessRunner.ValidateExecutable(c.TestExe);if(c.GitHub is {} g)ProcessRunner.ValidateExecutable(g.GhExe);}
    async Task Execute(RunMode mode)
    {
        if(active!=null)return;
        if(consent.IsChecked!=true){status.Text=T("安全な専用環境と送信を承認してください","Confirm isolated environment and AI transfer");return;}
        string id;
        try
        {
            if(mode!=RunMode.New)
            {
                if(jobs.SelectedIndex<0||jobs.SelectedIndex>=rows.Length)return;
                id=rows[jobs.SelectedIndex].Id;
                // Resume may only need a reviewer, or no external process at all. The engine
                // validates the saved phase and probes each CLI before its next actual use.
                if(mode==RunMode.Resume)JobStore.Validate(store.Config(id));
                else Preflight(store.Config(id));
            }
            else
            {
                var c=new JobConfig(name.Text??"",source.Text??"",version.Text??"",prompt.Text??"",agy.Text??"",codex.Text??"",test.Text??"",JsonSerializer.Deserialize<string[]>(testArgs.Text??"[]")??[],int.Parse(loops.Text??""),int.Parse(timeout.Text??""),agyModel.Text??"",codexModel.Text??"",
                    packageTemplate.SelectedIndex==1?"oss":"standard",(requiredFiles.Text??"").Split('\n').Select(x=>x.Trim()).Where(x=>x.Length>0).ToArray(),int.Parse(stagnation.Text??""),
                    GitHub:githubEnabled.IsChecked==true?new GitHubOptions((githubRepository.Text??"").Trim(),(githubBase.Text??"").Trim(),(githubWorkflow.Text??"").Trim(),(githubRequiredJobs.Text??"").Split('\n').Select(x=>x.Trim()).Where(x=>x.Length>0).ToArray(),(githubExe.Text??"").Trim(),githubEvent.SelectedIndex==1?"workflow_dispatch":"push",int.Parse(githubPoll.Text??""),int.Parse(githubTimeout.Text??"")):null);
                Preflight(c);id=store.Create(c);
            }
        }
        catch(Exception e){status.Text=e.Message;return;}
        tabs.SelectedItem=historyTab;Refresh(id);
        using var cts=new CancellationTokenSource();active=cts;activeId=id;SetBusy(true);var failed=false;
        try
        {
            var engine=new Engine(store);
            void Notify(string message)=>Dispatcher.UIThread.Post(()=>{if(closed||activeId!=id)return;var parts=message.Split(" — ",2,StringSplitOptions.None);SetJobStatus(parts[0],parts.Length>1?parts[1]:"");Refresh(id);});
            await Task.Run(()=>mode==RunMode.Resume?engine.Resume(id,Notify,cts.Token):engine.Run(id,Notify,cts.Token));
        }
        catch(Exception e){failed=true;status.Text=e.GetType().Name+": "+e.Message;}
        finally
        {
            active=null;activeId=null;
            if(Refresh(id)&&!failed&&jobs.SelectedIndex>=0&&jobs.SelectedIndex<rows.Length){var row=rows[jobs.SelectedIndex];SetJobStatus(row.Status,row.Detail);}
            SetBusy(false);
        }
    }
}
