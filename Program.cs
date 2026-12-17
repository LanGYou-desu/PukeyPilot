using System.Diagnostics;
using System.Text.Json;
namespace PukeyPilot;

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        if(args is ["--ui-test"])
        {
            using var demo=new Dashboard(true){Opacity=0,ShowInTaskbar=false};
            demo.Show();
            Application.DoEvents();
            using var image=new Bitmap(demo.Width,demo.Height);
            demo.DrawToBitmap(image,new Rectangle(Point.Empty,demo.Size));
            image.Save(Path.Combine(AppContext.BaseDirectory,"layout.png"),System.Drawing.Imaging.ImageFormat.Png);
            return 0;
        }
        if(args is ["--self-test"] or ["--capture-test"])
        {
            var report=new List<string>();
            int result=1;
            using var mock=new MockWindow{ClientSize=new Size(880,510),Text="PukeyPilot · 本地窗口测试",
                BackColor=Color.DarkSlateBlue,ShowInTaskbar=false,Opacity=args[0]=="--self-test"?0:1};
            mock.Controls.Add(new Label{Text="模拟对局  本机测试",AutoSize=true,Location=new Point(160,150),
                Font=new Font("Microsoft YaHei UI",32),ForeColor=Color.White});
            mock.Shown+=async (_,_)=>{
                try
                {
                    if(args[0]=="--self-test")
                    {
                        await Simulation.Run(report.Add,CancellationToken.None,true);
                        Simulation.Files(report.Add);
                        await GameTable.SendKey(mock.Handle,"left");
                        await GameTable.SendKey(mock.Handle,"confirm");
                        await GameTable.SendClick(mock.Handle,new Point(50,50));
                        await Task.Delay(100);
                        if(!mock.InputEvents.SequenceEqual(new int[]{65,-65,13,-13,1000,-1000}))
                            throw new Exception("Mock window events "+string.Join(',',mock.InputEvents));
                        report.Add("PASS navigation, confirm and mouse messages on test window");
                    }
                    else
                    {
                        await Task.Delay(450);
                        using var capture=new WindowCapture(mock.Handle,Native.Client(mock.Handle));
                        using var bmp=await capture.Grab(CancellationToken.None);
                        await ScreenGuard.Validate(bmp);
                        if(bmp.Size!=mock.ClientSize) throw new Exception("Wrong size");
                        report.Add("PASS HWND capture + OCR "+bmp.Size);
                    }
                    result=0;
                }
                catch(Exception e){report.Add(e.ToString());}
                finally {mock.Close();}
            };
            Application.Run(mock);
            File.WriteAllLines(Path.Combine(AppContext.BaseDirectory,args[0][2..]+".txt"),report);
            return result;
        }
        using var single=new Mutex(true,@"Local\PukeyPilot-4150720",out var own);
        if(!own) return 0;
        Application.Run(new Dashboard());
        return 0;
    }
}

sealed class MockWindow:Form
{
    internal readonly List<int> InputEvents=[];
    protected override void WndProc(ref Message m)
    {
        if(m.Msg==0x100 || m.Msg==0x101) InputEvents.Add((int)m.WParam*(m.Msg==0x100?1:-1));
        if(m.Msg==0x201 || m.Msg==0x202) InputEvents.Add(m.Msg==0x201?1000:-1000);
        base.WndProc(ref m);
    }
    protected override bool IsInputKey(Keys keyData)=>true;
}

