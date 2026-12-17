namespace PukeyPilot;

sealed class Wallet(int budget)
{
    public int Remaining{get; private set;}=Math.Max(0,budget);
    public void Reserve(string state,string phase,Action<string> log)
    {
        var fields=state.Split('\n').Skip(1).Select(x=>x.Split('=',2)).Where(a=>a.Length==2)
            .ToDictionary(x=>x[0],x=>x[1]);
        string Field(string key)=>fields.GetValueOrDefault(key,"");
        int Num(string k,int fallback)=>int.TryParse(Field(k),out int n)?n:fallback;
        var focus=Field("focus");
        int cost=0;
        if(phase is "deal" or "rule")
        {
            if(focus is not ("left" or "right")) throw new Halt("无法确定按钮，停止。");
            cost=Num("cost."+focus,-1);
            if(focus=="left" && Field("TextBox_Left") is not ("更改" or "交换" or "更改规则" or "Change"))
                throw new Halt("无法确认更改按钮。");
        }
        if(phase=="card" && focus!="proceed")
            cost=Num("detail.Text_TrickCost",-1);
        if(cost<0 || cost>Remaining || (cost>0 && Num("coins",-1)<cost))
            throw new Halt("费用不明确、余额不足或超出托管预算，已停止。");
        if(cost>0)
        {
            Remaining-=cost;
            log($"为本次操作扣留 {cost} 枚硬币预算，剩余 {Remaining}。");
        }
    }
}
