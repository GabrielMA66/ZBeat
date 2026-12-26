// Algorithm and calibration adapted from kawayiYokami/rhythm_battle under MIT. See ThirdParty.txt.
namespace ZBeat;
internal readonly record struct Seen(bool Field, int Mask, int Beam, int Blue, double Arc, int Pads, int Orange, double Peak);
internal sealed class Vision {
    // All coordinates normalized to 480 x 270. Sample the center of each block.
    internal static readonly int[] X=[64,122,181,240,298,356,415];
    const int Y=135;
    readonly float[] bg=new float[480], diff=new float[480];
    bool init,wasField;
    static readonly (int dx,int dy,int bin)[] circle=MakeCircle();
    static (int,int,int)[] MakeCircle(){
        var v=new List<(int,int,int)>();
        for(int y=-25;y<=25;y++) for(int x=-25;x<=25;x++) {
            int r=x*x+y*y;
            if(r>=15*15 && r<25*25)
                v.Add((x,y,(int)((Math.Atan2(x,-y)+Math.Tau)%Math.Tau*72/Math.Tau)));
        }
        return v.ToArray();
    }
    readonly int[] col=new int[480]; int lastW;
    internal void Clear(){init=false;wasField=false;}
    public Seen Read(byte[] data,int w,int h) {
        if(w!=lastW){for(int x=0;x<480;x++) col[x]=4*((2*x+1)*w/960);lastW=w;init=false;}
        int Row(int y)=>4*w*((2*y+1)*h/540);
        int mask=0, blue=0, pads=0, orange=0;
        for(int i=0;i<7;i++){
            int count=0, peak=0, hue=0;
            for(int y=Y-14;y<=Y+14;y++){
                int row=Row(y);
                for(int x=X[i]-14;x<=X[i]+14;x++){
                    int k=row+col[x], b=data[k],g=data[k+1],r=data[k+2];
                    int dx=x-X[i],dy=y-Y;
                    if(Math.Abs(dx)<=5&&Math.Abs(dy)<=5)peak=Math.Max(peak,(77*r+150*g+29*b)>>8);
                    if(dx*dx+dy*dy>210 || Math.Max(r,Math.Max(g,b))<120)continue;
                    bool match=i switch {
                        0=>b>g+32&&r>g+32,
                        1=>b>r+45&&b>g+22,
                        2=>b>r+35&&g>r+35,
                        3=>g>r+27&&g>b+25,
                        4=>r>b+37&&g>b+37,
                        5=>r>b+56&&r>g+26,
                        _=>r>b+31&&r>g+40
                    };
                    if(match)hue++;
                }
            }
            if(hue>=28)pads++;
            if(i<6){
                if(peak>=80||hue>=36)mask|=1<<i;
                foreach(var (dx,dy,_) in circle) {
                    int k=Row(Y+dy)+col[X[i]+dx],b=data[k];
                    if(b>180&&b>data[k+2]+90&&b>data[k+1]+40) count++;
                }
                if(count>=100)blue|=1<<i;
            }
        }
        for(int y=201;y<261;y+=2)for(int x=378;x<472;x+=2){
            int k=Row(y)+col[x],b=data[k],g=data[k+1],r=data[k+2];
            if(r>172&&r>g+50&&g>b+17)orange++;
        }
        Span<bool> bins=stackalloc bool[72]; bins.Clear();
        int cyan=0;
        foreach(var (dx,dy,bin) in circle){
            if(dx*dx+dy*dy<17*17)continue;
            int k=Row(Y+dy)+col[X[6]+dx],b=data[k],g=data[k+1],r=data[k+2];
            // The gauge changes from cyan towards deep blue as it fills.
            // Exclude the much larger pale blue rim by radius.
            int radius2=dx*dx+dy*dy;
            bool dark=r<110&&g>90&&b>158&&g>r+58&&b>r+113;
            bool glow=b>=222 && g>=182 && b>=r+22 && g>=r+4;
            bool progress=radius2<=20*20&&(dark||glow);
            if(progress){bins[bin]=true;cyan++;}
        }
        int head=0,gap=0,tail=0;
        if(cyan>=8 &&(bins[0]||bins[^1])){
            for(int i=0;i<72;i++)if(bins[i]){head=i+1;gap=0;}else if(++gap>1)break;
            while(tail<71&&bins[71-tail])tail++;
        }
        double arc=Math.Min(72,head+tail)/72d;
        // The highlight can split a near-complete ring into segments.
        // Count actual colored sectors even when a short gap breaks the run.
        if(cyan>=48){
            int present=0;
            foreach(bool lit in bins)if(lit)present++;
            if(present>=62)arc=Math.Max(arc,present/72d);
        }
        bool field=(pads>=3 && orange>=24)||pads>=5;
        // A menu fading to the bright stage is not a beam. Use the first
        // visible stage as the brightness baseline instead of the dark menu.
        if(field&&!wasField)init=false;
        wasField=field;
        float max=0;
        for(int x=8;x<472;x++){
            int s=0;for(int y=20;y<110;y+=2) {
                int k=Row(y)+col[x];s+=77*data[k+2]+150*data[k+1]+29*data[k];
            }
            float p=s/(256f*45);
            if(!init)bg[x]=p;
            diff[x]=p-bg[x]; bg[x]+=diff[x]*0.02f;max=Math.Max(max,diff[x]);
        }
        init=true;
        int beam=0;
        if(max>=25){
            int best=0;double center=0;
            for(int x=8;x<472;){
                if(diff[x]<=max*.5f){x++;continue;}
                int first=x;double sum=0,sx=0;
                while(x<472&&diff[x]>max*.5f){sum+=diff[x];sx+=x*diff[x];x++;}
                if(x-first>best){best=x-first;center=sx/sum;}
            }
            if(best is >=4 and <=82) {
                double d=29.5;
                for(int i=0;i<6;i++)if(Math.Abs(center-X[i])<d){d=Math.Abs(center-X[i]);beam=i+1;}
            }
        }
        return new(field,mask,beam,blue,arc,pads,orange,max);
    }
}

