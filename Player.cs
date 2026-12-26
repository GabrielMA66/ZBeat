using System.Globalization;
using System.Text;
namespace ZBeat;
// Wait for the countdown flash and menu fade to settle. This only gates
// the start. Never require silence between notes during an active song.
internal sealed class StartupGate {
    double first=double.NaN,quiet=double.NaN;
    internal bool Ready{get;private set;}
    internal bool Observe(Seen s,double stamp) {
        // Cover art can match several record colors on the song picker.
        // Require the orange Space button as well. A menu must never arm
        // the countdown filter or start the end-of-song timeout.
        if(!s.Field||s.Orange<100||(!Ready&&s.Pads<4)){
            first=quiet=double.NaN;
            return false;
        }
        if(Ready)return true;
        if(double.IsNaN(first))first=stamp;
        if(s.Beam!=0||s.Peak>=25)quiet=double.NaN;
        else if(double.IsNaN(quiet))quiet=stamp;
        return Ready=stamp-first>=800 && stamp-quiet>=125;
    }
}
internal sealed class Plan(Action<bool> emit,Action<string> trace,int offset,double release)
{
    readonly Dictionary<int,Note> waiting=[];
    readonly HashSet<int> used=[];
    double start,peak,peakTime,gone,last=-1e9;
    internal int Taps,Holds,Expired;
    internal bool Down {get;private set;}
    bool holding;
    internal int Pending=>waiting.Count;
    internal void Update(Note n,double t) {
        if(used.Contains(n.Id)||n.At-t>3600||n.At-t < -45)return;
        waiting[n.Id]=n with {At=n.At+offset};
        trace($"estimate {n.Id} points={n.Count} dt={n.Step:F2} wait={n.At+offset-t:F2} hold={n.Hold}");
    }
    void Up(string why,double now){
        if(!Down)return;
        emit(false);Down=false;
        trace($"up {why} length={now-start:F1} peak={peak:F3}");
    }
    internal void Clear(double now){waiting.Clear();Up("reset",now);}
    internal void Gauge(double arc,double now){
        if(!Down||!holding)return;
        if(arc>peak){peak=arc;peakTime=now;}
        if(arc>=release && now-start>=70)Up("arc",now);
        else if(peak>=.72 && arc<peak-.16 && now-peakTime>=Math.Clamp((peakTime-start)*(1-peak)/peak,32,115))
            Up("glare",now);
        else if(arc>0)gone=0;
        else if(peak>=.2&&gone==0)gone=now;
    }
    internal void Tick(double now,bool permitted) {
        if(Down) {
            double elapsed=now-start;
            if(!holding&&elapsed>=45)Up("tap",now);
            else if(holding && (elapsed>=1400||(peak<.2&&elapsed>=365)||(gone>0&&now-gone>=105)))
                Up(elapsed>=1400?"limit":peak<.2?"unseen":"fade",now);
            if(Down)return;
        }
        if(!permitted||waiting.Count==0)return;
        Note? next=null;
        foreach(var n in waiting.Values)if(next==null||n.At<next.At)next=n;
        if(next==null||now<next.At)return;
        waiting.Remove(next.Id);used.Add(next.Id);
        if(now-next.At>47 || now-last<100) {Expired++;trace($"drop {next.Id} late={now-next.At:F1}");return;}
        emit(true);Down=true;holding=next.Hold;start=last=now;peak=gone=0;
        if(holding)Holds++;else Taps++;
        trace($"down {next.Id} hold={next.Hold} drift={now-next.At:F2}");
    }
}

