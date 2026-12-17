using System.Text.Json;
namespace PukeyPilot;

interface IStateTable
{
    Task<string> Read(CancellationToken ct);
    Task Press(string action,CancellationToken ct);
}
sealed class StateTable(IGameInput game,string? bridgeHome=null):IStateTable
{
    public bool SkipCard {get;set;}
    public async Task<string> Read(CancellationToken ct)
    {
        game.Check();
        var home=bridgeHome??Saves.Home;
        Directory.CreateDirectory(home);
        var req=Path.Combine(home,"observe.req");
        var response=Path.Combine(home,"observe.state");
        var id=Guid.NewGuid().ToString("N");
        var command=SkipCard?$"\nskip-card {DateTimeOffset.UtcNow.ToUnixTimeSeconds()}":"";
        await File.WriteAllTextAsync(req,id+command,ct);
        try
        {
            for(int i=0;i<50;i++)
            {
                await Task.Delay(60,ct);
                game.Check();
                if(!File.Exists(response)) continue;
                string data;
                try { data=await File.ReadAllTextAsync(response,ct); } catch(IOException){continue;}
                var state=Unpack(id,data);
                if(state!=null) return state;
            }
            throw new Halt("未收到 UE4SS 状态。请用本工具的「启动状态版」启动游戏，或手动改用识图。");
        }
        finally
        {
            try { File.Delete(req);File.Delete(response); } catch(IOException){}
        }
    }
    public static string? Unpack(string id,string data) => data.Length>66 && data.Length<48000 &&
        data.StartsWith(id+"\n",StringComparison.Ordinal) && data.EndsWith("\n"+id,StringComparison.Ordinal)
        ? data[33..^33] : null;
    public Task Press(string action,CancellationToken ct)=>game.Press(action,ct);
}

static class StatePilot
{
    public static (string action,string note) Decode(string json)
    {
        using var doc=JsonDocument.Parse(json);
        var o=doc.RootElement;
        var a=o.GetProperty("action").GetString();
        var n=o.GetProperty("note").GetString() ?? "";
        if(o.EnumerateObject().Count()!=2 || n.Any(char.IsControl) || n.Length>140 ||
            a is not ("up" or "down" or "left" or "right" or "confirm" or "wait" or "stop"))
            throw new Halt("拒绝未授权按键或异常响应。");
        return (a,n);
    }
    static string Phase(string value)
    {
        var p=value.Split('\n',2)[0];
        if(p is "outside" or "blocked" || ScreenGuard.Forbidden(value)) return "stop";
        if(p=="busy" || !value.Contains('=')) return "wait";
        if(p is not ("deal" or "rule" or "card" or "cup" or "target" or "discard" or "flip")) return "stop";
        return p;
    }
    public static async Task Run(IStateTable game,IPolicy brain,bool preview,Action<string> log,CancellationToken ct,int delay=750,bool skip=true,int budget=0)
    {
        var history=new Queue<string>();
        var visits=new Dictionary<string,int>();
        int calls=0,idle=0;
        if(game is StateTable real) real.SkipCard=skip && !preview;
        var wallet=new Wallet(budget);
        while(calls<150 && idle<80)
        {
            ct.ThrowIfCancellationRequested();
            var state=await game.Read(ct);
            if(state.Contains("skipped=card"))log("已跳过卡牌演出。");
            var pause=delay;
            var phase=Phase(state);
            // The two scoreboards settle sequentially. Never press keys during settlement.
            if(phase=="stop" && state.StartsWith("result\n") && game is StateTable)
            {
                await Task.Delay(4600,ct);
                var settled=await game.Read(ct);
                if(settled.StartsWith("result\n")) state=settled;
            }
            if(phase=="stop") {log("停止操作  "+state.Replace('\n',' '));return;}
            if(phase=="wait")
            {
                if(idle++==0) log("等待可操作的回合。");
                await Task.Delay(Math.Max(delay,550),ct);
                continue;
            }
            if(preview) log("状态预览\n"+state[..Math.Min(1600,state.Length)]);
            var (key,note)=Decode(await brain.DecideText(state+"\nbudget="+wallet.Remaining,history,ct));
            ct.ThrowIfCancellationRequested();
            log($"#{++calls}  {phase} / {key}  {note}");
            if(preview || key=="stop") return;
            if(key=="wait") idle+=4;
            else if(await game.Read(ct)!=state)
            {
                log("控件或焦点已变，重新读取。");
                idle+=2;
            }
            else
            {
                var signature=state+"\n"+key;
                if(key=="confirm") wallet.Reserve(state,phase,log);
                visits[signature]=visits.GetValueOrDefault(signature)+1;
                if(visits[signature]>2) throw new Halt("同一局面重复操作，已停下避免循环。");
                ct.ThrowIfCancellationRequested();
                await game.Press(key,ct);
                if(key=="confirm" && game is StateTable)
                    pause=phase switch { "deal"=>state.Contains("focus=left")?1800:4050, "rule"=>2150, "target"=>skip?220:3500, "cup"=>1750, "card"=>skip?270:1350,_=>delay };
                if(game is StateTable && skip && key=="confirm" && phase is "target" or "card")
                {
                    await Task.Delay(pause,ct);
                    var early=await game.Read(ct);
                    if(early.Contains("skipped=card"))log("已跳过卡牌演出。");
                    pause=phase=="target"?520:920;
                }
                history.Enqueue($"{phase} {key} {note}");
                if(history.Count>10) history.Dequeue();
                idle=0;
            }
            await Task.Delay(pause,ct);
        }
        throw new Halt("已达到本次请求或等待上限。");
    }
}
