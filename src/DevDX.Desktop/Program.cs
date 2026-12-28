using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using DevDX.Core;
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
    readonly CheckBox consent=new();
    readonly TextBlock status=new(){TextWrapping=TextWrapping.Wrap};
    readonly TextBlock historyHelp=new(){TextWrapping=TextWrapping.Wrap};
    readonly TextBox savedConfig=new(){IsReadOnly=true,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,MinHeight=100,MaxHeight=260};
    readonly Expander savedPanel=new();
    readonly ListBox jobs=new(){MinHeight=180};
    readonly Button start=new(),resume=new(),stop=new(),theme=new(),language=new(),open=new();
    readonly StackPanel fields=new(){Spacing=8};
    readonly List<(TextBlock Label,string Ja,string En)> labels=[];
    JobRow[] rows=[];CancellationTokenSource? active;string? activeId;bool ja=true,refreshing,closed;
    string T(string j,string e)=>ja?j:e;
    public MainWindow()
    {
        Title="DevDX "+(typeof(MainWindow).Assembly.GetName().Version?.ToString(3)??"Preview")+" • Preview";Width=1050;Height=790;MinWidth=700;MinHeight=500;
        var panel=new StackPanel{Spacing=12,Margin=new Thickness(24)};
        panel.Children.Add(new TextBlock{Text="DevDX",FontSize=32,FontWeight=FontWeight.Bold});
        var top=new StackPanel{Orientation=Orientation.Horizontal,Spacing=8};top.Children.Add(language);top.Children.Add(theme);panel.Children.Add(top);
        panel.Children.Add(fields);
        Field("プロジェクト名","Project name",name);Field("ソースフォルダ / ZIP（空欄は新規）","Source folder / ZIP (empty = new)",source);
        Field("目標バージョン","Target version",version);Field("開発指示・受入条件","Requirements and acceptance criteria",prompt);
        Field("Antigravity CLI の実行ファイル","Antigravity CLI executable",agy);Field("Gemini モデル（任意）","Gemini model (optional)",agyModel);
        Field("Codex CLI の実行ファイル","Codex CLI executable",codex);Field("Codex モデル（任意）","Codex model (optional)",codexModel);
        Field("承認済みテスト実行ファイル","Approved test executable",test);Field("テスト引数（JSON配列）","Test arguments (JSON array)",testArgs);
        Field("最大ループ数 1–20","Maximum loops 1–20",loops);Field("各処理の制限時間（分）","Per-process timeout (minutes)",timeout);
        fields.Children.Add(consent);
        var actions=new WrapPanel{Orientation=Orientation.Horizontal};foreach(var b in new[]{start,resume,stop,open}){b.Margin=new Thickness(0,0,8,8);actions.Children.Add(b);}panel.Children.Add(actions);
        panel.Children.Add(status);panel.Children.Add(historyHelp);panel.Children.Add(jobs);savedPanel.Content=savedConfig;panel.Children.Add(savedPanel);Content=new ScrollViewer{Content=panel};
        start.Click+=async(_,_)=>await Execute(false);resume.Click+=async(_,_)=>await Execute(true);stop.Click+=(_,_)=>active?.Cancel();
        open.Click+=(_,_)=>{try{if(jobs.SelectedIndex>=0&&jobs.SelectedIndex<rows.Length)System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(store.JobPath(rows[jobs.SelectedIndex].Id)){UseShellExecute=true});}catch{status.Text=T("フォルダを開けません","Cannot open folder");}};
        language.Click+=(_,_)=>{ja=!ja;Localize();ShowSavedConfig();};theme.Click+=(_,_)=>{if(Application.Current is{} a)a.RequestedThemeVariant=a.RequestedThemeVariant==ThemeVariant.Dark?ThemeVariant.Light:ThemeVariant.Dark;};
        jobs.SelectionChanged+=(_,_)=>{if(!refreshing){ShowSavedConfig();savedPanel.IsExpanded=jobs.SelectedIndex>=0;SetBusy(active!=null);}};
        Closing+=(_,e)=>{if(active!=null){e.Cancel=true;active.Cancel();status.Text=T("停止処理中です。停止完了後に閉じてください。","Stopping. Close after the job has stopped.");}};
        Closed+=(_,_)=>closed=true;
        Localize();Refresh();SetBusy(false);
    }
    void Field(string j,string e,Control c){var label=new TextBlock{FontWeight=FontWeight.SemiBold};labels.Add((label,j,e));fields.Children.Add(label);fields.Children.Add(c);}
    void Localize()
    {
        foreach(var l in labels)l.Label.Text=T(l.Ja,l.En);language.Content=T("English","日本語");theme.Content=T("テーマ切替","Toggle theme");start.Content=T("新規実行","Start");resume.Content=T("選択ジョブ再実行","Retry selected");stop.Content=T("停止","Stop");open.Content=T("成果物フォルダ","Artifacts");consent.Content=T("専用VM/アカウントで、信頼済みソース・テスト・AI送信を承認します","I authorize trusted source, tests and AI transfer in a dedicated VM/account");
        historyHelp.Text=T("新規実行は上の入力欄を使用します。再実行は選択ジョブの保存済み設定と基準ソースを使用します。入力欄の変更は既存ジョブに反映されません。","Start uses the form above. Retry uses the selected job's saved settings and baseline. Editing the form does not change an existing job.");
        savedPanel.Header=T("選択ジョブの保存済み設定（再実行時に使用）","Selected job's saved settings (used for retry)");
    }
    bool Refresh(string? selectId=null)
    {
        if(closed)return false;
        var selected=selectId??(jobs.SelectedIndex>=0&&jobs.SelectedIndex<rows.Length?rows[jobs.SelectedIndex].Id:null);
        try
        {
            var latest=store.List();refreshing=true;rows=latest;
            jobs.ItemsSource=rows.Select(r=>r.Name+" | "+r.Status+" | #"+r.Attempt+" | "+r.Detail).ToArray();jobs.SelectedIndex=Array.FindIndex(rows,r=>r.Id==selected);return true;
        }
        catch(Exception error){status.Text=T("履歴を更新できません: ","Cannot refresh history: ")+error.GetType().Name;return false;}
        finally{refreshing=false;}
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
                T("最大ループ / 制限時間（分）: ","Max loops / timeout (minutes): ")+c.MaxLoops+" / "+c.TimeoutMinutes+"\n"+T("開発指示: ","Requirements: ")+c.Prompt;
        }
        catch(Exception error){savedConfig.Text=T("設定を読み込めません: ","Cannot read saved settings: ")+error.GetType().Name;}
    }
    void SetBusy(bool busy)
    {
        start.IsEnabled=!busy;resume.IsEnabled=!busy&&jobs.SelectedIndex>=0&&jobs.SelectedIndex<rows.Length&&rows[jobs.SelectedIndex].Status!="APPROVAL_REQUIRED";
        stop.IsEnabled=busy;jobs.IsEnabled=!busy;fields.IsEnabled=!busy;open.IsEnabled=jobs.SelectedIndex>=0&&jobs.SelectedIndex<rows.Length;
    }
    static void Preflight(JobConfig c){JobStore.Validate(c);ProcessRunner.ValidateExecutable(c.Agy);ProcessRunner.ValidateExecutable(c.Codex);ProcessRunner.ValidateExecutable(c.TestExe);}
    async Task Execute(bool retry)
    {
        if(active!=null)return;
        if(consent.IsChecked!=true){status.Text=T("安全な専用環境と送信を承認してください","Confirm isolated environment and AI transfer");return;}
        string id;
        try
        {
            if(retry){if(jobs.SelectedIndex<0||jobs.SelectedIndex>=rows.Length)return;id=rows[jobs.SelectedIndex].Id;Preflight(store.Config(id));}
            else
            {
                var c=new JobConfig(name.Text??"",source.Text??"",version.Text??"",prompt.Text??"",agy.Text??"",codex.Text??"",test.Text??"",JsonSerializer.Deserialize<string[]>(testArgs.Text??"[]")??[],int.Parse(loops.Text??""),int.Parse(timeout.Text??""),agyModel.Text??"",codexModel.Text??"");
                Preflight(c);id=store.Create(c);
            }
        }
        catch(Exception e){status.Text=e.Message;return;}
        Refresh(id);ShowSavedConfig();
        using var cts=new CancellationTokenSource();active=cts;activeId=id;SetBusy(true);var failed=false;
        try{await Task.Run(()=>new Engine(store).Run(id,s=>Dispatcher.UIThread.Post(()=>{if(closed||activeId!=id)return;status.Text=s;Refresh(id);}),cts.Token));}
        catch(Exception e){failed=true;status.Text=e.GetType().Name+": "+e.Message;}
        finally
        {
            active=null;activeId=null;
            if(Refresh(id)&&!failed&&jobs.SelectedIndex>=0&&jobs.SelectedIndex<rows.Length){var row=rows[jobs.SelectedIndex];status.Text=row.Status+" — "+row.Detail;}
            ShowSavedConfig();SetBusy(false);
        }
    }
}
