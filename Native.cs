using System.Runtime.InteropServices;
using System.Text;
using System.Diagnostics;
using System.Drawing.Imaging;

namespace ZBeat;
internal static class Native
{
    [DllImport("user32")] internal static extern nint GetForegroundWindow();
    [DllImport("user32")] internal static extern bool IsIconic(nint h);
    [DllImport("user32")] internal static extern uint GetWindowThreadProcessId(nint h, out uint pid);
    [DllImport("user32")] internal static extern short GetAsyncKeyState(int key);
    [DllImport("user32", SetLastError=true)] static extern uint SendInput(uint count,ref Input input,int size);
    [DllImport("winmm")] internal static extern uint timeBeginPeriod(uint period);
    [DllImport("winmm")] internal static extern uint timeEndPeriod(uint period);
    [StructLayout(LayoutKind.Explicit, Size=40)] struct Input {
        [FieldOffset(0)] public uint type;
        [FieldOffset(10)] public ushort scan;
        [FieldOffset(12)] public uint flags;
    }
    internal static double Clock => Stopwatch.GetTimestamp()*(1000d/Stopwatch.Frequency);
    internal static bool Key(int key) => GetAsyncKeyState(key)<0;
    internal static bool StopKey => Key(0x1B)||Key(0x7B);
    internal static bool Modifier => Key(0x11)||Key(0x12)||Key(0x5B)||Key(0x5C);
    internal static bool Cancel => StopKey||Modifier;
    internal sealed record Target(nint Window,uint Pid) {
        internal static Target? Find() {
            nint w=GetForegroundWindow(); if(w==0||IsIconic(w))return null;
            GetWindowThreadProcessId(w,out uint id);
            try {
                using var p=Process.GetProcessById((int)id);
                if(p.MainWindowHandle!=w||!p.ProcessName.Equals("ZenlessZoneZero",StringComparison.OrdinalIgnoreCase))return null;
                if(p.MainWindowTitle.Trim() is not ("绝区零" or "Zenless Zone Zero" or "絕區零"))return null;
                return new(w,id);
            } catch {return null;}
        }
        internal bool Active {
            get {
                if (GetForegroundWindow()!=Window || IsIconic(Window))return false;
                return GetWindowThreadProcessId(Window,out uint pid)!=0 && pid==Pid;
            }
        }
        internal void Space(bool down) {
            var key=new Input{type=1,scan=0x39,flags=down?8u:10u};
            if(down && (Cancel || !Active || Key(32)))throw new OperationCanceledException("目标窗口失焦、被中断或空格已按下");
            if(SendInput(1,ref key,40)!=1)
                throw new InvalidOperationException("系统未接受按键，请检查游戏与助手权限是否一致。");
        }
    }
}

