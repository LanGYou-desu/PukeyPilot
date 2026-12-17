using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using WinRT;
using PixelFormat = System.Drawing.Imaging.PixelFormat;

namespace PukeyPilot;

// Capture only the selected HWND. Never fall back to a desktop screenshot.
sealed class WindowCapture : IDisposable
{
    [ComImport, Guid("3628e81b-3cac-4c60-b7f4-23ce0e0c3356"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IGraphicsCaptureItemInterop
    {
        IntPtr CreateForWindow(IntPtr hwnd, ref Guid iid);
    }
    [DllImport("d3d11.dll")]
    static extern int D3D11CreateDevice(nint adapter,int driver,nint software,uint flags,nint levels,
        uint count,uint sdk,out nint device,out int feature,out nint context);
    [DllImport("d3d11.dll")]
    static extern int CreateDirect3D11DeviceFromDXGIDevice(nint dxgi,out nint device);
    [DllImport("dwmapi.dll")]
    static extern int DwmGetWindowAttribute(nint h,int attribute,out Native.Rect bounds,int length);
    static IDirect3DDevice Device()
    {
        Marshal.ThrowExceptionForHR(D3D11CreateDevice(0,1,0,32,0,0,7,out var raw,out _,out var context));
        nint dxgi=0,dev=0;
        try
        {
            Guid id=new("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(raw,in id,out dxgi));
            Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgi,out dev));
            return MarshalInterface<IDirect3DDevice>.FromAbi(dev);
        }
        finally
        {
            if(dev!=0) Marshal.Release(dev);
            if(dxgi!=0) Marshal.Release(dxgi);
            Marshal.Release(context);
            Marshal.Release(raw);
        }
    }

    readonly IDirect3DDevice device;
    readonly Direct3D11CaptureFramePool pool;
    readonly GraphicsCaptureSession session;
    readonly GraphicsCaptureItem item;
    readonly nint hwnd;
    readonly Rectangle crop;
    readonly Size total;

    public WindowCapture(nint hwnd, Rectangle client)
    {
        if(!GraphicsCaptureSession.IsSupported()) throw new Halt("Windows 不支持窗口捕获。");
        this.hwnd=hwnd;
        Guid iid=new("79c3f95b-31f7-4ec2-a464-632ef5d30760");
        var abi=GraphicsCaptureItem.As<IGraphicsCaptureItemInterop>().CreateForWindow(hwnd,ref iid);
        try { item=GraphicsCaptureItem.FromAbi(abi); }
        finally { if(abi!=0) Marshal.Release(abi); }
        total=new Size(item.Size.Width,item.Size.Height);
        if(total==client.Size) crop=new Rectangle(Point.Empty,total);
        else
        {
            Marshal.ThrowExceptionForHR(DwmGetWindowAttribute(hwnd,9,out var bounds,16));
            var outer=bounds.Rectangle;
            if(outer.Size!=total && Native.GetWindowRect(hwnd,out var rect) && rect.Rectangle.Size==total)
                outer=rect.Rectangle;
            if(Math.Abs(outer.Width-total.Width)>2 || Math.Abs(outer.Height-total.Height)>2 ||
                !new Rectangle(outer.Location,total).Contains(client))
                throw new Halt("窗口边框与画面尺寸不匹配，请使用无边框窗口。");
            crop=new Rectangle(client.Left-outer.Left,client.Top-outer.Top,client.Width,client.Height);
        }
        device=Device();
        try
        {
            pool=Direct3D11CaptureFramePool.CreateFreeThreaded(device,DirectXPixelFormat.B8G8R8A8UIntNormalized,2,item.Size);
            session=pool.CreateCaptureSession(item);
            session.IsCursorCaptureEnabled=false;
            session.StartCapture();
        }
        catch { Dispose(); throw; }
    }

    public async Task<Bitmap> Grab(CancellationToken ct)
    {
        // Drain old frames that may have accumulated during inference.
        for(int i=0;i<3;i++)
        {
            using var stale=pool.TryGetNextFrame();
            if(stale==null) break;
        }
        for(int retries=0;retries<100;retries++)
        {
            await Task.Delay(22,ct);
            using var frame=pool.TryGetNextFrame();
            if(frame==null) continue;
            if(frame.ContentSize.Width!=total.Width || frame.ContentSize.Height!=total.Height)
                throw new Halt("窗口尺寸已变化。");
            using var software=await SoftwareBitmap.CreateCopyFromSurfaceAsync(frame.Surface,BitmapAlphaMode.Ignore);
            var bytes=new byte[software.PixelWidth*software.PixelHeight*4];
            software.CopyToBuffer(bytes.AsBuffer());
            using var whole=new Bitmap(software.PixelWidth,software.PixelHeight,PixelFormat.Format32bppRgb);
            var bits=whole.LockBits(new Rectangle(Point.Empty,whole.Size),ImageLockMode.WriteOnly,whole.PixelFormat);
            try { Marshal.Copy(bytes,0,bits.Scan0,bytes.Length); }
            finally { whole.UnlockBits(bits); }
            var factor=Math.Min(1,Math.Min(1440.0/crop.Width,960.0/crop.Height));
            var scaled=new Bitmap((int)Math.Round(crop.Width*factor),(int)Math.Round(crop.Height*factor),PixelFormat.Format32bppRgb);
            using var g=Graphics.FromImage(scaled);
            g.InterpolationMode=InterpolationMode.HighQualityBilinear;
            g.DrawImage(whole,new Rectangle(Point.Empty,scaled.Size),crop,GraphicsUnit.Pixel);
            return scaled;
        }
        throw new Halt("未收到新的游戏画面，请检查窗口模式和系统捕获权限。");
    }
    public void Dispose()
    {
        session?.Dispose();
        pool?.Dispose();
        device?.Dispose();
    }
}

static class ScreenGuard
{
    static readonly string[] blocked=[
        "存档","读档","保存数据","读取数据","删除数据","游戏设置","返回标题","返回主菜单","退出游戏","重新开始",
        "开始新游戏","新游戏","继续游戏","游戏结束","跳过剧情","游戏选项","返回桌面","载入游戏","结束游戏",
        "セーブデータ","ロードする","タイトルへ","ゲーム終了","ニューゲーム","設定画面","ゲームオーバー",
        "存檔","讀檔","遊戲設定","結束遊戲","繼續遊戲","返回標題",
        "savegame","loaddata","loadgame","savedata","newgame","mainmenu","returntotitle","quitgame","exitgame",
        "gameover","deletesave","settings","steamoverlay","steamcommunity","steam社区"];
    public static bool Forbidden(string text)
    {
        var clean=string.Concat(text.Where(c=>!char.IsWhiteSpace(c))).ToLowerInvariant();
        return blocked.Any(clean.Contains);
    }
    static readonly OcrEngine engine = OcrEngine.TryCreateFromLanguage(new Windows.Globalization.Language("zh-CN"))
        ?? OcrEngine.TryCreateFromUserProfileLanguages() ?? throw new Halt("系统缺少 OCR 语言包。");
    public static async Task Validate(Bitmap bmp)
    {
        int high=0,low=765;
        for(int y=0;y<bmp.Height;y+=17)
        for(int x=0;x<bmp.Width;x+=17)
        {
            var px=bmp.GetPixel(x,y);
            var sum=px.R+px.G+px.B;
            low=Math.Min(low,sum);
            high=Math.Max(high,sum);
        }
        if(high-low<90) throw new Halt("捕获到空白画面。");
        var bits=bmp.LockBits(new Rectangle(Point.Empty,bmp.Size),ImageLockMode.ReadOnly,PixelFormat.Format32bppRgb);
        var raw=new byte[bmp.Width*bmp.Height*4];
        try { Marshal.Copy(bits.Scan0,raw,0,raw.Length); }
        finally { bmp.UnlockBits(bits); }
        using var s=SoftwareBitmap.CreateCopyFromBuffer(raw.AsBuffer(),BitmapPixelFormat.Bgra8,bmp.Width,bmp.Height,BitmapAlphaMode.Ignore);
        var text=(await engine.RecognizeAsync(s)).Text;
        if(Forbidden(text)) throw new Halt("本地文字识别发现菜单或敏感操作，已停止。");
    }
}