internal sealed record Note(int Id,double At,bool Hold,int Count,double Step);
internal sealed class Tracks {
    sealed class Sweep(int id,int mask) {
        public int Id=id, Mask=mask;
        public List<(int Index,double Time)> Points=new(6);
        public readonly List<double> Middles=new(8);
        public bool Long,NeedsFourth;
        public double Step,Anchor;
        public double Predict(int index)=>Anchor+(index-Points[0].Index)*Step;
        public int Last=>Points[^1].Index;
        public double LastTime=>Points[^1].Time;
        public Note? Fit(){
            if(Points.Count<2)return null;
            var (i0,t0)=Points[0];
            // A flash from the stage can preempt one disc, or the overlapping
            // previous beam can hide its first frame. Compare leave-one-out
            // fits after four landings, always preferring a clean full sweep.
            int count=Points.Count;
            double best=double.MaxValue;
            Note? result=null;
            for(int omit=-1;omit<(count>=4?count:0);omit++){
                double x=0,y=0,xx=0,xy=0;
                int n=count-(omit<0?0:1);
                for(int j=0;j<count;j++){
                    if(j==omit)continue;
                    var (i,t)=Points[j];double a=i-i0,b=t-t0;
                    x+=a;y+=b;xx+=a*a;xy+=a*b;
                }
                double step=(n*xy-x*y)/(n*xx-x*x);
                double anchor=t0+(y-x*step)/n;
                if(omit<0&&count<=3){Step=step;Anchor=anchor;}
                if(n<3||step<55||step>850)continue;
                double error=0,largest=0;
                for(int j=0;j<count;j++){
                    if(j==omit)continue;
                    var (i,t)=Points[j];double delta=anchor+(i-i0)*step-t;
                    error+=delta*delta;largest=Math.Max(largest,Math.Abs(delta));
                }
                if(largest>Math.Clamp(.15*step,25,48))continue;
                double cost=error/n+(omit<0?0:240);
                if(cost>=best)continue;
                best=cost;Step=step;Anchor=anchor;
                result=new(Id,anchor+(7-i0)*step,Long,n,step);
            }
            return NeedsFourth&&Points.Count<4 ? null : result;
        }
    }
    readonly List<Sweep> active=[];
    Sweep? recent;
    int serial,prev,layout,candidate,lastBlue;
    double candidateFrom;
    public void Clear(){active.Clear();prev=layout=candidate=lastBlue=0;recent=null;}
    int Layout(int mask,double t){
        // A Perfect burst over disc 6 also happens *during* a switch from
        // all discs to odd discs. Disc 6 alone cannot confirm a fourth lane.
        if(mask==0b110101)mask=0b010101;
        // The Perfect splash can illuminate a disabled disc beside the target.
        // Retain a sparse layout through short extra bits. If the actual pattern
        // changes, replace it after a sustained change or immediately on a swap.
        if(layout==0||mask==layout||(mask&layout)!=layout||
           System.Numerics.BitOperations.PopCount((uint)layout)!=3){
            layout=mask;candidate=0;
        }else if(candidate!=mask){
            candidate=mask;candidateFrom=t;
        }else if(t-candidateFrom>=(System.Numerics.BitOperations.PopCount((uint)(mask^layout))==1?950:250)){
            layout=mask;candidate=0;
        }
        return layout;
    }
    // With only three visible discs a single extra flash on the middle one
    // can spoil the whole fit. Retain the candidates until the last landing.
    Note? Sparse(Seen s,int d,double t,bool ring){
        int first=System.Numerics.BitOperations.TrailingZeroCount((uint)s.Mask)+1;
        int last=System.Numerics.BitOperations.Log2((uint)s.Mask)+1;
        int mid=System.Numerics.BitOperations.TrailingZeroCount((uint)(s.Mask&(s.Mask-1)))+1;
        if(d==first){
            // Long presses can generate a second pulse on the same first disc.
            foreach(var prior in active)
                if(prior.Mask==s.Mask && prior.Last==first && (prior.Long||ring)&&t-prior.LastTime<670){
                    prior.Long=true;recent=prior;return null;
                }
            var a=new Sweep(++serial,s.Mask){Long=ring};
            a.Points.Add((d,t));recent=a;active.Add(a);
            if(active.Count>10)active.RemoveAt(0);
            return null;
        }
        Sweep? chosen=null;
        double best=double.MaxValue,center=0;
        foreach(var a in active){
            if(a.Mask!=s.Mask||a.Points[0].Index!=first||a.Last==last)continue;
            double start=a.Points[0].Time;
            double step=(t-start)/(d-first);
            if(step<55||step>850)continue;
            if(d==mid){
                if(a.Middles.Count==0||t-a.Middles[^1]>60)a.Middles.Add(t);
                if(a.Middles.Count>12)a.Middles.RemoveAt(0);
                if(a.Points.Count==1)a.Points.Add((mid,t));
                else a.Points[1]=(mid,t);
                a.Long|=ring;recent=a;
                continue;
            }
            double predicted=start+(mid-first)*step;
            foreach(double candidate in a.Middles){
                double residual=Math.Abs(predicted-candidate);
                if(residual>Math.Clamp(step*.54,46,175)||residual>=best)continue;
                // A faint flash on the last record can arrive well before
                // the beam. Accept a faint endpoint only if the independent
                // middle landing agrees. Strong beams and blue rims can still
                // recover when that middle landing was partially obscured.
                if(!ring&&s.Peak<35&&residual>Math.Clamp(step*.2,28,58))continue;
                best=residual;chosen=a;center=predicted;
            }
        }
        if(chosen==null){
            // Let the next, brighter frame confirm the same endpoint.
            if(d==last&&s.Peak<35)prev=0;
            return null;
        }
        // Take timing from the more reliable endpoints, with the middle
        // landing acting as independent evidence of a complete sweep.
        chosen.Points[1]=(mid,center);chosen.Points.Add((last,t));
        chosen.Long|=ring;recent=chosen;return chosen.Fit();
    }
    public Note? Feed(Seen s,double t) {
        if(!s.Field)return null;
        s=s with {Mask=Layout(s.Mask,t)};
        int d=s.Beam;
        int rising=s.Blue&~lastBlue&s.Mask;
        lastBlue=s.Blue;
        // On a slow hold the previous record can stay bright for most of
        // the next landing. The leading edge of its neighbour's blue rim
        // survives even when the two light columns merge. Use one edge per
        // lit interval. A second pulse on the same rim isn't a new sweep.
        if(System.Numerics.BitOperations.PopCount((uint)s.Mask)>3) {
            if(System.Numerics.BitOperations.IsPow2((uint)rising))
                d=System.Numerics.BitOperations.TrailingZeroCount((uint)rising)+1;
            else if(d>0 && (s.Blue&(1<<(d-1)))!=0 && d!=prev)
                return null;
        }
        // A moving spotlight behind the records briefly crosses the beam
        // threshold. On dense layouts it can claim a later disc before the
        // real one arrives. Wait for a stronger frame or the blue hold rim.
        // Sparse layouts independently check the middle against both ends.
        if(d>0&&s.Peak<35&&(s.Blue&(1<<(d-1)))==0&&
           System.Numerics.BitOperations.PopCount((uint)s.Mask)>3)d=0;
        if(System.Numerics.BitOperations.PopCount((uint)s.Mask)==3&&
           System.Numerics.BitOperations.IsPow2((uint)rising)&&
           (d==0 || (s.Mask&(1<<(d-1)))==0))
            d=System.Numerics.BitOperations.TrailingZeroCount((uint)rising)+1;
        if(d==0){prev=0;return null;}
        bool ring=(s.Blue&(1<<(d-1)))!=0;
        if(prev==d){
            // A weak glow and the actual landing can form one continuous
            // beam. Preserve evidence throughout the middle-disc interval.
            if(System.Numerics.BitOperations.PopCount((uint)s.Mask)==3&&
               (s.Mask&(1<<(d-1)))!=0 && (s.Mask&((1<<(d-1))-1))!=0 && (s.Mask>>d)!=0)
                return Sparse(s,d,t,ring);
            if(ring&&recent!=null&&recent.Last==d&&!recent.Long&&t-recent.LastTime<550){
                recent.Long=true;return recent.Fit();
            }
            return null;
        }
        prev=d;
        if((s.Mask&(1<<(d-1)))==0)return null;
        active.RemoveAll(a=>t-a.LastTime>2250||t-a.Points[0].Time>5200);
        foreach(var a in active)if(a.Last==d&&t-a.LastTime<105)return null;
        if(System.Numerics.BitOperations.PopCount((uint)s.Mask)==3)return Sparse(s,d,t,ring);
        Sweep? chosen=null;
        double best=1e6;
        bool confirmNext=false;
        foreach(var a in active){
            if(d<=a.Last||(a.Mask&(1<<(d-1)))==0)continue;
            double step=(t-a.LastTime)/(d-a.Last);
            if(step<55||step>850)continue;
            int skips=0;
            for(int j=a.Last+1;j<d;j++) if((a.Mask&(1<<(j-1)))!=0)skips++;
            if(skips>1)continue;
            double cost;
            bool provisional=false;
            if(a.Points.Count>=2) {
                cost=Math.Abs(a.Predict(d)-t);
                double tolerance=Math.Clamp(a.Step*.32,41,108);
                if(skips==0&&a.Points.Count<=3)tolerance=Math.Max(tolerance,Math.Min(185,a.Step*.85));
                // During fast back-to-back sweeps the tail can hide the
                // first flash and shorten the initial two-point estimate.
                // Keep adjacent evidence until Fit can reject the outlier.
                // The final residual and minimum-point checks stay unchanged.
                if(a.Mask==63 && skips==0 && s.Peak>=35)
                    tolerance=Math.Max(tolerance,a.Points.Count<=3 ? 112 : 68);
                // A timing error on a two-point fit is multiplied by the
                // distance to the next active record. Across an unlit gap,
                // retain a marginal third observation for Fit, but never
                // issue a press from it until a fourth landing confirms it.
                if(a.Points.Count==2 && a.Mask==s.Mask && skips==0 &&
                   d-a.Last>1 && d<6 && s.Peak>=35 && cost>tolerance) {
                    provisional=true;
                    tolerance=Math.Max(tolerance,Math.Min(165,52*(d-a.Last)));
                }
                if(cost>tolerance)continue;
                cost+=skips*15;
            }else{
                cost=120+skips*85+step*.05;
            }
            if(cost<best){chosen=a;best=cost;confirmNext=provisional;}
        }
        if(chosen==null) {
            // Recover from one missed leading flash. Later orphan hits never trigger by themselves.
            int before=System.Numerics.BitOperations.PopCount((uint)(s.Mask&((1<<(d-1))-1)));
            if(before>1 || d>4)return null;
            chosen=new(++serial,s.Mask);active.Add(chosen);
            if(active.Count>10)active.RemoveAt(0);
        }
        chosen.NeedsFourth|=confirmNext;
        chosen.Points.Add((d,t));chosen.Long|=ring;recent=chosen;
        return chosen.Fit();
    }
}
