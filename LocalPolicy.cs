using System.Text.Json;
namespace PukeyPilot;

enum Goal { Win, Overkill, Strong }
sealed class LocalPolicy(Goal goal):IPolicy
{
    public static string Instruction(Goal g)=>g switch {
        Goal.Overkill=>"争取超醉，目标为对方醉酒度达到上限加10，自己保持低于上限。先查验再加倍，最后迫使对方喝强酒。",
        Goal.Strong=>"优先让对方喝到度数尽量高的酒，先查验再给烈酒叠倍率，尽量不让自己出局。",
        _=>"优先稳妥取胜，避免自己到达上限。"
    };
    readonly string[] sides=["Left","Center","Right"];
    int[] deck=[];
    string turn="",targetCard="";
    bool forceTwo,transfer,doubleDrink,smash;
    int firstPick;
    string firstSide="";
    int expectedDamageCorrection;
    string lastReroll="";
    readonly HashSet<string> unaffordable=[];
    public Task<string> DecideText(string state,IEnumerable<string> memory,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var (action,note)=Choose(state,memory.LastOrDefault(x=>!x.StartsWith("discard right ",StringComparison.Ordinal)));
        return Task.FromResult(JsonSerializer.Serialize(new{action,note}));
    }
    public (string,string) Choose(string state,string? previous=null)
    {
        var lines=state.Split('\n');
        var f=new Dictionary<string,string>();
        foreach(string line in lines.Skip(1))
        {
            int eq=line.IndexOf('=');
            if(eq>0) f[line[..eq]]=line[(eq+1)..].Trim();
        }
        string S(string k)=>f.GetValueOrDefault(k,"");
        int N(string k,int fallback=0)=>int.TryParse(S(k),out int v)?v:fallback;
        var focus=S("focus");
        if(S("turn")!=turn)
        {
            deck=[];turn=S("turn");targetCard="";forceTwo=transfer=doubleDrink=smash=false;unaffordable.Clear();
            firstSide="";firstPick=0;expectedDamageCorrection=0;
        }
        int me=N("YOU.alcohol"),limit=N("YOU.limit"),opp=N("FEMME.alcohol"),cap=N("FEMME.limit");
        if(limit<=me || cap<=opp || limit<=0 || cap<=0) return ("stop","达到上限或缺少酒量");
        var avail=sides.Where(x=>f.ContainsKey("glass."+x)).ToArray();
        var known=avail.Where(x=>f.ContainsKey("revealed."+x)).ToDictionary(x=>x,x=>N("revealed."+x));
        var unknown=avail.Where(x=>!known.ContainsKey(x)).ToArray();
        var rest=deck.ToList();
        foreach(int amount in known.Values) rest.Remove(amount);
        bool consistent=rest.Count==unknown.Length;
        if(!consistent) rest=Enumerable.Repeat(3,unknown.Length).ToList();
        if(consistent && rest.Count>0 && rest.Distinct().Count()==1 && deck.Length==avail.Length){
            foreach(var side in unknown)known[side]=rest[0];
            unknown=[];rest.Clear();
        }
        var high=known.OrderByDescending(x=>x.Value).FirstOrDefault();
        bool ChangeAllowed()=>N("cost.left",-1)>=0 && N("cost.left")<=Math.Min(N("budget"),N("coins")) &&
            lastReroll!=turn+lines[0] && S("TextBox_Left") is "更改" or "交换" or "更改规则" or "Change";
        (string,string) Change()
        {
            if(focus!="left")return ("left","移至更改");
            lastReroll=turn+lines[0];
            return ("confirm","更改一次，费用 "+N("cost.left"));
        }
        switch(lines[0])
        {
            case "deal":
                deck=S("deck").Split(',').Where(x=>int.TryParse(x,out _)).Select(int.Parse).ToArray();
                if(deck.Length==0)return ("wait","等待酒组");
                if(ChangeAllowed() && (deck.Min()+me>=limit ||
                    goal!=Goal.Win && deck.Max()<5 && (deck.Max()+opp<cap || goal==Goal.Overkill) && N("cost.left")==0))
                    return Change();
                return focus=="right"?("confirm","接受酒组 "+S("deck")):("right","移到接受酒组");
            case "rule":
                if(ChangeAllowed() && S("rule.Text_Heading") is "脑雾" or "终杯宣告" or "恶魔谕令") return Change();
                return focus=="right"?("confirm","接受规则 "+S("rule.Text_Heading")):("right","移到接受规则");
            case "flip": return ("confirm","停止卡牌抛币");
            case "discard":
                if(focus=="proceed")return ("confirm","确认弃牌");
                if(previous?.StartsWith("discard confirm 选出弃牌",StringComparison.Ordinal)==true)
                    return ("right","移到确认弃牌");
                int at=N("focus");
                if(at<1)return ("wait","等待弃牌焦点");
                int Keep(int i)=>S("card."+i) switch{
                    "烂醉"=>0, "重置一饮"=>1, "天堂地狱"=>2, "兴奋剂"=>3,
                    "查验" or "恶魔的祝福" or "呕吐之吻"=>8, "冷静" when limit-me<=5=>9,
                    _=>5
                };
                var discard=Enumerable.Range(1,5).Where(i=>S("card."+i)!="" && S("usable."+i)=="true")
                    .OrderBy(Keep).ThenBy(i=>Math.Abs(i-at)).FirstOrDefault();
                if(discard==0)return ("stop","未检测到可弃的牌");
                if(at!=discard)return (at<discard?"right":"left","移向待弃手牌");
                return ("confirm","选出弃牌 "+S("card."+at));
            case "card":
                if(focus=="proceed")return ("confirm","进入选杯");
                int current=N("focus");
                if(current<1)return ("wait","等待手牌获得焦点");
                expectedDamageCorrection=Enumerable.Range(1,5).Sum(i=>S("card."+i) switch{"恶魔之肝"=>-1,"烂醉"=>1,_=>0});
                if(N("detail.Text_TrickCost",-1)<0 || N("detail.Text_TrickCost")>Math.Min(N("budget"),N("coins")))
                    unaffordable.Add(S("card."+current));
                int Rank(int i)
                {
                    string card=S("card."+i);
                    if(unaffordable.Contains(card)|| S("usable."+i)!="true" || me<N("required."+i) && !card.Contains("呕吐之吻")) return 0;
                    if(card.Contains("查验") && unknown.Length>0 && (rest.Distinct().Count()>1 || !consistent))
                        return 100;
                    if(card.Contains("恶魔的祝福") && high.Value is >=4 and <99 && (goal!=Goal.Win || high.Value+opp<cap)) return 90;
                    if(card.Contains("兴奋剂"))return 80;
                    if(card.Contains("天堂地狱") && high.Value<5 && deck.DefaultIfEmpty(0).Max()<=5 && goal!=Goal.Win)return 79;
                    if(card.Contains("呕吐之吻") && me>=limit-4 && high.Value>=4)return 78;
                    if(card.Contains("冷静") && limit-me<=Math.Max(5,deck.DefaultIfEmpty(0).Max()) && me>=4)return 77;
                    if(card.Contains("错乱之钟"))return 70;
                    if(card.Contains("碎杯破局") && limit-me<=5)return 60;
                    if(card.Contains("双杯双饮") && known.Count>=2 && deck.Length==3 && deck.Order().Take(2).Sum()+me<limit &&
                        (deck.Max()>=cap-opp || goal!=Goal.Win))return 55;
                    if(card.Contains("重置一饮") && !f.Any(k=>k.Key.StartsWith("card.") &&
                       (k.Value.Contains("祝福")||k.Value.Contains("之吻")||k.Value.Contains("之钟"))))return 15;
                    return 0;
                }
                int best=Enumerable.Range(1,5).Where(i=>Rank(i)>0).OrderByDescending(Rank).ThenBy(i=>Math.Abs(i-current)).FirstOrDefault();
                if(best==0)return ("right","移向对决，保留其余卡");
                if(best!=current)return (best>current?"right":"left","移至 "+S("card."+best));
                targetCard=S("card."+best);
                forceTwo=targetCard.Contains("错乱之钟");
                transfer=targetCard.Contains("呕吐之吻");
                doubleDrink=targetCard.Contains("双杯双饮");
                smash=targetCard.Contains("碎杯破局");
                return ("confirm","打出 "+targetCard);
            case "target":
            case "cup":
                if(avail.Length==0)return ("wait","等待杯位");
                string preferred;
                if(lines[0]=="target" && targetCard.Contains("恶魔的祝福") && high.Key!=null)
                    preferred=high.Key;
                else if(lines[0]=="target" && targetCard.Contains("碎杯破局") && known.Count>0)
                    preferred=known.MinBy(k=>k.Value).Key;
                else if(lines[0]=="target" && targetCard.Contains("天堂地狱") && known.Count>0)
                    preferred=known.MinBy(k=>k.Value).Key;
                else if(lines[0]=="target" && unknown.Length>0 && !transfer && !doubleDrink && !smash)
                    preferred=unknown.Contains(focus)?focus:unknown.Contains("Center")?"Center":unknown[0];
                else
                {
                    // Small exact search. Hidden values are exchangeable after shuffling.
                    var scores=avail.ToDictionary(k=>k,_=>0.0);
                    var board=new Dictionary<string,int>(known);
                    void Evaluate(int index)
                    {
                        if(index<unknown.Length)
                        {
                            for(int j=index;j<rest.Count;j++)
                            {
                                (rest[j],rest[index])=(rest[index],rest[j]);
                                board[unknown[index]]=rest[index];
                                Evaluate(index+1);
                                (rest[j],rest[index])=(rest[index],rest[j]);
                            }
                            return;
                        }
                        foreach(var mine in avail)
                        {
                            if(doubleDrink && mine==firstSide){scores[mine]=double.NegativeInfinity;continue;}
                            var other=avail.Where(x=>x!=mine && x!=firstSide).Select(x=>board[x]).ToArray();
                            if(other.Length==0)other=[0];
                            if(forceTwo)other=[other.Sum()];
                            foreach(int x in other)
                            {
                                int self=transfer||smash?0:board[mine]+expectedDamageCorrection+firstPick;
                                int hit=x+(transfer?board[mine]:0);
                                bool dead=self+me>=limit,won=hit+opp>=cap,over=hit+opp>=cap+10;
                                double utility=dead?(won?-50:-500): (won?goal==Goal.Win?240:60:0)
                                    +(over && goal==Goal.Overkill?900:0)+hit*(goal==Goal.Strong?16:3)-self*2;
                                if(smash)utility-=board[mine];
                                if(doubleDrink && firstSide=="")utility=-board[mine];
                                scores[mine]+=utility/other.Length;
                            }
                        }
                    }
                    Evaluate(0);
                    preferred=avail.OrderByDescending(k=>scores[k]).ThenByDescending(k=>k==focus)
                        .ThenByDescending(k=>k=="Center").First();
                }
                if(focus==preferred){
                    if(doubleDrink && firstSide==""){firstSide=preferred;firstPick=known.GetValueOrDefault(preferred);}
                    return ("confirm",(lines[0]=="target"?"指定目标 ":"选杯 ")+preferred);
                }
                return (focus==""?"left":Array.IndexOf(sides,preferred)<Array.IndexOf(sides,focus)?"left":"right","移向 "+preferred);
            default:return ("stop","没有可执行的对局动作");
        }
    }
}
