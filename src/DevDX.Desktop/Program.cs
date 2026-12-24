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
    public override void OnFrameworkInitializationCompleted(){if(ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)desktop.MainWindow=new MainWindow();base.OnFrameworkInitializationCompleted();}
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
    readonly ListBox jobs=new(){MinHeight=180};
    readonly Button start=new(),resume=new(),stop=new(),theme=new(),language=new(),open=new();
    readonly StackPanel fields=new(){Spacing=8};
    readonly List<(TextBlock Label,string Ja,string En)> labels=[];
    JobRow[] rows=[];CancellationTokenSource? active;bool ja=true;
    string T(string j,string e)=>ja?j:e;
    public MainWindow()
    {
        Title="DevDX 0.1.0 • Preview";Width=1050;Height=790;MinWidth=700;MinHeight=500;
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
        var actions=new StackPanel{Orientation=Orientation.Horizontal,Spacing=8};foreach(var b in new[]{start,resume,stop,open})actions.Children.Add(b);panel.Children.Add(actions);
        panel.Children.Add(status);panel.Children.Add(jobs);Content=new ScrollViewer{Content=panel};
        start.Click+=async(_,_)=>await Execute(false);resume.Click+=async(_,_)=>await Execute(true);stop.Click+=(_,_)=>active?.Cancel();
        open.Click+=(_,_)=>{try{if(jobs.SelectedIndex>=0&&jobs.SelectedIndex<rows.Length)System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(store.JobPath(rows[jobs.SelectedIndex].Id)){UseShellExecute=true});}catch{status.Text=T("フォルダを開けません","Cannot open folder");}};
        language.Click+=(_,_)=>{ja=!ja;Localize();};theme.Click+=(_,_)=>{if(Application.Current is{} a)a.RequestedThemeVariant=a.RequestedThemeVariant==ThemeVariant.Dark?ThemeVariant.Light:ThemeVariant.Dark;};
        Closing+=(_,e)=>{if(active!=null){e.Cancel=true;active.Cancel();status.Text=T("停止処理中です。停止完了後に閉じてください。","Stopping. Close after the job has stopped.");}};
        Localize();Refresh();SetBusy(false);
    }
    void Field(string j,string e,Control c){var label=new TextBlock{FontWeight=FontWeight.SemiBold};labels.Add((label,j,e));fields.Children.Add(label);fields.Children.Add(c);}
    void Localize(){foreach(var l in labels)l.Label.Text=T(l.Ja,l.En);language.Content=T("English","日本語");theme.Content=T("テーマ切替","Toggle theme");start.Content=T("新規実行","Start");resume.Content=T("選択ジョブ再実行","Retry selected");stop.Content=T("停止","Stop");open.Content=T("成果物フォルダ","Artifacts");consent.Content=T("専用VM/アカウントで、信頼済みソース・テスト・AI送信を承認します","I authorize trusted source, tests and AI transfer in a dedicated VM/account");}
    void Refresh(){var selected=jobs.SelectedIndex>=0&&jobs.SelectedIndex<rows.Length?rows[jobs.SelectedIndex].Id:null;rows=store.List();jobs.ItemsSource=rows.Select(r=>r.Name+" | "+r.Status+" | #"+r.Attempt+" | "+r.Detail).ToArray();jobs.SelectedIndex=Array.FindIndex(rows,r=>r.Id==selected);}
    void SetBusy(bool busy){start.IsEnabled=resume.IsEnabled=!busy;stop.IsEnabled=busy;jobs.IsEnabled=!busy;fields.IsEnabled=!busy;}
    async Task Execute(bool retry)
    {
        if(active!=null)return;
        if(consent.IsChecked!=true){status.Text=T("安全な専用環境と送信を承認してください","Confirm isolated environment and AI transfer");return;}
        string id;
        try
        {
            if(retry){if(jobs.SelectedIndex<0||jobs.SelectedIndex>=rows.Length)return;id=rows[jobs.SelectedIndex].Id;}
            else{id=store.Create(new(name.Text??"",source.Text??"",version.Text??"",prompt.Text??"",agy.Text??"",codex.Text??"",test.Text??"",JsonSerializer.Deserialize<string[]>(testArgs.Text??"[]")??[],int.Parse(loops.Text??""),int.Parse(timeout.Text??""),agyModel.Text??"",codexModel.Text??""));}
        }
        catch(Exception e){status.Text=e.Message;return;}
        using var cts=new CancellationTokenSource();active=cts;SetBusy(true);
        try{await Task.Run(()=>new Engine(store).Run(id,s=>Dispatcher.UIThread.Post(()=>{status.Text=s;Refresh();}),cts.Token));}
        catch(Exception e){status.Text=e.GetType().Name+": "+e.Message;}
        finally{active=null;SetBusy(false);Refresh();}
    }
}