internal sealed class Capture: IDisposable
{
    [StructLayout(LayoutKind.Sequential)] internal struct Frame {
        public int Width,Height,X,Y,W,H,Iw,Ih;
        public long Tick;
        public double Time => Tick/10000d;
    }
    [StructLayout(LayoutKind.Sequential,Size=80)] struct Stats {public long n;}
    const string Lib="WuwaCapture.dll";
    [DllImport(Lib)] static extern int wr_api_version();
    [DllImport(Lib,CharSet=CharSet.Unicode,ExactSpelling=true)] static extern int wr_create(nint w,out nint c,StringBuilder e,int len);
    [DllImport(Lib,CharSet=CharSet.Unicode,ExactSpelling=true)] static extern int wr_next(nint h,[Out] byte[] b,int cap,int wait,int full,out Frame f,out Stats s,StringBuilder e,int len);
    [DllImport(Lib)] static extern void wr_destroy(nint h);
    [DllImport("user32")] static extern bool GetClientRect(nint window,out RectangleRaw rect);
    [DllImport("user32")] static extern bool ClientToScreen(nint window,ref Point point);
    [DllImport("user32")] static extern nint WindowFromPoint(Point point);
    [StructLayout(LayoutKind.Sequential)] struct RectangleRaw {public int x,y,w,h;}
    nint h;
    readonly nint window;
    readonly bool wgc;
    Bitmap? desktop;
    Graphics? graphics;
    readonly StringBuilder err=new(512);
    internal byte[] Pixels=Array.Empty<byte>();
    public Capture(nint window,bool wgc=false) {
        this.window=window;this.wgc=wgc;
        if(!wgc)return;
        Pixels=new byte[1280*1200*4];
        if(wr_api_version()!=5)throw new InvalidOperationException("窗口采集组件版本不符");
        if(wr_create(window,out h,err,512)<0)throw new InvalidOperationException(err.ToString());
    }
    static void CheckSize(int width,int height) {
        if(Math.Abs(width*9-height*16)>32||width<960||width>7680)
            throw new InvalidOperationException($"当前 {width}×{height}，请使用 16∶9，建议 1920×1080");
    }
    // On a saturated GPU a WGC readback can queue for hundreds of milliseconds.
    // For visible gameplay use a pinned top-down BGRA surface and the screen DC.
    unsafe bool ReadVisible(out Frame f){
        f=default;
        if(Native.GetForegroundWindow()!=window||Native.IsIconic(window))return false;
        Point p=default;
        if(!GetClientRect(window,out var rect)||!ClientToScreen(window,ref p))
            throw new InvalidOperationException("无法获取游戏窗口区域");
        int w=rect.w,hgt=rect.h;
        CheckSize(w,hgt);
        bool InGame(int x,int y)=>WindowFromPoint(new Point(p.X+x,p.Y+y))==window;
        // Check the beam and every disc. The desktop may carry an unrelated
        // transparent overlay in a corner outside the play area.
        if(!InGame(w/12,hgt/8)||!InGame(w*11/12,hgt/8)||!InGame(w*9/10,hgt*5/6)||
           !InGame(w/2,hgt/2)||Vision.X.Any(x=>!InGame(x*w/480,hgt/2)))
            throw new InvalidOperationException("请保持游戏窗口完整可见，没有其他窗口遮挡");
        if(desktop==null) {
            Pixels=GC.AllocateArray<byte>(checked(w*hgt*4),pinned:true);
            fixed(byte* ptr=Pixels)desktop=new Bitmap(w,hgt,4*w,PixelFormat.Format32bppRgb,(nint)ptr);
            graphics=Graphics.FromImage(desktop);
        }else if(desktop.Width!=w||desktop.Height!=hgt)
            throw new InvalidOperationException("游戏分辨率已变化，请重新启动识别");
        long start=(long)(Native.Clock*10000);
        graphics!.CopyFromScreen(p.X,p.Y,0,0,desktop.Size,CopyPixelOperation.SourceCopy);
        if(Native.GetForegroundWindow()!=window||Native.IsIconic(window))return false;
        Point after=default;
        if(!ClientToScreen(window,ref after)||p!=after||!InGame(w/2,hgt/2))return false;
        f=new Frame{Width=w,Height=hgt,W=w,H=hgt,Iw=w,Ih=hgt,Tick=start};
        return true;
    }
    internal bool Get(out Frame f,int wait=2) {
        if(!wgc)return ReadVisible(out f);
        int ok=wr_next(h,Pixels,Pixels.Length,wait,1,out f,out _,err.Clear(),512);
        if(ok<0)throw new InvalidOperationException(err.ToString());
        if(ok==0)return false;
        CheckSize(f.Width,f.Height);
        return true;
    }
    // Diagnostic only. No screenshot is written in the normal desktop app.
    internal unsafe void Dump(Frame f,string path) {
        fixed(byte* ptr=Pixels) {
            using var bm=new Bitmap(f.Iw,f.Ih,f.Iw*4,PixelFormat.Format32bppRgb,(nint)ptr);
            bm.Save(path,ImageFormat.Jpeg);
        }
    }
    public void Dispose(){graphics?.Dispose();desktop?.Dispose();if(h!=0){wr_destroy(h);h=0;}}
}