internal record Options(bool Probe,int Offset,double Release,int Seconds,string Folder,bool Debug=false,bool Wgc=false);
internal sealed class Player(Options opts,Action<string> status) {
    internal static string DataDir=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"ZBeat");
    internal string Play(Native.Target game,CancellationToken cancel) {
        if(!game.Active)return "未开始，绝区零不在前台。";
        var dir=opts.Folder;Directory.CreateDirectory(dir);
        var path=Path.Combine(dir,$"ZBeat-{DateTime.Now:yyyyMMdd-HHmmss-fff}.log");
        using var log=new StreamWriter(path,false,new UTF8Encoding(false),65536);
        var start=Native.Clock;
        double Elapsed()=>Native.Clock-start;
        void Trace(string s)=>log.WriteLine($"{Elapsed(),10:F1} {s}");
        var chart=new Tracks();
        var gate=new StartupGate();
        var vision=new Vision();
        var sim=opts.Probe;
        bool sent=false;
        void Key(bool down) {
            if(sim)return;
            if(down)cancel.ThrowIfCancellationRequested();
            game.Space(down);sent=down;
        }
        var plan=new Plan(Key,Trace,opts.Offset,opts.Release);
        bool inPlay=false;
        double lastFrame=start,lastField=-1e8,report=0,latestNote=0,oldStamp=0,worst=0,saveAt=0,age=0;
        int nFrames=0,fields=0,streak=0,prev=-1,framesAtReport=0;
        bool ready8=false; string reason="达到时间上限";
        Trace($"start probe={sim} offset={opts.Offset} release={opts.Release:F2} pid={game.Pid} wgc={opts.Wgc}");
        bool timed=Native.timeBeginPeriod(1)==0;
        Capture? cap=null;
        try{
            cap=new Capture(game.Window,opts.Wgc);
            while(Elapsed()<opts.Seconds*1000) {
                if(cancel.IsCancellationRequested || Native.Cancel){reason="收到停止指令";break;}
                if(!Native.Key(0x77))ready8=true;
                else if(ready8){reason="按下 F8";break;}
                if(!game.Active){reason="窗口失去焦点";break;}
                double now=Native.Clock;
                if(now-lastFrame>(fields==0?5200:370)){reason="采集中断";break;}
                if(now-lastField>100&&inPlay) {plan.Clear(now);chart.Clear();inPlay=false;streak=0;}
                if(fields>6 && now-lastField>1450){reason="离开唱片界面";break;}
                if(fields==0&&now-start>38000){reason="等待唱片界面超时";break;}
                if(plan.Taps+plan.Holds>0&&now-latestNote>12500&&!plan.Down&&plan.Pending==0){reason="一段时间没有新光柱";break;}
                plan.Tick(now,inPlay && now-lastField<68 && now-lastFrame<68);
                if(!cap.Get(out var f,2))continue;
                now=Native.Clock;
                if(!game.Active||cancel.IsCancellationRequested||Native.Cancel){reason="窗口失焦或中断";break;}
                var stamp=f.Time;
                if(stamp<=oldStamp)continue;
                double lag=now-stamp;
                if(lag>68 || lag< -10){if(nFrames==0)Trace($"stale lag={lag:F1}");continue;}
                if(nFrames>0)worst=Math.Max(worst,stamp-oldStamp);
                age+=lag;oldStamp=stamp;lastFrame=stamp;nFrames++;
                var s=vision.Read(cap.Pixels,f.Iw,f.Ih);
                if(opts.Debug && (Elapsed()>=saveAt||s.Beam!=prev)) {
                    Trace($"frame src={stamp-start:F2} age={lag:F2} scene={s.Field} pads={s.Pads} orange={s.Orange} mask={s.Mask:x} beam={s.Beam} blue={s.Blue:x} arc={s.Arc:F3} max={s.Peak:F1}");
                    if(Elapsed()>=saveAt) {
                        cap.Dump(f,Path.Combine(dir,$"field-{(int)Elapsed():000000}.jpg"));saveAt=Elapsed()+((s.Field&&fields>0)?950:540);
                    }
                }
                prev=s.Beam;
                var ready=gate.Observe(s,stamp);
                if(ready) {
                    fields++;lastField=now;streak++;
                    if(streak>=3)inPlay=true;
                    var note=chart.Feed(s,stamp);
                    if(note!=null&&inPlay){plan.Update(note,stamp);latestNote=now;}
                    if(plan.Down)plan.Gauge(s.Arc,Native.Clock);
                    var decision=Native.Clock;
                    plan.Tick(decision,inPlay&&decision-stamp<68);
                } else if(!inPlay){streak=0;chart.Clear();}
                if(Elapsed()-report>=1000) {
                    double fps=(nFrames-framesAtReport)*1000d/(Elapsed()-report);
                    string progress=$"{(inPlay?"识别中":"等待唱片")}   {fps:F0} 帧/秒   单击 {plan.Taps}   长按 {plan.Holds}";
                    Trace(progress+$"  delay={lag:F1}");log.Flush();status(progress);
                    framesAtReport=nFrames;report=Elapsed();
                }
            }
        } catch(OperationCanceledException e){reason=e.Message;}
        catch(Exception e){Trace(e.ToString());reason="停止 · "+e.Message;}
        finally{
            try{if(sent){game.Space(false);sent=false;}}finally{if(timed)Native.timeEndPeriod(1);cap?.Dispose();}
        }
        string summary=$"{reason}  ·  {(sim?"模拟":"已发送")}单击 {plan.Taps}，长按 {plan.Holds}";
        Trace($"stop {summary} discarded={plan.Expired} frames={nFrames} fields={fields} avgAge={age/Math.Max(1,nFrames):F2} worstGap={worst:F1}");
        return summary;
    }
}
