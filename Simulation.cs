using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Text.Json;
namespace PukeyPilot;

sealed class Simulation : IStateTable, ITable
{
    static readonly string[] labels=["确认酒组","查验","指定左杯","自己选杯","弃牌","接受规则","确认下一回合"];
    static readonly string[] actions=["confirm","confirm","left","confirm","down","confirm","confirm"];
    bool moved;
    static readonly string[] phases=["deal","card","target","cup","discard","rule","deal","result"];
    int position;
    public int Reads;
    public bool Stale;
    public bool Complete=>position==labels.Length;
    public string? FixedState;
    public Task<string> Read(CancellationToken ct)
    {
        Reads++;
        if(FixedState!=null) return Task.FromResult(FixedState);
        if(Complete || (Stale && Reads>1)) return Task.FromResult("blocked\nresult");
        var a=Assembly.GetExecutingAssembly();
        using var f=new StreamReader(a.GetManifestResourceStream($"PukeyPilot.Tests.Fixtures.{position}.txt")!);
        var state=f.ReadToEnd();
        if(moved) state=state.Replace("focus=","focus=Changed/");
        return Task.FromResult(state);
    }
    public Task Press(string action,CancellationToken ct)
    {
        Check((moved?"confirm":actions[position])==action,"unexpected simulation key");
        if(action!="confirm"){moved=true;return Task.CompletedTask;}
        moved=false;
        position++;
        return Task.CompletedTask;
    }
    public Task<Bitmap> Observe(CancellationToken ct)
    {
        Reads++;
        var bmp=new Bitmap(800,450);
        using var g=Graphics.FromImage(bmp);
        int l=30+position*25;
        g.Clear(Color.FromArgb(l,l,l));
        g.FillRectangle(Brushes.DarkSlateBlue,300,250,200,90);
        using var font=new Font("Microsoft YaHei UI",18);
        g.DrawString(Complete ? "对局结束" : labels[position],font,Brushes.White,310,268);
        return Task.FromResult(bmp);
    }
    public Task Act(Move m,CancellationToken ct)
    {
        Check(m.Phase==phases[position] && m.Action=="click" && new Rectangle(300,250,200,90).Contains(m.PointIn(new Size(800,450))),"simulation click");
        position++;
        return Task.CompletedTask;
    }

    static void Check(bool ok,string reason)
    {
        if(!ok) throw new InvalidOperationException(reason);
    }
    static string Answer(string request)
    {
        using var doc=JsonDocument.Parse(request);
        var r=doc.RootElement;
        Check(r.GetProperty("model").GetString()=="local-simulator","model");
        var content=r.GetProperty("messages")[1].GetProperty("content");
        if(content.ValueKind==JsonValueKind.String)
        {
            string text=content.GetString()!;
            var state=text[(text.LastIndexOf("最新状态\n",StringComparison.Ordinal)+5)..];
            Check(!text.Contains("base64"),"image sent in text mode");
            if(state.Contains("connection_test=1"))return JsonSerializer.Serialize(new{action="stop",note="ok"});
            var i=Array.FindIndex(labels,s=>state.Contains("TextBlock_Level="+s));
            Check(i>=0,"fixture");
            var action=state.Contains("focus=Changed/")?"confirm":actions[i];
            return JsonSerializer.Serialize(new {action,note=labels[i]});
        }
        var data=content[1].GetProperty("image_url").GetProperty("url").GetString()!;
        using var stream=new MemoryStream(Convert.FromBase64String(data.Split(',')[1]));
        using var frame=new Bitmap(stream);
        int step=frame.Width==160?7:(int)Math.Round((frame.GetPixel(20,20).R-30)/25.0);
        return JsonSerializer.Serialize(new {phase=phases[step],action=step==7?"stop":"click",x=500,y=650,
            confidence=.97,note=step==7?"模拟结算":labels[step]});
    }

