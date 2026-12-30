using System.Numerics;
using System.Text.Json.Serialization;

namespace Geewiz;

public enum UILayoutMode { Vertical, Horizontal, Grid }
public enum UIAlignment { Start, Center, End, Stretch }

/// <summary>An invisible rectangle arranging direct children in hierarchy order.</summary>
public sealed class UILayoutGroup : UIElement
{
    public UILayoutMode Mode { get; set; }
    public float Padding { get; set; } = 8;
    public float Spacing { get; set; } = 8;
    public UIAlignment Alignment { get; set; } = UIAlignment.Stretch;
    public bool EqualSize { get; set; }
    public int Columns { get; set; } = 2;
    public float RowHeight { get; set; } = 60;
    public bool ClipChildren { get; set; }
    public bool Scrollable { get; set; }
    /// <summary>Fixed-size slots indexed by child order. RowHeight sets the scrolling-axis extent.</summary>
    public bool Virtualize { get; set; }
    internal bool Windowed => Scrollable && Virtualize;
    Action<UIElement,int>? _bind;
    int _itemCount;
    readonly Dictionary<UIElement,int> _indices = [];

    /// <summary>Reuse direct children for logical rows. Provide enough controls for the
    /// viewport plus three spare rows. Call again when data changes, outside layout.</summary>
    public void SetVirtualItems(int count, Action<UIElement,int> bind)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        ArgumentNullException.ThrowIfNull(bind);
        Scrollable = Virtualize = true;
        _itemCount = count;
        _bind = bind;
        foreach (var child in _indices.Keys) UISystem.ReleaseRow(child);
        _indices.Clear();
    }

    internal IEnumerable<(UIElement Child,Vector2 Position,Vector2 Size)> Window(Vector2 origin,Vector2 bounds,float scale)
    {
        var children = Entity!.Children;
        int count = _bind == null ? children.Count : _itemCount;
        int columns = Mode==UILayoutMode.Grid ? Math.Clamp(Columns,1,1024) : 1;
        int rows = count==0 ? 0 : 1+(count-1)/columns;
        float extent = Math.Max(1,RowHeight), gap = Math.Max(0,Spacing), step = extent+gap;
        Scale = Math.Max(.0001f,scale);
        float length = Axis(bounds)/Scale;
        float pad = Math.Min(length*.5f,Math.Max(0,Padding));
        MaxScroll = rows==0 ? 0 : Math.Max(0,rows*step-gap+2*pad-length);
        ScrollOffset = float.IsFinite(ScrollOffset) ? Math.Clamp(ScrollOffset,0,MaxScroll) : 0;
        if (rows==0) yield break;
        float cross = (Horizontal ? bounds.Y : bounds.X)/Scale-(MaxScroll>0 ? 12 : 0);
        float width = Math.Max(0,cross-2*pad-(columns-1)*gap)/columns;
        // One extra row at each end lets keyboard focus cross a viewport edge.
        int first = Math.Max(0,(int)MathF.Floor((ScrollOffset-pad)/step)-1);
        int end = Math.Min(rows,(int)MathF.Ceiling((ScrollOffset+length-pad)/step)+1);
        int last = (int)Math.Min(count,(long)end*columns);
        if (_bind!=null && children.Count<last-first*columns)
            throw new InvalidOperationException($"Virtual list needs at least {last-first*columns} child controls for this viewport.");
        for (int i=first*columns;i<last;i++)
        {
            var entity = children[i%children.Count];
            if (!entity.Active || entity.Get<UIElement>() is not { Enabled:true } child) continue;
            if (_bind!=null && (!_indices.TryGetValue(child,out int previous) || previous!=i))
            {
                UISystem.ReleaseRow(child);
                _bind(child,i);
                _indices[child]=i;
            }
            float at = pad+i/columns*step-ScrollOffset;
            float across = pad+i%columns*(gap+width);
            yield return (child,origin+Scale*(Horizontal ? new Vector2(at,across) : new Vector2(across,at)),
                Scale*(Horizontal ? new Vector2(extent,width) : new Vector2(width,extent)));
        }
    }
    public float WheelStep { get; set; } = 48;

    /// <summary>Scroll by dragging the rows, as with a finger; let go while moving and it glides on.</summary>
    public bool DragToScroll { get; set; }
    [JsonIgnore, Hide] public float ScrollOffset { get; set; }
    [JsonIgnore, Hide] public float MaxScroll { get; private set; }
    internal bool Horizontal => Mode==UILayoutMode.Horizontal;
    internal float Scale { get; private set; }=1;
    internal float Axis(Vector2 p) => Horizontal ? p.X : p.Y;
    internal Vector2 Direction => Horizontal ? Vector2.UnitX : Vector2.UnitY;
    internal Vector2 Viewport => Vector2.Max(Vector2.Zero,ScreenSize-
        (Vector2.One-Direction)*(MaxScroll>0 ? 12*Scale : 0));

    internal bool Move(float delta)
    {
        float before=ScrollOffset;
        ScrollOffset=Math.Clamp(before+delta,0,MaxScroll);
        return before!=ScrollOffset;
    }

    internal (Vector2 Origin,Vector2 Size,float Thumb,float Travel) Bar()
    {
        float length=Axis(ScreenSize);
        float thumb=Math.Min(length,Math.Max(18*Scale,length*length/(length+MaxScroll*Scale)));
        return (ScreenPosition+Viewport*(Vector2.One-Direction),ScreenSize-Viewport+Direction*length,
            thumb,length-thumb);
    }

    public IEnumerable<(UIElement Child,Vector2 Position,Vector2 Size)> Arrange(Vector2 origin,Vector2 bounds,float scale,bool preview=false)
    {
        if (Entity == null) yield break;
        if (Windowed && !preview)
        {
            foreach (var item in Window(origin,bounds,scale)) yield return item;
            yield break;
        }
        var children = Entity.Children.Where(e=>e.Active)
            .Select(e=>e.Components.OfType<UIElement>().FirstOrDefault(c=>c.Enabled)).OfType<UIElement>().ToArray();
        if (children.Length==0)
        {
            if(!preview) MaxScroll=ScrollOffset=0;
            yield break;
        }
        var inset=Vector2.Min(bounds*.5f,new Vector2(Math.Max(0,Padding)*scale));
        var space=Vector2.Max(Vector2.Zero,bounds-2*inset);
        origin+=inset;
        float gap=Math.Max(0,Spacing)*scale;
        bool row=Mode==UILayoutMode.Horizontal;
        float length=row ? space.X : space.Y;
        float width=row ? space.Y : space.X;
        float even=Math.Max(0,length-gap*(children.Length-1))/children.Length;
        if (Scrollable && scale>0)
        {
            int columns=Math.Clamp(Columns,1,1024);
            int rows=(children.Length+columns-1)/columns;
            float content=Mode==UILayoutMode.Grid
                ? rows*Math.Max(0,RowHeight)*scale+(rows-1)*gap
                : (EqualSize ? even*children.Length : children.Sum(c=>Math.Max(0,Axis(c.Size))*scale))+
                    gap*(children.Length-1);
            float maximum=Math.Max(0,content-length)/scale;
            if (maximum>0)
            {
                width=Math.Max(0,width-12*scale);
                if(!row) space.X=width;
            }
            if (!preview)
            {
                Scale=scale;
                MaxScroll=maximum;
                ScrollOffset=float.IsFinite(ScrollOffset) ? Math.Clamp(ScrollOffset,0,maximum) : 0;
                origin-=Direction*(ScrollOffset*scale);
            }
        }
        else if (!preview) MaxScroll=ScrollOffset=0;
        float at=0;
        for(int i=0;i<children.Length;i++)
        {
            var child=children[i];
            if (Mode==UILayoutMode.Grid)
            {
                int columns=Math.Clamp(Columns,1,1024);
                float w=Math.Max(0,space.X-gap*(columns-1))/columns;
                float h=Math.Max(0,RowHeight)*scale;
                yield return (child,origin+new Vector2(i%columns*(w+gap),i/columns*(h+gap)),new(w,h));
                continue;
            }
            var preferred=Vector2.Max(Vector2.Zero,child.Size*scale);
            float extent=EqualSize ? even : row ? preferred.X : preferred.Y;
            float cross=Alignment==UIAlignment.Stretch ? width : row ? preferred.Y : preferred.X;
            float start=Alignment switch { UIAlignment.Center=>(width-cross)/2, UIAlignment.End=>width-cross, _=>0 };
            yield return (child,origin+(row ? new Vector2(at,start) : new Vector2(start,at)),
                row ? new Vector2(extent,cross) : new Vector2(cross,extent));
            at+=extent+gap;
        }
    }
}
