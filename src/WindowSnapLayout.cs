using System.Drawing;

namespace MsSftp;

// Geometry only: no HWNDs, window messages or monitor APIs. Every split is
// constrained by the minimum dimensions of all of its descendant windows.
internal enum SnapSide { Left, Right, Top, Bottom }
internal abstract record SnapNode
{
    internal abstract Size Minimum { get; }
    internal abstract SnapNode? Remove(int id);
    internal abstract void Layout(Rectangle area, Dictionary<int,Rectangle> result);
}
internal sealed record SnapLeaf(int Id, Size Required) : SnapNode
{
    internal override Size Minimum => Required;
    internal override SnapNode? Remove(int id)=>id==Id?null:this;
    internal override void Layout(Rectangle area,Dictionary<int,Rectangle> result)=>result.Add(Id,area);
}
internal sealed record SnapSplit(bool SideBySide, SnapNode First, SnapNode Second, double Share) : SnapNode
{
    internal override Size Minimum => SideBySide
        ? new Size(First.Minimum.Width+Second.Minimum.Width,Math.Max(First.Minimum.Height,Second.Minimum.Height))
        : new Size(Math.Max(First.Minimum.Width,Second.Minimum.Width),First.Minimum.Height+Second.Minimum.Height);
    internal override SnapNode? Remove(int id)
    {
        var a=First.Remove(id);var b=Second.Remove(id);
        return a==null?b:b==null?a:this with {First=a,Second=b};
    }
    internal override void Layout(Rectangle area,Dictionary<int,Rectangle> result)
    {
        int extent=SideBySide?area.Width:area.Height;
        int lo=SideBySide?First.Minimum.Width:First.Minimum.Height;
        int hi=extent-(SideBySide?Second.Minimum.Width:Second.Minimum.Height);
        int cut=Math.Clamp((int)Math.Round(extent*Share),lo,hi);
        if(SideBySide){
            First.Layout(new Rectangle(area.X,area.Y,cut,area.Height),result);
            Second.Layout(new Rectangle(area.X+cut,area.Y,extent-cut,area.Height),result);
        }else{
            First.Layout(new Rectangle(area.X,area.Y,area.Width,cut),result);
            Second.Layout(new Rectangle(area.X,area.Y+cut,area.Width,extent-cut),result);
        }
    }
}
internal sealed record SnapPlan(SnapNode Root, Rectangle Area, Dictionary<int,Rectangle> Bounds);
internal static class WindowSnapLayout
{
    internal static (SnapSide Side,int Distance)? Near(Rectangle moving,Rectangle target,int threshold)
    {
        if(moving.Width<=0||moving.Height<=0||target.Width<=0||target.Height<=0)return null;
        int ox=Math.Min(moving.Right,target.Right)-Math.Max(moving.Left,target.Left);
        int oy=Math.Min(moving.Bottom,target.Bottom)-Math.Max(moving.Top,target.Top);
        // Avoid diagonal corner snaps and accidental attachment across a tiny overlap.
        int minX=Math.Min(Math.Min(moving.Width,target.Width),Math.Max(threshold,Math.Min(moving.Width,target.Width)/5));
        int minY=Math.Min(Math.Min(moving.Height,target.Height),Math.Max(threshold,Math.Min(moving.Height,target.Height)/5));
        (SnapSide Side,int Distance)? best=null;
        void Check(SnapSide side,int d,bool overlap){
            if(overlap&&d<=threshold&&(best==null||d<best.Value.Distance))best=(side,d);
        }
        Check(SnapSide.Left,Math.Abs(moving.Right-target.Left),oy>=minY);
        Check(SnapSide.Right,Math.Abs(moving.Left-target.Right),oy>=minY);
        Check(SnapSide.Top,Math.Abs(moving.Bottom-target.Top),ox>=minX);
        Check(SnapSide.Bottom,Math.Abs(moving.Top-target.Bottom),ox>=minX);
        return best;
    }
    // A three-pane T layout has one unsplit lane opposite a split lane.
    // Fill that lane before creating another row/column outside the group.
    internal static (SnapPlan Plan,int Distance)? FillLane(SnapNode root,Rectangle area,SnapLeaf moving,Rectangle dragged,int threshold,Rectangle work)
    {
        if(root is not SnapSplit split||!work.Contains(area))return null;
        if(root.Minimum.Width>area.Width||root.Minimum.Height>area.Height)return null;
        var existing=new Dictionary<int,Rectangle>();root.Layout(area,existing);
        (SnapPlan Plan,int Distance)? best=null;
        void Visit(SnapNode node,Func<SnapNode,SnapNode> replace){
            if(node is not SnapSplit parent)return;
            void TryLane(SnapNode lane,SnapNode other,bool first){
                if(lane is not SnapLeaf leaf||other is not SnapSplit opposite||opposite.SideBySide==parent.SideBySide||
                    opposite.First is not SnapLeaf||opposite.Second is not SnapLeaf)return;
                var box=existing[leaf.Id];var hit=Near(dragged,box,threshold);
                bool horizontal=!parent.SideBySide;
                bool AlongLane(SnapSide side)=>horizontal?side is SnapSide.Left or SnapSide.Right:side is SnapSide.Top or SnapSide.Bottom;
                // Also permit dragging a smaller window over the outer half of
                // the full-width/height lane, aligned to its outer edge.
                if(hit==null||!AlongLane(hit.Value.Side)){
                    int overlap=horizontal?Math.Min(dragged.Bottom,box.Bottom)-Math.Max(dragged.Top,box.Top):
                        Math.Min(dragged.Right,box.Right)-Math.Max(dragged.Left,box.Left);
                    int axis=horizontal?box.Width:box.Height;
                    int centre=horizontal?dragged.Left+dragged.Width/2:dragged.Top+dragged.Height/2;
                    int mid=horizontal?box.Left+box.Width/2:box.Top+box.Height/2;
                    int d1=horizontal?Math.Abs(dragged.Left-box.Left):Math.Abs(dragged.Top-box.Top);
                    int d2=horizontal?Math.Abs(dragged.Right-box.Right):Math.Abs(dragged.Bottom-box.Bottom);
                    // A drop at the perpendicular outer edge, offset toward
                    // either half of the lane, fills that half too. A centred
                    // drop still creates a new row or column.
                    if(hit is {} adjacent&&!AlongLane(adjacent.Side)){
                        if(centre<mid-axis/8)hit=(horizontal?SnapSide.Left:SnapSide.Top,adjacent.Distance);
                        else if(centre>mid+axis/8)hit=(horizontal?SnapSide.Right:SnapSide.Bottom,adjacent.Distance);
                    }
                    if((hit==null||!AlongLane(hit.Value.Side))&&overlap>=Math.Min(threshold,horizontal?box.Height:box.Width)){
                        if(centre<mid-axis/8&&d1<=threshold)hit=(horizontal?SnapSide.Left:SnapSide.Top,d1);
                        else if(centre>mid+axis/8&&d2<=threshold)hit=(horizontal?SnapSide.Right:SnapSide.Bottom,d2);
                    }
                }
                if(hit is not {} h||!AlongLane(h.Side)||best!=null&&h.Distance>=best.Value.Distance)return;
                bool before=h.Side is SnapSide.Left or SnapSide.Top;
                // Mirror the sibling's split ratio so both lanes align.
                var added=new SnapSplit(horizontal,before?moving:leaf,before?leaf:moving,opposite.Share);
                var updated=replace(first?parent with {First=added}:parent with {Second=added});
                if(updated.Minimum.Width>area.Width||updated.Minimum.Height>area.Height)return;
                var rects=new Dictionary<int,Rectangle>();updated.Layout(area,rects);
                best=(new SnapPlan(updated,area,rects),h.Distance);
            }
            TryLane(parent.First,parent.Second,true);TryLane(parent.Second,parent.First,false);
            Visit(parent.First,next=>replace(parent with {First=next}));
            Visit(parent.Second,next=>replace(parent with {Second=next}));
        }
        Visit(split,n=>n);
        return best;
    }
    internal static Size NaturalSize(SnapNode node,Func<int,Size> preferred)=>node switch{
        SnapLeaf leaf=>new Size(Math.Max(leaf.Minimum.Width,preferred(leaf.Id).Width),Math.Max(leaf.Minimum.Height,preferred(leaf.Id).Height)),
        SnapSplit split=>Combine(split.SideBySide,NaturalSize(split.First,preferred),NaturalSize(split.Second,preferred)),
        _=>throw new InvalidOperationException()
    };
    static Size Combine(bool horizontal,Size a,Size b)=>horizontal?new(a.Width+b.Width,Math.Max(a.Height,b.Height)):new(Math.Max(a.Width,b.Width),a.Height+b.Height);
    internal static Rectangle Fit(Rectangle at,Size size,Rectangle work)
    {
        int w=Math.Min(size.Width,work.Width),h=Math.Min(size.Height,work.Height);
        return new Rectangle(Math.Clamp(at.X,work.Left,work.Right-w),Math.Clamp(at.Y,work.Top,work.Bottom-h),w,h);
    }
    internal static SnapPlan? Insert(SnapNode target,Rectangle area,SnapLeaf moving,Rectangle dragged,SnapSide side,Rectangle work)
    {
        bool horizontal=side is SnapSide.Left or SnapSide.Right;
        bool before=side is SnapSide.Left or SnapSide.Top;
        int oldExtent=horizontal?area.Width:area.Height, newExtent=horizontal?dragged.Width:dragged.Height;
        if(oldExtent<=0||newExtent<=0||work.Width<=0||work.Height<=0)return null;
        double newShare=newExtent/(double)(oldExtent+newExtent);
        // Allocate proportionally to the existing and incoming sizes; grow the
        // bounding rectangle first, then shrink/reflow if the monitor is full.
        SnapNode root=before?new SnapSplit(horizontal,moving,target,newShare):new SnapSplit(horizontal,target,moving,1-newShare);
        Size min=root.Minimum;
        if(min.Width>work.Width||min.Height>work.Height)return null;
        int w=Math.Clamp(horizontal?area.Width+dragged.Width:Math.Max(area.Width,dragged.Width),min.Width,work.Width);
        int h=Math.Clamp(horizontal?Math.Max(area.Height,dragged.Height):area.Height+dragged.Height,min.Height,work.Height);
        int x=Math.Clamp(side==SnapSide.Left?area.Right-w:area.Left,work.Left,work.Right-w);
        int y=Math.Clamp(side==SnapSide.Top?area.Bottom-h:area.Top,work.Top,work.Bottom-h);
        var result=new Dictionary<int,Rectangle>();var bounds=new Rectangle(x,y,w,h);
        root.Layout(bounds,result);
        return new SnapPlan(root,bounds,result);
    }
}