    // The simulator does not accept configuration or live game data.
    static async Task Serve(TcpListener server,CancellationToken ct)
    {
        while(!ct.IsCancellationRequested)
        {
            using var socket=await server.AcceptTcpClientAsync(ct);
            using var network=socket.GetStream();
            using var reader=new StreamReader(network,Encoding.ASCII,false,4096,true);
            var method=await reader.ReadLineAsync(ct);
            Check(method is "POST /v1/chat/completions HTTP/1.1" or "GET /v1/models HTTP/1.1","path");
            int len=0;
            while(await reader.ReadLineAsync(ct) is {Length:>0} header)
            {
                if(header.StartsWith("Content-Length:",StringComparison.OrdinalIgnoreCase)) len=int.Parse(header[15..]);
                Check(!header.StartsWith("Authorization:",StringComparison.OrdinalIgnoreCase),"credentials");
            }
            if(method!.StartsWith("GET"))
            {
                var list=JsonSerializer.Serialize(new {data=new[]{new {id="local-simulator"},new {id="local-99"}}});
                await network.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {list.Length}\r\nConnection: close\r\n\r\n"+list),ct);
                continue;
            }
            Check(len>0 && len<2_000_000,"length");
            var body=new char[len];
            Check(await reader.ReadBlockAsync(body.AsMemory(),ct)==len,"truncated request");
            var answer=Answer(new string(body));
            var json=JsonSerializer.Serialize(new {choices=new[]{new {message=new {role="assistant",content=answer}}}});
            await network.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {json.Length}\r\nConnection: close\r\n\r\n"+json),ct);
        }
    }
    public static async Task Run(Action<string> log,CancellationToken token,bool extended=false)
    {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(25));
        var ct=timeout.Token;
        using var server=new TcpListener(IPAddress.Loopback,0);
        server.Start();
        var local=Endpoint.Parse($"http://{server.LocalEndpoint}","local-simulator","");
        var worker=Serve(server,ct);
        using var model=new Brain(local);
        try
        {
            Check((await model.Models(ct)).SequenceEqual(["local-99","local-simulator"]),"model list");
            await model.Probe(false,ct);
            await model.Probe(true,ct);
            log("PASS  本机模型列表、文本和图片连通性测试");
            PolicyTests(log);
            log("本机模拟 · 状态模式 · 无截图");
            var t=new Simulation();
            await StatePilot.Run(t,model,false,log,ct,extended?1:160);
            Check(t.Complete,"state incomplete");
            log("本机模拟 · 识图模式 · 合成画面");
            t=new Simulation();
            await Pilot.Run(t,model,false,log,ct,extended?1:130);
            Check(t.Complete,"visual incomplete");
            if(extended)
            {
                using(var dashboard=new Dashboard(true){Opacity=0,ShowInTaskbar=false})
                {
                    await dashboard.CheckModelControls(local,ct);
                    log("PASS  助手界面自动获取模型列表、保留自选模型、文本与视觉连接测试");
                }
                t=new Simulation{Stale=true};
                await StatePilot.Run(t,model,false,log,ct,1);
                Check(t.position==0 && t.Reads==3,"stale action");
                t=new Simulation();
                await StatePilot.Run(t,model,true,log,ct,1);
                await Pilot.Run(t,model,true,log,ct,1);
                Check(t.position==0,"preview changed game");
                await StatePilot.Run(new Simulation{FixedState="deal\nmenu=删 除 数 据"},model,false,log,ct,1);
                using var a=new Bitmap(800,450);
                using var b=new Bitmap(800,450);
                using var gfx=Graphics.FromImage(b);
                gfx.FillRectangle(Brushes.White,380,270,50,55);
                Check(Pilot.Changed(a,b,new Move("cup","click",500,650,"")),"stale target");
                Check(!Pilot.Changed(a,a,new Move("cup","click",500,650,"")),"stable target");
                var id=Guid.NewGuid().ToString("N");
                Check(StateTable.Unpack(id,id+"\nabc\n"+id)=="abc" && StateTable.Unpack(id,id+"\nabc\nXX")==null,"nonce");
                Reject(()=>StatePilot.Decode("""{"action":"escape","note":"x"}"""));
                Reject(()=>Move.Read("""{"phase":"cup","action":"click","x":1001,"y":650,"confidence":1,"note":""}"""));
                Reject(()=>Endpoint.Parse("http://example.invalid","fake",""));
                using var cancelled=new CancellationTokenSource();
                cancelled.Cancel();
                try {await StatePilot.Run(t,model,false,log,cancelled.Token);throw new InvalidOperationException();}
                catch(OperationCanceledException){}
                Check(t.position==0,"cancellation");
                log("PASS stale, preview, menu, coordinates, nonce, allowlists, cancellation");
            }
            log("本地模拟通过，未操作游戏。");
        }
        finally
        {
            timeout.Cancel();
            try { await worker; } catch(OperationCanceledException){}
        }
    }
    static void Reject(Action run)
    {
        try { run(); } catch(Halt){return;}
        throw new InvalidOperationException("invalid action accepted");
    }
    static void PolicyTests(Action<string> log)
    {
        const string glasses="\nglass.Left=L\nglass.Center=C\nglass.Right=R";
        const string info="\nturn=1\nYOU.alcohol=11\nYOU.limit=15\nFEMME.alcohol=8\nFEMME.limit=10";
        const string reveal="\nrevealed.Left=1\nrevealed.Center=1\nrevealed.Right=15";
        foreach(var card in new[]{"查验","双杯双饮","冷静","恶魔的祝福","错乱之钟","碎杯破局","兴奋剂","天堂地狱","呕吐之吻","重置一饮","恶魔之肝","烂醉"})
        {
            var policy=new LocalPolicy(Goal.Overkill);
            bool blind=card is "查验" or "天堂地狱";
            policy.Choose("deal"+info+"\nfocus=right\ndeck="+(blind?"1,1,5":"1,1,15"));
            string hand="card"+info+glasses+(blind?"":reveal)+"\nfocus=1\ncard.1="+card+"\nusable.1=true\ndetail.Text_TrickCost=0";
            var answer=policy.Choose(hand);
            Check((answer.Item1=="confirm")== (card is not ("恶魔之肝" or "烂醉")),"card "+card);
            if(card is "恶魔的祝福" or "呕吐之吻" or "碎杯破局")
            {
                var pick=policy.Choose("target"+info+glasses+reveal+"\nfocus=Center");
                Check(pick.Item1==(card=="碎杯破局"?"left":"right"),"target "+card);
            }
            if(card=="查验")Check(policy.Choose(hand.Replace("usable.1=true","usable.1=false")).Item1!="confirm","disabled");
        }
        var local=new LocalPolicy(Goal.Overkill);
        const string discard="discard"+info+"\ncard.1=查验\nusable.1=true\ncard.2=烂醉\nusable.2=true\nfocus=";
        Check(local.Choose(discard+"1").Item1=="right","keep useful card");
        Check(local.Choose(discard+"2").Item1=="confirm","discard debuff");
        Check(local.Choose(discard+"2","discard confirm 选出弃牌 烂醉").Item1=="right","finish discard");
        local.Choose("deal"+info+"\nfocus=right\ndeck=9,9,9");
        Check(local.Choose("card"+info+glasses+"\nfocus=1\ncard.1=查验\nusable.1=true\ndetail.Text_TrickCost=0").Item1!="confirm","identical cups");
        local.Choose("deal"+info+"\nfocus=right\ndeck=1,1,15");
        Check(local.Choose("card"+info+glasses+reveal+"\nfocus=1\ncard.1=双杯双饮\nusable.1=true\ndetail.Text_TrickCost=0").Item1=="confirm","double");
        const string cup="cup"+info+glasses+reveal+"\nfocus=";
        Check(local.Choose(cup+"Left").Item1=="confirm","first drink");
        Check(local.Choose(cup+"Left").Item1=="right" && local.Choose(cup+"Center").Item1=="confirm","distinct second drink");
        log("PASS  弃牌优先级、同度数保留查验、双杯分开选择");
        const string paid="deal\nfocus=left\nTextBox_Left=更改\ncost.left=50\ncoins=250";
        var wallet=new Wallet(50);
        wallet.Reserve(paid,"deal",_=>{});
        Reject(()=>wallet.Reserve(paid,"deal",_=>{}));
        Reject(()=>wallet.Reserve("card\nfocus=1\ndetail.Text_TrickCost=5\ncoins=250","card",_=>{}));
        Reject(()=>wallet.Reserve("rule\nfocus=left\nTextBox_Left=更改","rule",_=>{}));
        wallet.Reserve(paid.Replace("cost.left=50","cost.left=0"),"deal",_=>{});
        log("PASS  10 种主动卡、2 种状态卡、特殊目标、免费及超预算保护（构造局面）");
    }
    public static void Files(Action<string> log)
    {
        var folder=Directory.CreateTempSubdirectory("PukeyPilot-Test-");
        try
        {
            var steam=folder.CreateSubdirectory("Steam").FullName;
            var library=folder.CreateSubdirectory("OtherLibrary").FullName;
            var app=Path.Combine(library,"steamapps","common","testgame");
            Directory.CreateDirectory(Path.Combine(steam,"steamapps"));
            Directory.CreateDirectory(Path.GetDirectoryName(Discovery.Binary(app))!);
            Directory.CreateDirectory(Path.Combine(app,Native.Game,"Content","Paks"));
            File.WriteAllText(Path.Combine(steam,"steamapps","libraryfolders.vdf"),"\"path\" \""+library.Replace("\\","\\\\")+"\"");
            File.WriteAllText(Path.Combine(library,"steamapps","appmanifest_4150720.acf"),"\"appid\" \"4150720\"\n\"installdir\" \"testgame\"");
            File.WriteAllText(Discovery.Binary(app),"");
            File.WriteAllText(Path.Combine(app,Native.Game+".exe"),"");
            File.WriteAllText(Path.Combine(app,Native.Game,"Content","Paks","global.utoc"),"");
            Check(Discovery.Libraries(steam).Single()==app,"multi library");
            log("PASS  多库目录发现。当前安装 "+Native.Root);
            var bin=folder.CreateSubdirectory("Win64").FullName;
            var runtime=folder.CreateSubdirectory("Runtime").FullName;
            var input=Path.Combine(AppContext.BaseDirectory,"Runtime");
            foreach(var file in Directory.EnumerateFiles(input,"*",SearchOption.AllDirectories))
            {
                var copy=Path.Combine(runtime,Path.GetRelativePath(input,file));
                Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
                File.Copy(file,copy);
            }
            var loader=new Loader(bin,runtime);
            loader.Prepare();
            Check(loader.Staged,"staging");
            Reject(loader.Prepare);
            loader.Restore();
            Check(!loader.Staged && !Directory.EnumerateFileSystemEntries(bin).Any(),"loader cleanup");
            var fake=Path.Combine(bin,"GameData.sav");
            File.WriteAllText(fake,"mock-only");
            var backup=Saves.Snapshot(bin,folder.CreateSubdirectory("Backups").FullName);
            Check(File.ReadAllText(fake)=="mock-only" && File.ReadAllText(Path.Combine(backup,"GameData.sav"))=="mock-only","backup");
            log("PASS simulated loader, collision guard, cleanup and synthetic save backup");
        }
        finally {folder.Delete(true);}
    }
}
