using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace PukeyPilot;

static class Native
{
    public const string Game = "PUKEY_GODDESS_SHOT_TRICK";
    public static readonly string Root = Discovery.Resolve();
    public static readonly string Exe = Root.Length==0?"":Discovery.Binary(Root);
    [StructLayout(LayoutKind.Sequential)]
    public struct Rect
    {
        public int Left,Top,Right,Bottom;
        public readonly Rectangle Rectangle => Rectangle.FromLTRB(Left,Top,Right,Bottom);
    }
    [DllImport("user32.dll")] public static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint hwnd,out int pid);
    [DllImport("user32.dll")] static extern bool GetClientRect(nint hwnd,out Rect rect);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(nint hwnd,out Rect rect);
    [DllImport("user32.dll")] static extern bool ClientToScreen(nint hwnd,ref Point pt);
    [DllImport("user32.dll")] public static extern nint WindowFromPoint(Point pt);
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x,int y);
    [DllImport("user32.dll")] public static extern bool PostMessageW(nint hwnd,uint msg,nint wp,nint lp);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
    public static bool Held(Keys key) => GetAsyncKeyState((int)key)<0;
    public static Rectangle Client(nint h)
    {
        var origin=new Point();
        if(!GetClientRect(h,out var rect) || !ClientToScreen(h,ref origin))
            throw new Halt("游戏窗口已关闭。");
        return new Rectangle(origin,rect.Rectangle.Size);
    }
    public static int Pid(nint h) { GetWindowThreadProcessId(h,out int p); return p; }
    public static nint FindGame()
    {
        var h=GetForegroundWindow();
        if(h==0 || Pid(h)==0) throw new Halt("请切换至游戏内的对局画面。");
        using var process=Process.GetProcessById(Pid(h));
        if(!string.Equals(process.MainModule?.FileName,Exe,StringComparison.OrdinalIgnoreCase) || process.MainWindowHandle!=h)
            throw new Halt("仅接受指定安装目录的游戏主窗口。");
        return h;
    }
}

static class Saves
{
    public static readonly string Home=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"PukeyPilot");
    public static string BeforePlay()
    {
        string source=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            @"AppData\LocalLow\AllianceArts",Native.Game);
        if(!Directory.Exists(source)) throw new Halt("无法找到存档目录，未启用自动操作。");
        return Snapshot(source,Path.Combine(Home,"Backups"));
    }
    static string Digest(string path)
    {
        using var input=File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(input));
    }
    public static string Snapshot(string source,string root)
    {
        var files=Directory.GetFiles(source,"*.sav");
        if(!files.Any(f=>Path.GetFileName(f).Equals("GameData.sav",StringComparison.OrdinalIgnoreCase)))
            throw new Halt("未找到 GameData.sav，无法确认备份。");
        var dest=Path.Combine(root,DateTime.Now.ToString("yyyyMMdd-HHmmss-fffffff"));
        Directory.CreateDirectory(dest);
        var rows=new List<string>();
        foreach(var src in files)
        {
            string name=Path.GetFileName(src),copy=Path.Combine(dest,name);
            var hash=Digest(src);
            File.Copy(src,copy,false);
            if(Digest(copy)!=hash || Digest(src)!=hash) throw new Halt("存档发生变化，备份未通过校验。");
            rows.Add($"{hash}  {name}");
        }
        File.WriteAllLines(Path.Combine(dest,"SHA256.txt"),rows);
        return dest;
    }
}

