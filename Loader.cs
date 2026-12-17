using System.Diagnostics;
using System.Security.Cryptography;

namespace PukeyPilot;

// Only our own verified proxy and explicitly marked runtime may be staged.
sealed class Loader(string bin,string runtime)
{
    public static Loader Installed()=>new(Path.GetDirectoryName(Native.Exe)??Path.Combine(AppContext.BaseDirectory,"MissingGame"),Path.Combine(AppContext.BaseDirectory,"Runtime"));
    const string ProxyHash="8D10E65141BCB5E6CFC43A0559FDBFA63F43F731F0BD49F3C718A253C3227DC3";
    const string CoreHash="82DAF15AA78619CBA4ECFC01D3905A433792809727D2A2DC69310C0788BF2F2F";
    readonly string engine=Path.Combine(bin,"ue4ss"),proxy=Path.Combine(bin,"dwmapi.dll");
    readonly string origin=Path.Combine(runtime,"ue4ss"),src=Path.Combine(runtime,"dwmapi.dll");
    const string Marker="PukeyPilot.runtime";
    public bool Staged=>File.Exists(Path.Combine(engine,Marker)) && !Directory.Exists(origin);
    static string Hash(string path)
    {
        using var f=File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(f));
    }
    public void Prepare()
    {
        if(File.Exists(proxy)||Directory.Exists(engine)) throw new Halt("已有加载器或其他 Mod，不会覆盖。");
        if(!File.Exists(Path.Combine(origin,Marker)) || Hash(src)!=ProxyHash || Hash(Path.Combine(origin,"UE4SS.dll"))!=CoreHash)
            throw new Halt("加载器校验未通过。");
        Directory.Move(origin,engine);
        try { File.Copy(src,proxy,false); }
        catch { Directory.Move(engine,origin);throw; }
    }
    public void Restore()
    {
        if(!Staged) return;
        if(File.Exists(proxy))
        {
            if(Hash(proxy)!=ProxyHash) throw new Halt("加载器已改变，未删除，请检查 Win64 目录。");
            File.Delete(proxy);
        }
        Directory.Move(engine,origin);
    }
    public static bool Running()=>Discovery.Pid(Native.Exe)!=null;
    public async Task Launch(Action<string> log)
    {
        if(Running()) throw new Halt("请先正常退出游戏，再启动状态版。");
        if(!File.Exists(Native.Exe)) throw new Halt("未找到指定游戏。");
        log("启动前备份完成  "+Saves.BeforePlay());
        Restore();
        Prepare();
        try
        {
            using var steam=Process.Start(new ProcessStartInfo("steam://rungameid/4150720"){UseShellExecute=true});
            log("已请求 Steam 启动游戏。请保持助手运行，进入酒桌后按 F9 或 F8。");
            for(int i=0;i<120 && !Running();i++) await Task.Delay(1000);
            if(!Running()) throw new Halt("等待游戏启动超时。");
            while(Running()) await Task.Delay(1500);
            await Task.Delay(1200);
        }
        finally
        {
            if(!Running()) {Restore();log("加载器已收回，可照常使用 Steam。");}
        }
    }
}
