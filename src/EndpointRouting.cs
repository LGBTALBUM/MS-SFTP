namespace MsSftp;

// Per job (or small-file batch) scheduler. These are configured SSH endpoints,
// not OS interfaces or verified WAN identities. No DNS, route or adapter changes.
internal sealed class EndpointRouting(bool multi)
{
    sealed class PathState
    {
        internal int Busy, Failures;
        internal double Rate;
        internal bool Tested;
        internal long LastTest, Cooldown;
    }
    readonly object gate = new();
    readonly PathState[] paths = Enumerable.Range(0,multi?2:1).Select(_=>new PathState()).ToArray();

    internal Lease Acquire(int preferred=-1,int avoid=-1,long? timestamp=null)
    {
        long now=timestamp??Environment.TickCount64;
        lock(gate){
            var eligible=Enumerable.Range(0,paths.Length).Where(i=>paths[i].Cooldown<=now).ToArray();
            if(eligible.Length==0)eligible=[Enumerable.Range(0,paths.Length).MinBy(i=>paths[i].Cooldown)];
            if(eligible.Length>1&&eligible.Contains(avoid))eligible=eligible.Where(i=>i!=avoid).ToArray();
            // Probe unused endpoints once, then periodically retest an idle path.
            int chosen=-1;
            foreach(int i in eligible)
                if(paths[i].Busy==0&&(!paths[i].Tested||now-paths[i].LastTest>=30000)){chosen=i;break;}
            if(chosen<0){
                double fallback=paths.Where(p=>p.Rate>0).Select(p=>p.Rate).DefaultIfEmpty(1).Average();
                double Cost(int i)=>(paths[i].Busy+1)/Math.Max(1e-9,paths[i].Rate>0?paths[i].Rate:fallback)*(1+paths[i].Failures);
                chosen=eligible.MinBy(Cost);
                // Keep established connections if the expected gain is small.
                if(eligible.Contains(preferred)&&Cost(preferred)<=Cost(chosen)*1.25)chosen=preferred;
            }
            paths[chosen].Busy++;
            return new Lease(this,chosen);
        }
    }
    void Release(int index,long bytes,double seconds,bool failed,bool tested,long now)
    {
        lock(gate){
            var p=paths[index];p.Busy--;
            if(!tested)return; // cancellation/reset is not a network failure
            p.Tested=true;p.LastTest=now;
            if(failed){
                p.Failures=Math.Min(4,p.Failures+1);
                p.Cooldown=now+Math.Min(60000,5000L*(1<<p.Failures));
            }else{
                // Tiny files mostly measure open/seek overhead, not throughput.
                if(bytes>=131072&&seconds>0&&double.IsFinite(seconds)){
                    double rate=bytes/Math.Max(.05,seconds);
                    p.Rate=p.Rate==0?rate:.75*p.Rate+.25*rate;
                }
                // A success already in flight must not erase an active cooldown.
                if(now>=p.Cooldown)p.Failures=Math.Max(0,p.Failures-1);
            }
        }
    }
    internal sealed class Lease(EndpointRouting owner,int index) : IDisposable
    {
        bool released;
        internal int Index { get; }=index;
        internal void Success(long bytes,double seconds,long? now=null)=>Finish(bytes,seconds,false,true,now);
        internal void Failure(long? now=null)=>Finish(0,0,true,true,now);
        void Finish(long bytes,double seconds,bool failed,bool tested,long? now){
            if(released)return;
            released=true;owner.Release(Index,bytes,seconds,failed,tested,now??Environment.TickCount64);
        }
        public void Dispose()=>Finish(0,0,false,false,null);
    }
}
