using System.Globalization;
using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Text;
namespace ZBeat;
static class Program {
    [STAThread]
    static int Main(string[] a){
        ApplicationConfiguration.Initialize();
        CultureInfo.CurrentCulture=CultureInfo.InvariantCulture;
        string Read(string k,string def=""){int i=Array.IndexOf(a,k);return i>=0&&i+1<a.Length?a[i+1]:def;}
        if(a.Contains("--preview")){
            using var ui=new Dashboard();ui.CreateControl();_ = ui.Handle;void Setup(Control root){_=root.Handle;foreach(Control c in root.Controls)Setup(c);}Setup(ui);
            using var bm=new Bitmap(ui.Width,ui.Height);
            ui.DrawToBitmap(bm,new Rectangle(0,0,bm.Width,bm.Height));
            bm.Save(Read("--preview"),System.Drawing.Imaging.ImageFormat.Png);
            return 0;
        }
        if(a.Contains("--test")){
            string log=Read("--report",Path.Combine(Path.GetTempPath(),"ZBeat-check.txt"));
            try{File.WriteAllText(log,Checks.Run(Read("--sample")),Encoding.UTF8);return 0;}
            catch(Exception e){File.WriteAllText(log,e.ToString());return 2;}
        }
        using var mutex=new Mutex(true,@"Local\ZBeatPlayer_44A",out bool owner);
        if(!owner){if(a.Length==0)MessageBox.Show("助手已经在运行，请切到原窗口。","ZBeat");return 3;}
        if(a.Contains("--probe")||a.Contains("--play")){
            string dir=Read("--folder",Player.DataDir);
            Directory.CreateDirectory(dir);
            var options=new Options(!a.Contains("--play"),Math.Clamp(int.Parse(Read("--offset","0")),-120,120),
                Math.Clamp(double.Parse(Read("--release","0.93")),.75,1),Math.Clamp(int.Parse(Read("--seconds","210")),1,360),dir,a.Contains("--diagnostic"),a.Contains("--wgc"));
            string result="启动时未检测到前台绝区零，未发送输入。"; int code=4;
            Thread t=new(()=>{try {
                var game=Native.Target.Find();
                if(game!=null){result=new Player(options,_=>{}).Play(game,CancellationToken.None);code=0;}
            }catch(Exception e){result=e.ToString();code=1;}});
            t.SetApartmentState(ApartmentState.MTA);t.Start();t.Join();
            File.WriteAllText(Path.Combine(dir,"last.txt"),result);return code;
        }
        Application.Run(new Dashboard());return 0;
    }
}
internal enum StartDecision { Wait, Cancel, CheckGame }
internal sealed class Dashboard:Form {
    readonly System.Windows.Forms.Timer timer=new(){Interval=45};
    readonly Label state=new(),detail=new();
    readonly NumericUpDown offset=new(),release=new();
    readonly CheckBox dry=new();
    readonly Button action=new(),log=new();
    CancellationTokenSource? cancel;
    bool last,armed,closing;
    double expires;
    static Color Bg=Color.FromArgb(19,22,29),Card=Color.FromArgb(33,38,48),Ink=Color.FromArgb(241,246,250),Dim=Color.FromArgb(177,190,204),Accent=Color.FromArgb(178,245,80);
    static Font F(float size,bool bold=false)=>new("Microsoft YaHei UI",size,bold?FontStyle.Bold:FontStyle.Regular,GraphicsUnit.Pixel);
    Label Txt(string s, int x,int y,int w,int h,float sz,Color c,bool bold=false,Label? label=null) {
        var b=label??new Label();b.AutoSize=false;b.BackColor=Color.Transparent;b.TextAlign=ContentAlignment.MiddleLeft;b.Text=s;b.Font=F(sz,bold);b.SetBounds(x,y,w,h);b.ForeColor=c;Controls.Add(b);return b;
    }
    void Num(NumericUpDown n,int x,int low,int high,int val){
        n.Minimum=low;n.Maximum=high;n.Value=val;n.Font=F(18,true);n.BackColor=Card;n.ForeColor=Ink;n.BorderStyle=BorderStyle.FixedSingle;n.SetBounds(x,238,126,37);n.TextAlign=HorizontalAlignment.Center;Controls.Add(n);
    }
    void Btn(Button b,string txt,int x,int y,int w,Color color,Color text) {
        b.FlatStyle=FlatStyle.Flat;b.FlatAppearance.BorderSize=0;b.Text=txt;b.BackColor=color;b.ForeColor=text;b.Cursor=Cursors.Hand;b.Font=F(16,true);b.SetBounds(x,y,w,46);Controls.Add(b);
    }
    public Dashboard(){
        SuspendLayout(); AutoScaleMode=AutoScaleMode.None;
        ClientSize=new Size(604,450);Text="ZBeat  ·  绝区零音游助手";FormBorderStyle=FormBorderStyle.FixedSingle;MaximizeBox=false;
        BackColor=Bg;ForeColor=Ink;Font=F(14);DoubleBuffered=true;StartPosition=FormStartPosition.CenterScreen;
        Txt("ZBEAT    /    绝区零    ·    3.4",28,16,480,26,14,Accent,true);
        Txt("满格音浪大作战",26,45,450,47,31,Ink,true);
        Txt("手动选曲  ·  倒计时按 F8  ·  只操作空格键",29,92,555,25,15,Dim);
        Txt("未启动",43,137,510,30,19,Accent,true,state);
        Txt("先把游戏切到前台，进入演出后按 F8。",44,167,520,26,14,Ink,false,detail);
        Txt("按键偏移（毫秒）",28,208,186,27,14,Dim);
        Txt("松键进度（%）",223,208,169,27,14,Dim);
        Num(offset,29,-120,120,0);Num(release,224,75,100,93);
        dry.SetBounds(413,235,174,36);dry.Text="只识别，不按键";dry.ForeColor=Ink;dry.Font=F(15);Controls.Add(dry);
        Txt("偏移为负会提前，为正会延后。首次建议保持默认值。",28,277,560,31,14,Dim);
        Btn(action,"等待切入游戏",28,319,351,Accent,Bg);Btn(log,"查看日志",396,319,178,Card,Ink);
        Txt("F8  开始 / 停止      F12 或 Esc  急停      切出游戏立即松键",28,380,560,24,14,Ink,true);
        Txt("请用 16∶9 窗口。每次运行只处理一首，成绩以游戏结算为准。",28,409,565,22,13,Dim);
        log.Click+=(_,_)=>{if(cancel!=null)return;Directory.CreateDirectory(Player.DataDir);Process.Start(new ProcessStartInfo(Player.DataDir){UseShellExecute=true});};
        action.Click+=(_,_)=>{if(cancel!=null||armed)Stop();else {armed=true;expires=Native.Clock+30000;state.Text="等待游戏前台";detail.Text="请在 30 秒内切回游戏，并开始挑战。再次点击可取消。";action.Text="取消等待";}};
        FormClosing+=(_,e)=>{armed=false;if(cancel!=null){e.Cancel=true;closing=true;Stop();}};
        timer.Tick+=(_,_)=>Poll();timer.Start();
        float k=DeviceDpi/96f;
        if(k!=1){
            ClientSize=new Size((int)(604*k),(int)(450*k));
            foreach(Control c in Controls) {
                var old=c.Font;c.Font=F(old.Size*k,old.Bold);
                c.SetBounds((int)(c.Left*k),(int)(c.Top*k),(int)(c.Width*k),(int)(c.Height*k));
            }
        }
        ResumeLayout(true);
    }
    protected override void OnPaint(PaintEventArgs e) {
        base.OnPaint(e);float d=DeviceDpi/96f;
        e.Graphics.ScaleTransform(d,d);using var b=new SolidBrush(Card);e.Graphics.FillRectangle(b,28,130,546,68);
        using var p=new Pen(Accent,4);e.Graphics.DrawLine(p,29,130,29,198);
        e.Graphics.SmoothingMode=SmoothingMode.AntiAlias;
        for(int i=0;i<7;i++){int x=440+i*19;int h=new[]{6,15,26,12,22,17,7}[i];e.Graphics.DrawLine(p,x,69-h/2,x,69+h/2);}
    }
    void Stop(){
        armed=false;if(cancel!=null){cancel.Cancel();return;}
        state.Text="已取消";detail.Text="仅在绝区零位于前台时响应 F8。";action.Text="等待切入游戏";
    }
    // Alt+Tab is allowed while waiting, but it must stop an active performance.
    internal static StartDecision Decide(bool armed,bool hit,bool stop,bool modifier,bool expired){
        if(armed&&(hit||stop||expired))return StartDecision.Cancel;
        if(stop||modifier||(!armed&&!hit))return StartDecision.Wait;
        return StartDecision.CheckGame;
    }
    void Poll(){
        bool pressed=Native.Key(0x77);bool hit=pressed&&!last;last=pressed;
        if(cancel!=null){if(hit||Native.Cancel)cancel.Cancel();return;}
        switch(Decide(armed,hit,Native.StopKey,Native.Modifier,expires<Native.Clock)) {
            case StartDecision.Cancel: Stop();return;
            case StartDecision.Wait: return;
        }
        var game=Native.Target.Find();if(game==null){if(hit&&!armed)detail.Text="未识别到前台绝区零窗口，没有发送按键。";return;}
        Begin(game);
    }
    async void Begin(Native.Target game){
        armed=false;cancel=new();var tok=cancel.Token;
        offset.Enabled=release.Enabled=dry.Enabled=log.Enabled=false;action.Text="停止运行";
        var opts=new Options(dry.Checked,(int)offset.Value,(double)release.Value/100,260,Player.DataDir);
        state.Text=opts.Probe?"仅识别":"已启动";detail.Text="等待唱片与光柱出现…";
        try{
            var runner=new Player(opts,s=>BeginInvoke((Action)(()=>{if(cancel!=null)detail.Text=s;})));
            detail.Text=await Task.Run(()=>runner.Play(game,tok));state.Text="已停止";
        }catch(Exception e){state.Text="已停止";detail.Text=e.Message;}
        finally{
            cancel.Dispose();cancel=null;last=Native.Key(0x77);
            offset.Enabled=release.Enabled=dry.Enabled=log.Enabled=true;action.Text="等待切入游戏";
            if(closing)Close();
        }
    }
}
