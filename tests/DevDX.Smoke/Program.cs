using DevDX.Core;
using System.IO.Compression;
if (await GitHubTransportRegression.TryRunFixture(args)) return;
if (await EngineProbeRegression.TryRunFixture(args)) return;
if (await ProviderRegression.TryRunFixture(args)) return;
if (await RecoveryRegression.TryRunFixture(args)) return;
static void Assert(bool x,string m){if(!x)throw new Exception(m);}
static void Reject(Action a){try{a();}catch(InvalidDataException){return;}catch(AgentFailure){return;}throw new Exception("Expected rejection");}
var root=Path.Combine(Path.GetTempPath(),"devdx-test-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
try
{
    var source=Path.Combine(root,"source");Directory.CreateDirectory(source);File.WriteAllText(Path.Combine(source,"app.txt"),"original");
    Directory.CreateDirectory(Path.Combine(source,"tests"));File.WriteAllText(Path.Combine(source,"tests","case.txt"),"protected");
    var archive=Path.Combine(root,"source.zip");var sha=SourceArchive.Package(source,archive);
    Assert(SourceArchive.Hash(archive)==sha,"ZIP SHA");
    SourceArchive.Extract(archive,Path.Combine(root,"unzip"));Assert(SourceArchive.Equal(SourceArchive.Manifest(source),SourceArchive.Manifest(Path.Combine(root,"unzip"))),"ZIP round trip");
    var bad=Path.Combine(root,"bad.zip");using(var z=ZipFile.Open(bad,ZipArchiveMode.Create)){z.CreateEntry("../escape.txt");}Reject(()=>SourceArchive.Extract(bad,Path.Combine(root,"bad")));Assert(!File.Exists(Path.Combine(root,"escape.txt")),"Zip Slip");
    var caseZip=Path.Combine(root,"case.zip");using(var z=ZipFile.Open(caseZip,ZipArchiveMode.Create)){z.CreateEntry("A/a");z.CreateEntry("a/b");}Reject(()=>SourceArchive.Extract(caseZip,Path.Combine(root,"case")));
    Reject(()=>CliAgents.Parse("{\"complete\":true,\"findings\":[{\"severity\":\"P9\",\"title\":\"x\",\"path\":\"x\",\"evidence\":\"x\"}]}"));
    Reject(()=>CliAgents.Parse("{}"));
    Assert(CliAgents.Parse("{\"complete\":true,\"findings\":[],\"resolved\":[]}").Complete,"Review JSON");
    var store=new JobStore(Path.Combine(root,"store"));var cfg=new JobConfig("demo",source,"0.1.0","fix","fake","fake","fake",[],5,1);
    var id=store.Create(cfg);var fake=new Fake();await new Engine(store,_=>fake).Run(id,_=>{},CancellationToken.None);
    Assert(store.List().Single(x=>x.Id==id).Status=="APPROVAL_REQUIRED","Repair loop passes");Assert(fake.Develops==2&&fake.Reviews==3,"Independent final review");
    Assert(File.ReadAllText(Path.Combine(source,"app.txt"))=="original","Original untouched");
    var blocked=store.Create(cfg);await new Engine(store,_=>new Fake(true)).Run(blocked,_=>{},CancellationToken.None);Assert(store.List().Single(x=>x.Id==blocked).Status=="BLOCKED_POLICY","Protect tests");
    var quota=store.Create(cfg);await new Engine(store,_=>new Fake(quota:true)).Run(quota,_=>{},CancellationToken.None);Assert(store.List().Single(x=>x.Id==quota).Status=="PAUSED_QUOTA","Quota pause");
    await new Engine(store,_=>new Fake()).Run(quota,_=>{},CancellationToken.None);Assert(store.List().Single(x=>x.Id==quota).Attempt==2&&store.List().Single(x=>x.Id==quota).Status=="APPROVAL_REQUIRED","Retry from baseline");
    var limited=store.Create(cfg with{MaxLoops=1});await new Engine(store,_=>new Fake()).Run(limited,_=>{},CancellationToken.None);Assert(store.List().Single(x=>x.Id==limited).Status=="BLOCKED_LIMIT","Loop limit");
    var cancelled=store.Create(cfg);using var cts=new CancellationTokenSource();cts.Cancel();await new Engine(store,_=>new Fake()).Run(cancelled,_=>{},cts.Token);Assert(store.List().Single(x=>x.Id==cancelled).Status=="PAUSED","Cancellation");
    ArchiveRegression.Run(root);
    SourcePackageRegression.Run(root);
    WorkspaceIntegrityRegression.Run(root);
    FindingRegression.Run();
    GitHubCompatibilityRegression.Run();
    await GitHubConnectorRegression.Run(root);
    await GitHubTransportRegression.Run(root);
    await GitHubEngineRegression.Run(root);
    await RecoveryRegression.Run(root);
    await RecoveryBoundaryRegression.Run(root);
    await ProtectedModeRegression.Run(root);
    await EngineProbeRegression.Run(root);
    await EngineRegression.Run();
    await ProviderRegression.Run(root);
    await RealBuildRegression.Run(root);
    Console.WriteLine("PASS: ZIP integrity, traversal, case collision, review validation, repair, final review, source isolation, protected tests, quota/retry, loop limit, cancellation");
}
catch(Exception error){Console.Error.WriteLine(error);throw;}
finally{Directory.Delete(root,true);}
sealed class Fake(bool changeProtected=false,bool quota=false):IAgents
{
    public int Develops;public int Reviews;
    public Task Develop(string w,string p,CancellationToken t){if(quota)throw new AgentFailure("PAUSED_QUOTA");Develops++;File.WriteAllText(Path.Combine(w,"app.txt"),Develops==1?"broken":"fixed");if(changeProtected)File.WriteAllText(Path.Combine(w,"tests","case.txt"),"weakened");return Task.CompletedTask;}
    public Task<Review> Review(string w,string p,string e,CancellationToken t){Reviews++;return Task.FromResult(File.ReadAllText(Path.Combine(w,"app.txt"))=="fixed"?new Review(true,[],[new("F000001","The fixed marker and regression check confirm the known defect is absent.")]):new Review(true,[new("P2","Known bug","app.txt","broken marker")]));}
    public Task<(bool Passed,string Evidence)> Test(string w,CancellationToken t)=>Task.FromResult((File.ReadAllText(Path.Combine(w,"app.txt"))=="fixed","test result"));
}