interface IGameInput
{
    void Check();
    Task Press(string action,CancellationToken ct);
}
sealed class GameTable : ITable,IDisposable,IGameInput
{
    readonly nint hwnd;
    readonly int pid;
    readonly Rectangle bounds;
    readonly WindowCapture? capture;
    Point expected;
    public GameTable(nint window,bool visual)
    {
        hwnd=window;
        pid=Native.Pid(hwnd);
        bounds=Native.Client(hwnd);
        if(bounds.Width<800 || bounds.Height<450 || !Screen.FromHandle(hwnd).Bounds.Contains(bounds))
            throw new Halt("请让游戏客户区完整显示在一块屏幕内，至少 800×450。");
        expected=Cursor.Position;
        Check();
        if(visual) capture=new WindowCapture(hwnd,bounds);
    }
    public void Check()
    {
        if(hwnd!=Native.GetForegroundWindow() || Native.Pid(hwnd)!=pid || Native.Client(hwnd)!=bounds)
            throw new Halt("游戏失去焦点、移动或缩放，已停止。");
        if(Native.Held(Keys.Escape) || Native.Held(Keys.F10) || Native.Held(Keys.LButton) ||
           Native.Held(Keys.RButton) || Native.Held(Keys.Menu) || Native.Held(Keys.ControlKey) || Native.Held(Keys.ShiftKey)
           || Native.Held(Keys.W) || Native.Held(Keys.A) || Native.Held(Keys.S) || Native.Held(Keys.D)
           || Native.Held(Keys.Enter) || Native.Held(Keys.Tab) || Native.Held(Keys.Space) || Native.Held(Keys.O))
            throw new Halt("检测到手动接管。");
        var now=Cursor.Position;
        if(Math.Abs(now.X-expected.X)>6 || Math.Abs(now.Y-expected.Y)>6)
            throw new Halt("鼠标已移动，交还手动操作。");
    }
    public async Task<Bitmap> Observe(CancellationToken ct)
    {
        Check();
        var bmp=await capture!.Grab(ct);
        try
        {
            await ScreenGuard.Validate(bmp);
            ct.ThrowIfCancellationRequested();
            Check();
            return bmp;
        }
        catch { bmp.Dispose(); throw; }
    }
    public async Task Act(Move action,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Check();
        var pt=action.PointIn(bounds.Size);
        var pos=new Point(bounds.X+pt.X,bounds.Y+pt.Y);
        if(Native.WindowFromPoint(pos)!=hwnd || !Native.SetCursorPos(pos.X,pos.Y))
            throw new Halt("目标被遮挡或鼠标无法定位。");
        expected=pos;
        await Task.Delay(110,ct);
        Check();
        if(Native.WindowFromPoint(pos)!=hwnd || action.Action!="click")
        {
            if(action.Action=="hover") return;
            throw new Halt("落点已被遮挡。");
        }
        ct.ThrowIfCancellationRequested();
        await SendClick(hwnd,pt);
    }
    internal static async Task SendClick(nint hwnd,Point pt)
    {
        var lp=(nint)((pt.Y<<16)|pt.X);
        // Target the game's message queue only, even if focus changes between down and up.
        if(!Native.PostMessageW(hwnd,0x0201,1,lp)) throw new Halt("窗口拒绝单击。");
        try { await Task.Delay(65); }
        finally { if(!Native.PostMessageW(hwnd,0x0202,0,lp)) throw new Halt("无法释放游戏内单击。"); }
    }
    [DllImport("user32.dll")] static extern uint MapVirtualKeyW(uint code,uint kind);
    public async Task Press(string action,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Check();
        await SendKey(hwnd,action);
    }
    internal static async Task SendKey(nint hwnd,string action)
    {
        Keys key=action switch { "up"=>Keys.W,"down"=>Keys.S,"left"=>Keys.A,"right"=>Keys.D,
            "confirm"=>Keys.Enter,_=>throw new Halt("无效按键。") };
        var lp=(nint)(1|(MapVirtualKeyW((uint)key,0)<<16));
        if(!Native.PostMessageW(hwnd,0x100,(int)key,lp)) throw new Halt("游戏窗口拒绝按键。");
        try { await Task.Delay(80); }
        finally { if(!Native.PostMessageW(hwnd,0x101,(int)key,lp|unchecked((int)0xc0000000))) throw new Halt("无法释放按键。"); }
    }
    public void Dispose()=>capture?.Dispose();
}
