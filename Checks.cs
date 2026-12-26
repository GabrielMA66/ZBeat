using System.Text;
namespace ZBeat;
static class Checks {
    internal static string Run(string sample) {
        var sb=new StringBuilder();int total=0;
        void Ensure(bool condition,string name) {
            if(!condition)throw new Exception("FAIL "+name+"\n"+sb);
            sb.AppendLine("PASS  "+name);total++;
        }
        Ensure(Dashboard.Decide(true,false,false,true,false)==StartDecision.Wait &&
               Dashboard.Decide(true,false,false,false,false)==StartDecision.CheckGame,
               "Alt+Tab while armed waits for modifier release");
        Ensure(Dashboard.Decide(true,false,true,true,false)==StartDecision.Cancel &&
               Dashboard.Decide(true,true,false,false,false)==StartDecision.Cancel &&
               Dashboard.Decide(true,false,false,false,true)==StartDecision.Cancel,
               "armed wait cancels on stop, F8 or expiry");
        Ensure(Dashboard.Decide(false,false,false,false,false)==StartDecision.Wait &&
               Dashboard.Decide(false,true,false,true,false)==StartDecision.Wait &&
               Dashboard.Decide(false,true,false,false,true)==StartDecision.CheckGame,
               "idle only responds to unmodified F8");
        var vision=new Vision();
        var gate=new StartupGate();
        var quiet=new Seen(true,63,0,0,0,7,160,2);
        Ensure(!gate.Observe(quiet,0)&&!gate.Observe(quiet with {Beam=3},530)&&
               !gate.Observe(quiet,550)&&!gate.Observe(quiet with {Peak=50},664)&&
               !gate.Observe(quiet,713)&&!gate.Observe(quiet,818),
               "no input while countdown flashes");
        Ensure(gate.Observe(quiet,850)&&gate.Observe(quiet with {Beam=1},880),
               "ready after quiet stage, stays ready during beam");
        var picker=quiet with {Pads=4,Mask=61,Orange=53};
        var opening=new StartupGate();
        Ensure(!opening.Observe(picker,0)&&!opening.Observe(picker,900)&&
               !opening.Observe(picker with {Pads=5},1450)&&!opening.Ready,
               "song cover colors cannot arm the player");
        Ensure(!opening.Observe(quiet,2000)&&!opening.Observe(quiet,2620)&&
               !opening.Observe(quiet with {Beam=2,Peak=48},2830)&&
               !opening.Observe(quiet with {Beam=4,Peak=47},3000)&&
               !opening.Observe(quiet with {Beam=5,Peak=46},3160)&&
               !opening.Observe(quiet,3310)&&opening.Observe(quiet,3450),
               "quiet lead-in does not pass countdown flashes");
        Ensure(!opening.Observe(picker,3700)&&!opening.Observe(quiet with {Orange=0},3850),
               "no input after the Space button disappears");
        var sparseStart=new StartupGate();
        var sparseQuiet=quiet with {Pads=4,Mask=21};
        Ensure(!sparseStart.Observe(sparseQuiet,0)&&sparseStart.Observe(sparseQuiet,810),
               "three visible records plus target can start");
        if(File.Exists(sample)){
            var external=vision.Read(File.ReadAllBytes(sample),1280,720);
            Ensure(external.Field&&external.Mask==63,"reference "+external);
            vision.Clear();
        }
        var data=new byte[480*270*4];
        void Put(int x,int y,int r,int g,int b) {
            int k=(y*480+x)*4;
            data[k]=(byte)b; data[k+1]=(byte)g; data[k+2]=(byte)r;
        }
        Seen Render(int disc=0,bool blue=false,double arc=0,int mask=63,bool off=false,bool glow=false) {
            Array.Clear(data);
            if(!off){
                (int r,int g,int b)[] colors=[(234,50,239),(55,105,234),(40,223,227),(61,253,85),(218,200,40),(240,132,36),(206,58,87)];
                for(int i=0;i<7;i++){
                    if(i<6&&(mask&(1<<i))==0)continue;
                    for(int dx=-23;dx<=23;dx++)for(int dy=-23;dy<=23;dy++){
                        int x=Vision.X[i]+dx,y=135+dy,q=dx*dx+dy*dy;
                        if(q<64)Put(x,y,colors[i].r,colors[i].g,colors[i].b);
                        if(q<484&&q>=324){
                            if(disc==i+1&&blue)Put(x,y,42,93,252);
                            if(i==6&&(Math.Atan2(dx,-dy)+Math.Tau)%Math.Tau<arc*Math.Tau)
                                Put(x,y,glow?190:29,glow?215:dy>0?135:240,251);
                            else if(i==6&&glow)Put(x,y,195,185,194);
                        }
                    }
                }
                for(int y=225;y<246;y++)for(int x=422;x<455;x++)Put(x,y,240,75,10);
            }
            if(disc>0)for(int y=20;y<110;y++)for(int x=Vision.X[disc-1]-16;x<Vision.X[disc-1]+16;x++)Put(x,y,235,235,235);
            return vision.Read(data,480,270);
        }
        Ensure(!Render(off:true).Field,"reject blank");
        var transition=Render(4);
        Ensure(transition.Field&&transition.Beam==0&&transition.Peak==0,"ignore leading flash on scene transition");
        vision.Clear();Ensure(Render().Field,"field");
        for(int i=1;i<=6;i++){
            var seen=Render(i,true);Ensure(seen.Beam==i&&seen.Blue==1<<(i-1),"disc "+i);
        }
        foreach(double p in new[]{.0,.07,.35,.55,.88,.94,1.0})Ensure(Math.Abs(Render(0,false,p).Arc-p)<.035,"arc "+p);
        foreach(double p in new[]{.0,.60,.78,.95,1.0})Ensure(Math.Abs(Render(arc:p,glow:true).Arc-p)<.035,"bright arc "+p);
        var chart=new Tracks();
        Note? Feed(int index,double t,bool hold=false,int mask=63)=>chart.Feed(new Seen(true,mask,index,hold?1<<(index-1):0,0,6,123,128),t);
        for(int j=0;j<3;j++){
            int mask=new[]{63,21,42}[j];chart.Clear();Note? n=null;
            for(int i=1;i<7;i++){
                var s=Render(i,i==3,0,mask);
                if((mask&(1<<(i-1)))!=0)n=chart.Feed(s,i*155);
            }
            Ensure(n!=null && Math.Abs(n.At-1085)<1 && n.Hold==(j!=2),"full vision to prediction mask="+mask);
        }
        foreach(int duration in new[]{210,360,470}) {
            foreach(int mask in new[]{63,55,51}) {
                chart.Clear();
                var hits=new List<Note>();
                void Observe(int beam,int rims,double time) {
                    var fit=chart.Feed(quiet with {Mask=mask,Beam=beam,Blue=rims,Peak=beam==0?4:82},time);
                    if(fit!=null)hits.Add(fit);
                }
                int previous=0;
                for(int d=1;d<=6;d++){
                    int rim=1<<(d-1);
                    if((mask&rim)==0)continue;
                    double time=d*duration;
                    Observe(d==1?1:d%2==0?0:d-1,previous|rim,time);
                    Observe(0,rim,time+duration*.45);
                    Observe(d,rim,time+duration*.83);
                    previous=rim;
                }
                Ensure(hits.Count>=2 && hits.Select(n=>n.Id).Distinct().Count()==1 &&
                    hits.All(n=>n.Hold && Math.Abs(n.At-7*duration)<1),
                    $"overlapping rims and double flashes form one hold, step={duration} mask={mask}");
            }
        }
        chart.Clear();
        var glareFrames=new[]{1,0,1,0,2,3,4,0};
        Ensure(!glareFrames.Select((beam,i)=>chart.Feed(
               quiet with {Beam=beam,Blue=63,Peak=53},i*180)).Any(n=>n!=null),
               "simultaneous blue flash cannot start a hold");
        chart.Clear(); Feed(1,100);Feed(2,200);Feed(4,400);var skipped=Feed(5,500);
        Ensure(skipped?.At==700,"one dropped landing");
        foreach(int mask in new[]{55,63}) {
            chart.Clear();
            Feed(1,100,false,mask);
            Note? Flash(int i,double t)=>chart.Feed(quiet with {Mask=mask,Beam=i,Peak=27},t);
            Flash(3,350);Feed(0,365,false,mask);Feed(2,400,false,mask);
            Flash(3,510);Feed(0,544,false,mask);
            Ensure(Feed(3,700,false,mask)?.At==1900,"reject weak out-of-order stage flashes "+mask);
            chart.Clear();
            Feed(1,100,false,mask);Feed(2,400,false,mask);Flash(3,680);
            Ensure(Feed(3,700,false,mask)?.At==1900,"accept strong beam after weak leading frame "+mask);
            chart.Clear();
            Feed(1,100,false,mask);Feed(2,400,false,mask);
            Ensure(chart.Feed(quiet with {Mask=mask,Beam=3,Blue=4,Peak=29},700)?.Hold==true,
                   "blue rim confirms faint hold "+mask);
        }
        chart.Clear();Feed(0,0,false,63);Feed(1,150,false,53);Feed(3,650,false,21);
        Ensure(Feed(5,1150,false,21)?.At==1650,"full to sparse with glow on sixth disc");
        chart.Clear();Feed(1,100,true,21);
        chart.Feed(new Seen(true,21,0,4,0,4,170,23),1100);
        Ensure(Feed(5,2100,true,21)?.At==3100,"blue rim observed while middle beam is obscured");
        chart.Clear();Feed(0,0,false,21);Feed(0,300,false,53);Feed(1,695,true,53);
        Feed(0,800,false,21);Feed(1,1120,true,21);Feed(3,1595,true,21);
        Ensure(Feed(5,2495,true,21)?.At==3395,"late target glow and double pulse during hold");
        foreach(int flash in new[]{1,3,5}){
            chart.Clear();Feed(0,0,false,21);Note? n=null;
            foreach(int i in new[]{1,3,5}){
                n=Feed(i,i*160,false,i==flash?53:21);
                Feed(0,i*160+85,false,21);
            }
            Ensure(n?.At==1120,"ignore target splash during sparse landing "+flash);
        }
        chart.Clear();Feed(0,0,false,21);Feed(0,100,false,63);Feed(0,375,false,63);
        Feed(1,400);Feed(2,600);
        Ensure(Feed(3,800)?.At==1600,"recognize sustained change to full layout");
        foreach(int mask in new[]{21,42}){
            int f=mask==21?1:2;chart.Clear();
            Note? FaintEnd(double time)=>chart.Feed(quiet with {Mask=mask,Beam=f+4,Peak=27},time);
            Feed(f,100,false,mask);Feed(f+2,500,false,mask);
            Ensure(FaintEnd(754)==null&&Feed(f+4,900,false,mask)?.At==100+200*(7-f),
                   "early dim endpoint does not consume sparse sweep "+mask);
            chart.Clear();Feed(f,100,false,mask);Feed(f+2,500,false,mask);
            Ensure(FaintEnd(900)?.At==100+200*(7-f),"on-time dim endpoint remains usable "+mask);
            chart.Clear();Feed(f,100,false,mask);Feed(f+2,590,false,mask);
            Ensure(FaintEnd(885)==null&&Feed(f+4,900,false,mask)?.At==100+200*(7-f),
                   "brighter next frame confirms endpoint without dark gap "+mask);
            chart.Clear();
            Feed(f,200,false,mask);
            for(int t=530;t<960;t+=17)Feed(f+2,t,false,mask);
            Ensure(Feed(f+4,1400,false,mask)?.At==200+300*(7-f),"continuous middle glow "+mask);
            chart.Clear();
            Feed(f,200,false,mask);
            Feed(f+2,490,false,mask);Feed(0,565,false,mask);
            Feed(f+2,802,false,mask);Feed(0,888,false,mask);
            Feed(f+2,1060,false,mask);Feed(0,1140,false,mask);
            var fixedMiddle=Feed(f+4,1400,true,mask);
            Ensure(fixedMiddle?.At==200+300*(7-f)&&fixedMiddle.Hold,"sparse false flashes "+mask);
            chart.Clear();Feed(f,200,false,mask);Feed(f+2,695,false,mask);
            Ensure(Feed(f+4,1400,false,mask)?.At==200+300*(7-f),"sparse occluded middle "+mask);
            chart.Clear();Feed(f,200,false,mask);Feed(f+2,450,false,mask);
            Ensure(Feed(f+4,1400,false,mask)==null,"sparse unrelated flash "+mask);
        }
        foreach(var faulty in new[]{1,3,5}){
            chart.Clear();Note? repaired=null;
            for(int d=1;d<=6;d++){
                var fit=Feed(d,250*d+(d==faulty?(faulty==1?91:-66):0));
                if(fit!=null)repaired=fit;
            }
            Ensure(repaired?.At==1750,"repair one displaced landing at disc "+faulty);
        }
        // A bright tail from a previous sweep can hide the next first disc
        // for several video frames. Do not lose the rest of the sweep.
        foreach (int duration in new[]{99,113,129,155}){
            int misses=0;
            for(int delay=0;delay<=90;delay++){
                chart.Clear();
                for(int d=1;d<=6;d++)Feed(d,d*duration);
                Note? latest=null;
                for(int d=1;d<=6;d++){
                    var fit=Feed(d,(d+6)*duration+(d==1?delay:0));
                    if(fit!=null)latest=fit;
                }
                if(latest==null||Math.Abs(latest.At-13*duration)>20)misses++;
            }
            Ensure(misses==0,$"overlapping tail, step {duration} ms, {misses} failures in 91 delays");
        }
        // A late first flash magnifies the extrapolation error across
        // disabled records. Use several layouts, not a song-specific delay.
        foreach (int mask in new[]{59,51,55}) {
            int misses=0;
            for(int delay=0;delay<=43;delay++) {
                chart.Clear();
                Note? latest=null;
                for(int d=1;d<=6;d++){
                    if((mask&(1<<(d-1)))==0)continue;
                    var fit=Feed(d,100*d+(d==1?delay:0),false,mask);
                    if(fit!=null)latest=fit;
                }
                if(latest==null||latest.Hold||Math.Abs(latest.At-700)>22)misses++;
            }
            Ensure(misses==0,$"late start across inactive records, mask {mask}, {misses} failures");
        }
        chart.Clear();Feed(1,110,false,51);Feed(2,200,false,51);
        Ensure(Feed(5,620,false,51)==null,"inconsistent three-point slope still rejected");
        foreach (int duration in new[]{110,125,147}){
            var jitter=new Random(duration);
            int misses=0;
            for(int trial=0;trial<1000;trial++){
                chart.Clear();
                var hits=new Dictionary<int,double>();
                int delay=jitter.Next(0,86);
                for(int d=1;d<=6;d++){
                    double time=d*duration+(d==1?delay:0)+jitter.Next(-8,9);
                    var fit=chart.Feed(quiet with {Beam=d,Peak=jitter.Next(35,110)},time);
                    if(fit!=null)hits[fit.Id]=fit.At;
                }
                if(hits.Count!=1||Math.Abs(hits.Values.Single()-7*duration)>36)misses++;
            }
            Ensure(misses==0,$"jitter after occlusion, step {duration} ms, {misses} failures in 1000 trials");
        }
        chart.Clear();Feed(1,100);Feed(2,190);
        Ensure(Feed(3,376)==null,"inconsistent early flashes alone cannot trigger a press");
        chart.Clear();Feed(1,100);Feed(2,200);Feed(3,300);var old=Feed(4,400);
        Feed(1,450);Feed(5,500);Feed(2,550);var a=Feed(6,600);var b=Feed(3,650);
        Ensure(a?.At==700&&b?.At==1050&&a.Id!=b.Id&&old?.Id==a.Id,"overlap");
        var marked=Feed(3,677,true);
        Ensure(marked!=null && marked.Hold && marked.Id==b!.Id,"late hold marking");
        var history=new List<bool>();var plan=new Plan(history.Add,_=>{},-5,.93);
        plan.Update(a!,600);plan.Update(a!,603);plan.Tick(694,true);
        Ensure(!plan.Down&&plan.Pending==1,"replace estimate");
        plan.Tick(695,true);plan.Tick(741,true);plan.Update(a!,741);
        Ensure(history.SequenceEqual(new[]{true,false})&&plan.Pending==0,"tap once");
        plan.Update(marked!,850);plan.Tick(1045,true);plan.Gauge(.85,1260);
        Ensure(plan.Down,"hold active");plan.Gauge(.945,1450);
        Ensure(!plan.Down&&plan.Holds==1,"release on full");
        plan.Update(new(70,2000,true,4,125),1777);plan.Tick(1995,true);plan.Tick(2382,true);
        Ensure(!plan.Down,"missing ring timeout");
        plan.Update(new(71,3000,false,3,155),2500);plan.Tick(3000,false);plan.Tick(3102,true);
        Ensure(!plan.Down&&plan.Expired==1,"expired not sent");
        plan.Update(new(72,4000,true,3,180),3800);plan.Tick(3996,true);plan.Clear(3997);
        Ensure(!plan.Down&&!history.Last(),"release on cancel");
        plan.Update(new(73,4600,true,3,200),4350);plan.Tick(4595,true);
        plan.Gauge(.8,4915);plan.Gauge(.32,4945);
        Ensure(plan.Down,"transient ring glare does not immediately release");
        plan.Gauge(.24,5000);
        Ensure(!plan.Down,"recover from glare on final segment");
        int good=0;var rand=new Random(402);
        for(int test=0;test<1000;test++){
            double dt=95+rand.NextDouble()*290;chart.Clear();Note? n=null;
            for(int d=1;d<=6;d++)n=Feed(d,dt*d+16*(rand.NextDouble()-.5));
            if(n!=null&&Math.Abs(n.At-7*dt)<20)good++;
        }
        Ensure(good==1000,"1000 randomized linear sweeps with jitter (simulated)");
        // Feed entire synthetic frames through recognition and the press state machine.
        // This exercises frame cadence, X slots and hold releases without a keyboard.
        foreach (int fps in new[]{30,60,120}) {
            foreach(int mask in new[]{63,21,42}) {
                chart.Clear();vision.Clear();var changes=new List<(double t,bool down)>();double clock=0;
                var testPlan=new Plan(d=>changes.Add((clock,d)),_=>{},0,.93);
                int frame=0;double nextFrame=0;
                double lastStamp=-1;
                // Two unrelated, artificial sweeps. No song data or chart files.
                for (int i=0;i<3900;i++) {
                    clock=i;
                    if(i>=nextFrame){
                        double stamp=i;
                        nextFrame=++frame*1000d/fps;
                        bool later=i>=1823;double step=later?157:214;
                        double elapsed=i-(later?1823:311);
                        int idx=elapsed<0?0:1+(int)(elapsed/step);
                        if(idx>6||(idx>0&&((1<<(idx-1))&mask)==0))idx=0;
                        double gauge=later?Math.Clamp((elapsed-step*6-18)/393d,0d,1d):0;
                        var s=Render(idx,later,gauge,mask);
                        if(!s.Field)throw new Exception("synthetic field went missing");
                        var note=chart.Feed(s,stamp);
                        if(note!=null)testPlan.Update(note,stamp);
                        testPlan.Gauge(s.Arc,i);lastStamp=stamp;
                    }
                    testPlan.Tick(i,i-lastStamp<68);
                }
                Ensure(changes.Count==4 && changes[0].down && !changes[1].down &&
                        changes[2].down&&!changes[3].down&&testPlan.Holds==1&&testPlan.Taps==1&&
                        Math.Abs(changes[0].t-1595)<55&&Math.Abs(changes[2].t-2765)<55&&
                        changes[3].t-changes[2].t>320&&changes[3].t-changes[2].t<490,
                        $"end-to-end synthetic frames {fps} Hz, mask {mask} ({string.Join(", ",changes)})");
            }
        }
        chart.Clear();vision.Clear();
        var neutral=true;
        for(int i=1;i<=6;i++){
            var seen=Render(i,false,0,0,true);
            if(seen.Field||chart.Feed(seen,200*i)!=null)neutral=false;
        }
        Ensure(neutral,"moving bright stripe with no record UI cannot trigger");
        return sb.AppendLine($"{total} checks passed. No keys sent.").ToString();
    }
}