sealed partial class Dashboard : Form
{
    readonly TextBox url=new(){PlaceholderText="填写 /v1 基址或完整 /chat/completions 地址"};
    readonly ComboBox model=new(){DropDownStyle=ComboBoxStyle.DropDown,MaxDropDownItems=12};
    readonly CheckBox skip=new(){Text="自动跳过出牌动画",Checked=true,AutoSize=true};
    readonly NumericUpDown coins=new(){Maximum=99999,Minimum=0,Increment=10};
    readonly Label gameInfo=new(){AutoEllipsis=true};
    long scanAt;
    readonly TextBox secret=new(){UseSystemPasswordChar=true,PlaceholderText="仅本次使用，可留空"};
    readonly ComboBox mode=new(){DropDownStyle=ComboBoxStyle.DropDownList};
    readonly ComboBox goal=new(){DropDownStyle=ComboBoxStyle.DropDownList};
    readonly CheckBox live=new(){Text="本次允许调用所填接口并启用游戏热键",AutoSize=true};
    readonly RichTextBox output=new(){ReadOnly=true,BorderStyle=BorderStyle.None,BackColor=Color.FromArgb(242,245,249),ForeColor=Color.FromArgb(27,47,68)};
    readonly Button start=new(){Text="启动状态版"};
    readonly Button test=new(){Text="本地模拟"};
    readonly Button stop=new(){Text="停止  F10"};
    readonly System.Windows.Forms.Timer pulse=new(){Interval=45};
    readonly Loader loader=Loader.Installed();
    readonly string settings=Path.Combine(Saves.Home,"settings.json");
    bool launched,busy,wasStart,wasPreview,wasInspect;
    CancellationTokenSource? cancel;
    GameTable? table;
    public Dashboard(bool testing=false)
    {
        Text="PukeyPilot   /   酒鬼女神的酒诡";
        Font=new Font("Microsoft YaHei UI",10);
        AutoScaleMode=AutoScaleMode.Dpi;
        AutoScaleDimensions=new SizeF(96,96);
        ClientSize=new Size(680,690);
        FormBorderStyle=FormBorderStyle.FixedSingle;
        StartPosition=FormStartPosition.CenterScreen;
        MaximizeBox=false;
        BackColor=Color.White;
        ForeColor=Color.FromArgb(28,49,69);
        void Place(Control c,int x,int y,int w,int h)
        {
            c.SetBounds(x,y,w,h);Controls.Add(c);
        }
        void LabelAt(string title,int x,int y,int width=620,int height=26,float size=10)
        {
            Place(new Label{Text=title,Font=new Font(Font.FontFamily,size),AutoEllipsis=true},x,y,width,height);
        }
        LabelAt("PukeyPilot    /    单局托管",26,16,610,38,16);
        LabelAt("F7  本地读局     F8  自动对局     F9  只看建议     F10  停止     切窗或动鼠标即停",28,62);
        mode.Items.AddRange(["本地策略 · 无需 API","游戏状态 · 文本 API","窗口识图 · 视觉 API"]);
        goal.Items.AddRange(["稳妥取胜","争取超醉 +10","优先灌高酒度"]);
        goal.SelectedIndex=0;
        mode.SelectedIndex=0;
        LabelAt("接入方式",28,106,95);Place(mode,128,100,250,32);
        LabelAt("目标",407,106,55);Place(goal,465,100,187,32);
        LabelAt("API URL",28,150,100);Place(url,128,146,524,30);
        LabelAt("API Key",28,192,100);Place(secret,128,188,388,30);
        LabelAt("模型名称",28,234,100);Place(model,128,230,388,30);
        var list=new Button{Text="读取模型列表"};
        var probe=new Button{Text="测试连接"};
        Place(list,528,186,124,34);Place(probe,528,228,124,34);
        LabelAt("本次硬币预算",28,280,127);
        Place(coins,160,275,105,28);LabelAt("0 仅允许免费操作",276,280,180);
        Place(skip,467,276,178,30);
        Place(live,28,317,612,28);
        gameInfo.Font=new Font(Font.FontFamily,8.5f);Place(gameInfo,28,354,624,28);
        var save=new Button{Text="保存地址和模型"};
        int x=28;
        foreach(var b in new[]{test,save,start,stop})
        {
            Place(b,x,392,148,40);x+=159;
            b.FlatStyle=FlatStyle.Flat;b.FlatAppearance.BorderSize=0;
            b.BackColor=b==start?Color.FromArgb(16,101,94):Color.FromArgb(226,236,242);
            b.ForeColor=b==start?Color.White:ForeColor;
        }
        Place(output,28,450,624,216);
        output.Font=new Font(Font.FontFamily,9.5f);
        test.Click+=async (_,_)=>await Run(false,true);
        start.Click+=async (_,_)=>{
            if(launched || busy) return;
            launched=true;start.Enabled=false;
            try {await loader.Launch(Log);}
            catch(Exception e){Error(e);}
            finally {launched=false;start.Enabled=mode.SelectedIndex!=2;}
        };
        save.Click+=(_,_)=>{
            try
            {
                var api=GetApi();
                Directory.CreateDirectory(Saves.Home);
                File.WriteAllText(settings,JsonSerializer.Serialize(new[]{api.Url.AbsoluteUri,api.Model}));
                Log("已保存地址和模型名称。密钥不会写入磁盘。");
            }
            catch(Exception e){Error(e);}
        };
        stop.Click+=(_,_)=>{cancel?.Cancel();live.Checked=false;};
        live.CheckedChanged+=(_,_)=>{if(!live.Checked) cancel?.Cancel();};
        void ChangeMode()
        {
            live.Checked=false;
            start.Enabled=!launched && mode.SelectedIndex!=2;
            list.Enabled=probe.Enabled=url.Enabled=model.Enabled=secret.Enabled=save.Enabled=mode.SelectedIndex!=0;
            coins.Enabled=skip.Enabled=mode.SelectedIndex!=2;
            live.Text=mode.SelectedIndex==0?"启用本地托管热键，不发送网络请求":"本次允许调用所填接口并启用游戏热键";
        }
        ChangeMode();
        async Task Query(bool fetch)
        {
            if(busy || mode.SelectedIndex==0) return;
            using var cts=new CancellationTokenSource(TimeSpan.FromSeconds(35));
            busy=true;cancel=cts;
            var watch=Stopwatch.StartNew();
            list.Enabled=probe.Enabled=mode.Enabled=url.Enabled=model.Enabled=secret.Enabled=false;
            try
            {
                using var api=new Brain(fetch?Endpoint.Parse(url.Text,"list",secret.Text):GetApi());
                if(fetch)
                {
                    Log("正在读取模型列表…");
                    var ids=await api.Models(cts.Token);
                    var selected=model.Text;
                    model.Items.Clear();model.Items.AddRange(ids);
                    model.Text=ids.Contains(selected)?selected:ids[0];
                    Log($"已读取 {ids.Length} 个模型，耗时 {watch.ElapsedMilliseconds} ms。请选择模型后测试连接。");
                }
                else
                {
                    Log("正在测试模型调用，只发送合成测试数据…");
                    await api.Probe(mode.SelectedIndex==2,cts.Token);
                    Log($"模型调用和决策格式检查通过，耗时 {watch.ElapsedMilliseconds} ms。");
                }
            }
            catch(Exception e){Error(e);}
            finally{busy=false;cancel=null;list.Enabled=probe.Enabled=mode.Enabled=url.Enabled=model.Enabled=secret.Enabled=true;}
        }
        list.Click+=async (_,_)=>await Query(true);
        model.DropDown+=(_,_)=>{
            if(busy || model.Items.Count>0 || mode.SelectedIndex==0 || url.TextLength==0)return;
            BeginInvoke(async ()=>{
                model.DroppedDown=false;
                await Query(true);
                if(model.Items.Count>0 && model.Enabled)model.DroppedDown=true;
            });
        };
        probe.Click+=async (_,_)=>await Query(false);
        foreach(Control c in new Control[]{url,model,secret})c.TextChanged+=(_,_)=>live.Checked=false;
        url.TextChanged+=(_,_)=>{model.Items.Clear();secret.Clear();};
        secret.TextChanged+=(_,_)=>{var old=model.Text;model.Items.Clear();model.Text=old;};
        skip.CheckedChanged+=(_,_)=>live.Checked=false;
        coins.ValueChanged+=(_,_)=>live.Checked=false;
        mode.SelectedIndexChanged+=(_,_)=>ChangeMode();
        goal.SelectedIndexChanged+=(_,_)=>live.Checked=false;
        pulse.Tick+=Tick;
        Shown+=(_,_)=>{
            try
            {
                if(!testing && File.Exists(settings) && JsonSerializer.Deserialize<string[]>(File.ReadAllText(settings)) is [var u,var m])
                    {url.Text=u;model.Text=m;}
                if(!testing && loader.Staged && !Loader.Running()) {loader.Restore();Log("已收回上次退出时遗留的加载器。");}
            }
            catch(Exception e){Error(e);}
            Log("本地策略直接在电脑上计算。选择目标后点击「启动状态版」，勾选启用热键。");
            Log("状态版启动期间会临时加载 UE4SS，退出游戏后自动收回。识图模式会把游戏窗口截图发送到所填接口。");
            Log("状态版可按 F7 离线读取控件，不调用模型。进入对局后再按热键。游戏本身仍会自动存档。");
            UpdateGame();
            if(!testing) pulse.Start();
        };
        FormClosing+=(_,e)=>{
            if(e.CloseReason==CloseReason.UserClosing && (busy || launched))
            {
                cancel?.Cancel();
                e.Cancel=true;
                Log(launched?"请先正常退出游戏，等待加载器收回后再关闭。":"正在停止。请稍后关闭。");
            }
        };
        FormClosed+=(_,_)=>pulse.Dispose();
    }
    void UpdateGame()
    {
        var pid=Discovery.Pid(Native.Exe);

        gameInfo.Text=Native.Exe==""?"未检测到 Steam 安装。请检查库目录并重启助手。":
            (pid.HasValue?$"已识别 PID {pid}":"等待游戏启动")+"    "+Native.Root;
        scanAt=Environment.TickCount64+2000;
    }
    Endpoint GetApi()=>Endpoint.Parse(url.Text,model.Text,secret.Text);
    void Log(string msg)
    {
        if(output.TextLength>30000) output.Clear();
        output.AppendText($"{DateTime.Now:HH:mm:ss}   {msg}\n");
        output.ScrollToCaret();
    }
    void Error(Exception e)=>Log(e switch{
        Halt=>e.Message,OperationCanceledException=>"已停止或请求超时。",
        HttpRequestException=>"无法访问所填模型地址，请检查网络和服务。",
        JsonException or KeyNotFoundException=>"模型响应格式不兼容，已停止。",
        _=>$"已停止。{e.GetType().Name}  0x{e.HResult:X8}"
    });
    async void Tick(object? sender,EventArgs e)
    {
        if(Environment.TickCount64>scanAt)UpdateGame();
        if(busy && cancel?.IsCancellationRequested==false)
        {
            if(Native.Held(Keys.F10)) cancel.Cancel();
            else if(table!=null)
            {
                try {table.Check();}
                catch(Exception x){Error(x);cancel.Cancel();}
            }
        }
        bool a=Native.Held(Keys.F8),b=Native.Held(Keys.F9),c=Native.Held(Keys.F7);
        bool inspect=c&&!wasInspect && mode.SelectedIndex!=2;
        wasInspect=c;
        var begin=a&&!wasStart || b&&!wasPreview;
        wasStart=a;wasPreview=b;
        if(inspect && !busy) await Run(true,false,true);
        else if(begin && live.Checked && !busy && !Native.Held(Keys.F10)) await Run(b,false);
    }
    async Task Run(bool preview,bool mock,bool inspect=false)
    {
        if(busy)return;
        busy=true;test.Enabled=false;
        using var cts=new CancellationTokenSource();
        cancel=cts;
        try
        {
            if(mock){await Simulation.Run(Log,cts.Token);return;}
            var h=Native.FindGame();
            if(inspect)
            {
                table=new GameTable(h,false);
                var snapshot=await new StateTable(table).Read(cts.Token);
                Log("本地状态，不调用模型、不操作游戏\n"+snapshot);
                return;
            }
            var visual=mode.SelectedIndex==2;
            var target=(Goal)goal.SelectedIndex;
            using var brain=mode.SelectedIndex==0?null:new Brain(GetApi(),target);
            if(!preview) Log("托管前备份完成  "+Saves.BeforePlay());
            table=new GameTable(h,visual);
            if(visual) await Pilot.Run(table,brain!,preview,Log,cts.Token);
            else await StatePilot.Run(new StateTable(table),(IPolicy?)brain??new LocalPolicy(target),preview,Log,cts.Token,410,skip.Checked,(int)coins.Value);
            Log(preview?"仅建议，未执行。":"本次托管已结束。");
        }
        catch(Exception e){Error(e);}
        finally
        {
            table?.Dispose();table=null;
            cancel=null;test.Enabled=true;busy=false;
        }
    }
}
