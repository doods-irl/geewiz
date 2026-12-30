using System.Numerics;
using System.Runtime.CompilerServices;

namespace Geewiz;

/// <summary>
/// Finds what is wholly hidden behind walls and hills, so that it needn't be drawn: a small picture of how near the solid things in view are, made on the processor each frame
/// (so nothing waits for the graphics card, and nothing shows up a frame late), which the boxes of other things are then held against.
/// <para>
/// It only ever errs towards drawing. An occluder's outline is drawn in by half a pixel of this small picture and its depth taken at the far side of each pixel, ground is taken
/// at its lowest around each point, and a box is hidden only when every pixel it touches, and the ones next to them, is covered by something nearer.
/// </para>
/// </summary>
public sealed class OcclusionBuffer
{
    public const int Width = 384, Height = 216;
    const int Tile = 8, TilesAcross = Width / Tile, TilesDown = Height / Tile;
    const float Near = 0.02f;           // metres in front of the eye where triangles are cut
    const float Bias = 1.001f;          // a thing lying on a surface isn't behind it

    readonly float[] _nearness = new float[Width * Height];              // one over the distance, 0 where nothing is
    readonly float[] _least = new float[TilesAcross * TilesDown];        // the least in each tile
    Matrix4x4 _view;
    int _hidden;

    /// <summary>Whether anything can be hidden: false for a view without perspective, and until <see cref="Finish"/>.</summary>
    public bool Ready { get; private set; }

    /// <summary>Triangles drawn into it this frame.</summary>
    public int Triangles { get; private set; }

    /// <summary>How long it took to make (set by whoever makes it).</summary>
    public double Milliseconds { get; set; }

    /// <summary>How many boxes it has said are hidden this frame.</summary>
    public int Hidden => _hidden;

    /// <summary>Starts a new picture. Everything after is in the space <paramref name="viewProjection"/> takes (relative to the frame's origin).</summary>
    public void Begin(Matrix4x4 viewProjection)
    {
        _view = viewProjection;
        Ready = false;
        Triangles = _hidden = 0;
        Array.Clear(_nearness);
    }

    static bool HasPerspective(in Matrix4x4 m) => MathF.Abs(m.M14) + MathF.Abs(m.M24) + MathF.Abs(m.M34) > 1e-6f;

    // ---------------------------------------------------------------- what hides

    /// <summary>A mesh ready to be drawn into the picture: its points joined where they meet, and each triangle's neighbours, so that its outline from any side is known.</summary>
    public sealed class Shape
    {
        const int MostTriangles = 4000;
        internal Vector3[] Points = [];
        internal int[] Corners = [];        // three to a triangle
        internal int[] Neighbours = [];     // across the edge from each corner to the next: a triangle, or -1 for an open edge
        internal Vector4[] Faces = [];      // each triangle's plane, facing out
        int _version, _rebuilt;
        bool _unfit;

        static readonly ConditionalWeakTable<Mesh, Shape> Known = [];

        /// <summary>A mesh's shape, or null for one that is too detailed, or bends or changes all the time.</summary>
        public static Shape? Of(Mesh mesh)
        {
            if (mesh.TriangleCount is 0 or > MostTriangles || mesh.IsSkinned || mesh.Skin is not null || mesh.Morphs.Count > 0) return null;
            var shape = Known.GetValue(mesh, static _ => new Shape { _version = -1 });
            if (shape._unfit) return null;
            if (shape._version != mesh.Version)
            {
                if (++shape._rebuilt > 20) { shape._unfit = true; return null; }     // cloth and the like
                shape.Build(mesh);
                shape._version = mesh.Version;
            }
            return shape;
        }

        void Build(Mesh mesh)
        {
            var joined = new Dictionary<Vector3, int>();
            var points = new List<Vector3>();
            var corners = new List<int>(mesh.Indices.Count);
            var faces = new List<Vector4>();
            Span<int> t = stackalloc int[3];
            for (var i = 0; i + 2 < mesh.Indices.Count; i += 3)
            {
                for (var c = 0; c < 3; c++)
                {
                    var p = mesh.Positions[(int)mesh.Indices[i + c]] + Vector3.Zero;        // (turns -0 into 0)
                    if (!joined.TryGetValue(p, out t[c])) { joined[p] = t[c] = points.Count; points.Add(p); }
                }
                var normal = Vector3.Cross(points[t[1]] - points[t[0]], points[t[2]] - points[t[0]]);
                if (normal.LengthSquared() < 1e-20f) continue;
                normal = Vector3.Normalize(normal);
                faces.Add(new Vector4(normal, -Vector3.Dot(normal, points[t[0]])));
                corners.AddRange(t);
            }
            (Points, Corners, Faces) = ([.. points], [.. corners], [.. faces]);
            Neighbours = new int[Corners.Length];
            Array.Fill(Neighbours, -1);
            var edges = new Dictionary<(int, int), int>();
            for (var i = 0; i < Corners.Length; i++) if (!edges.TryAdd((Corners[i], Corners[Next(i)]), i)) edges[(Corners[i], Corners[Next(i)])] = -1;   // more than two meet: open
            foreach (var ((a, b), i) in edges)
                if (i >= 0 && edges.TryGetValue((b, a), out var other) && other >= 0) Neighbours[i] = other / 3;
        }

        public int TriangleCount => Faces.Length;

        internal static int Next(int corner) => corner % 3 == 2 ? corner - 2 : corner + 1;
    }

    readonly record struct Corner(float X, float Y, float W, int Out = 0);      // (Out: which sides of the picture it is past)

    Corner[] _corners = [];
    (int First, int Second)[] _atCorner = [];               // the outline's edges that meet at each point
    readonly List<(Corner From, Corner To)> _within = [];    // the ones the triangle being drawn must stay inside of
    bool[] _facing = [];

    /// <summary>Draws a solid thing in. <paramref name="eye"/> and <paramref name="world"/> are in the same space as the view.</summary>
    public void Add(Shape shape, Matrix4x4 world, Vector3 eye)
    {
        if (!HasPerspective(_view) || world.GetDeterminant() <= 0 || !Matrix4x4.Invert(world, out var back)) return;
        var from = new Vector4(Vector3.Transform(eye, back), 1);
        Project(shape.Points, world * _view);
        if (_facing.Length < shape.Faces.Length) _facing = new bool[shape.Faces.Length];
        for (var f = 0; f < shape.Faces.Length; f++) _facing[f] = Vector4.Dot(shape.Faces[f], from) > 0;
        // A triangle that only touches the outline with a corner is held within the outline's edges there too.
        if (_atCorner.Length < shape.Points.Length) _atCorner = new (int, int)[shape.Points.Length];
        Array.Fill(_atCorner, (-1, -1), 0, shape.Points.Length);
        bool Outline(int edge) => shape.Neighbours[edge] is var n && (n < 0 || !_facing[n]);
        for (var i = 0; i < shape.Corners.Length; i++)
            if (_facing[i / 3] && Outline(i))
            {
                Touch(shape.Corners[i], i);
                Touch(shape.Corners[Shape.Next(i)], i);
            }
        void Touch(int point, int edge) { ref var at = ref _atCorner[point]; if (at.First < 0) at.First = edge; else at.Second = edge; }

        for (var f = 0; f < shape.Faces.Length; f++)
        {
            if (!_facing[f]) continue;
            var i = f * 3;
            _within.Clear();
            for (var c = i; c < i + 3; c++)
            {
                var (first, second) = _atCorner[shape.Corners[c]];
                if (first >= 0 && first / 3 != f) Within(first);
                if (second >= 0 && second / 3 != f) Within(second);
            }
            void Within(int edge)
            {
                var (from, to) = (_corners[shape.Corners[edge]], _corners[shape.Corners[Shape.Next(edge)]]);
                if (from.W >= Near && to.W >= Near) _within.Add((from, to));
            }
            Triangle(_corners[shape.Corners[i]], _corners[shape.Corners[i + 1]], _corners[shape.Corners[i + 2]], Outline(i), Outline(i + 1), Outline(i + 2));
        }
    }

    void Project(ReadOnlySpan<Vector3> points, Matrix4x4 toClip)
    {
        if (_corners.Length < points.Length) _corners = new Corner[points.Length];
        for (var i = 0; i < points.Length; i++)
        {
            var clip = Vector4.Transform(points[i], toClip);
            _corners[i] = new Corner(clip.X, clip.Y, clip.W,
                (clip.X < -clip.W ? 1 : 0) | (clip.X > clip.W ? 2 : 0) | (clip.Y < -clip.W ? 4 : 0) | (clip.Y > clip.W ? 8 : 0) | (clip.W < Near ? 16 : 0));
        }
    }

    /// <summary>Draws ground in.</summary>
    public void Add(LowGround ground, Matrix4x4 world, Vector3 eye)
    {
        if (!HasPerspective(_view) || world.GetDeterminant() <= 0) return;
        _within.Clear();
        Project(ground.Points, world * _view);
        var n = ground.Across;
        var up = UpSide(_view);
        for (var z = 0; z + 1 < n; z++)
            for (var x = 0; x + 1 < n; x++)
            {
                var i = z * n + x;
                var (a, b, c, d) = (_corners[i], _corners[i + 1], _corners[i + n], _corners[i + n + 1]);
                Ground(a, c, b);
                Ground(b, c, d);
            }

        void Ground(Corner a, Corner b, Corner c)
        {
            if ((a.Out & b.Out & c.Out) != 0) return;
            // (the determinant of the three is the side of the triangle the eye is on, whatever is behind the eye)
            var side = (double)a.X * ((double)b.Y * c.W - (double)c.Y * b.W) - (double)a.Y * ((double)b.X * c.W - (double)c.X * b.W) + (double)a.W * ((double)b.X * c.Y - (double)c.X * b.Y);
            if (side * up > 0) Triangle(a, b, c, false, false, false);
        }
    }

    // Which sign the determinant above has for ground seen from above: it depends only on whether the projection turns the picture over.
    static double UpSide(in Matrix4x4 view)
    {
        var (r1, r2, r3) = (new Vector3(view.M11, view.M12, view.M14), new Vector3(view.M21, view.M22, view.M24), new Vector3(view.M31, view.M32, view.M34));
        // For directions a, b, c from the eye the determinant is det(a, b, c) · det(r1, r2, r3). Ground's a=(0,-1,0), c'=(0,-1,1), b'=(1,-1,0) taken in the order (a, c', b').
        var turn = Vector3.Dot(r1, Vector3.Cross(r2, r3));
        var wound = Vector3.Dot(new Vector3(0, -1, 0), Vector3.Cross(new Vector3(0, -1, 1), new Vector3(1, -1, 0)));
        return Math.Sign(turn) * Math.Sign(wound);
    }

    void Triangle(Corner a, Corner b, Corner c, bool ab, bool bc, bool ca)
    {
        var behind = (a.W < Near ? 1 : 0) + (b.W < Near ? 1 : 0) + (c.W < Near ? 1 : 0);
        if ((a.Out & b.Out & c.Out) != 0) return;     // wholly past one side of the picture, or behind the eye
        if (behind == 0) { Fill(a, b, c, ab, bc, ca); return; }
        // Cut at the near plane: what is left has three or four corners.
        Span<Corner> kept = stackalloc Corner[4];
        Span<bool> outline = stackalloc bool[4];
        var n = 0;
        Side(a, b, ab, kept, outline, ref n);
        Side(b, c, bc, kept, outline, ref n);
        Side(c, a, ca, kept, outline, ref n);
        if (n < 3) return;
        Fill(kept[0], kept[1], kept[2], outline[0], outline[1], n == 3 && outline[2]);
        if (n == 4) Fill(kept[0], kept[2], kept[3], false, outline[2], outline[3]);

        static void Side(Corner from, Corner to, bool line, Span<Corner> kept, Span<bool> outline, ref int n)
        {
            bool inFrom = from.W >= Near, inTo = to.W >= Near;
            if (inFrom) (kept[n], outline[n++]) = (from, inTo && line);
            if (inFrom == inTo) return;
            var t = (Near - from.W) / (to.W - from.W);
            var cut = new Corner(from.X + (to.X - from.X) * t, from.Y + (to.Y - from.Y) * t, Near);
            if (inFrom) { outline[n - 1] = line; (kept[n], outline[n++]) = (cut, true); }
            else (kept[n], outline[n++]) = (cut, line);
        }
    }

    void Fill(Corner p, Corner q, Corner r, bool pq, bool qr, bool rp)
    {
        double ip = 1.0 / p.W, iq = 1.0 / q.W, ir = 1.0 / r.W;
        double px = (p.X * ip * .5 + .5) * Width, py = (p.Y * ip * .5 + .5) * Height;
        double qx = (q.X * iq * .5 + .5) * Width, qy = (q.Y * iq * .5 + .5) * Height;
        double rx = (r.X * ir * .5 + .5) * Width, ry = (r.Y * ir * .5 + .5) * Height;
        var area = (qx - px) * (ry - py) - (qy - py) * (rx - px);
        if (Math.Abs(area) < 1e-6) return;
        var top = Math.Max(0, (int)Math.Ceiling(Math.Max(Math.Min(py, Math.Min(qy, ry)), -1) - .5));
        var bottom = Math.Min(Height - 1, (int)Math.Floor(Math.Min(Math.Max(py, Math.Max(qy, ry)), Height + 1) - .5));
        if (top > bottom) return;

        // Nearness is a plane over the picture. Its value for a pixel is the least anywhere in it.
        double dx = ((iq - ip) * (ry - py) - (ir - ip) * (qy - py)) / area, dy = ((ir - ip) * (qx - px) - (iq - ip) * (rx - px)) / area;
        var middle = ip - dx * px - dy * py - .5 * (Math.Abs(dx) + Math.Abs(dy));
        var (least, most) = ((float)Math.Min(ip, Math.Min(iq, ir)), (float)Math.Max(ip, Math.Max(iq, ir)));

        var sign = Math.Sign(area);
        var e0 = new Edge(px, py, qx, qy, sign, pq);
        var e1 = new Edge(qx, qy, rx, ry, sign, qr);
        var e2 = new Edge(rx, ry, px, py, sign, rp);
        Span<Edge> more = stackalloc Edge[6];
        var extra = 0;
        foreach (var (from, to) in _within)
        {
            if (extra == more.Length) break;
            var edge = new Edge((from.X / from.W * .5 + .5) * Width, (from.Y / from.W * .5 + .5) * Height, (to.X / to.W * .5 + .5) * Width, (to.Y / to.W * .5 + .5) * Height, sign, true);
            // Where the outline turns inwards the triangle goes on past the edge's line, and rightly.
            if (edge.Holds(px, py) && edge.Holds(qx, qy) && edge.Holds(rx, ry)) more[extra++] = edge;
        }
        var steps = new Vector<float>(_steps);
        Triangles++;
        for (var y = top; y <= bottom; y++)
        {
            double left = 0, right = Width - 1;
            e0.Narrow(y + .5, ref left, ref right);
            e1.Narrow(y + .5, ref left, ref right);
            e2.Narrow(y + .5, ref left, ref right);
            for (var i = 0; i < extra; i++) more[i].Narrow(y + .5, ref left, ref right);
            if (left > right) continue;
            int x = (int)Math.Ceiling(left), end = (int)Math.Floor(right);
            if (x > end) continue;
            var row = _nearness.AsSpan(y * Width, Width);
            var start = middle + dy * (y + .5) + dx * .5;
            var (low, high, slope) = (new Vector<float>(least), new Vector<float>(most), steps * (float)dx);
            for (; x + Vector<float>.Count <= end + 1; x += Vector<float>.Count)
            {
                var here = row.Slice(x, Vector<float>.Count);
                var value = Vector.Min(Vector.Max(new Vector<float>((float)(start + dx * x)) + slope, low), high);
                Vector.Max(value, new Vector<float>(here)).CopyTo(here);
            }
            for (; x <= end; x++) row[x] = MathF.Max(row[x], Math.Clamp((float)(start + dx * x), least, most));
        }
    }

    static readonly float[] _steps = [.. Enumerable.Range(0, Vector<float>.Count).Select(i => (float)i)];

    // The inside of an edge is where a·x + b·y + c >= 0. An outline edge comes in by half a pixel (the whole pixel must be inside); others go out by a hair so no cracks are left between triangles.
    readonly struct Edge
    {
        readonly double _a, _b, _c;

        public Edge(double x0, double y0, double x1, double y1, int sign, bool outline)
        {
            (_a, _b) = (-(y1 - y0) * sign, (x1 - x0) * sign);
            var size = Math.Abs(_a) + Math.Abs(_b);
            _c = -(_a * x0 + _b * y0) + (outline ? -.5 : 1e-3) * size;
        }

        /// <summary>Whether a point is on the inside of the line itself, give or take a hundredth of a pixel.</summary>
        public bool Holds(double x, double y) => _a * x + _b * y + _c >= -.51 * (Math.Abs(_a) + Math.Abs(_b));

        // (left and right are pixel numbers, whose middles are half a pixel on)
        public void Narrow(double y, ref double left, ref double right)
        {
            var rest = _b * y + _c;
            if (_a > 1e-12) left = Math.Max(left, -rest / _a - .5);
            else if (_a < -1e-12) right = Math.Min(right, -rest / _a - .5);
            else if (rest < 0) right = -1;
        }
    }

    /// <summary>The picture is done: <see cref="Hides(Vector3, Vector3)"/> can be asked, from any thread.</summary>
    public void Finish()
    {
        for (var ty = 0; ty < TilesDown; ty++)
            for (var tx = 0; tx < TilesAcross; tx++)
            {
                var least = float.MaxValue;
                for (var y = ty * Tile; y < (ty + 1) * Tile && least > 0; y++)
                    foreach (var value in _nearness.AsSpan(y * Width + tx * Tile, Tile)) least = MathF.Min(least, value);
                _least[ty * TilesAcross + tx] = least;
            }
        Ready = Triangles > 0;
    }

    // ---------------------------------------------------------------- what is hidden

    /// <summary>Whether a box (in the view's space) is wholly behind what was drawn in.</summary>
    public bool Hides(Vector3 min, Vector3 max) => Hides(new BoundingBox(min, max), Matrix4x4.Identity);

    /// <summary>Whether a box in a thing's own space, placed by <paramref name="world"/> (in the view's space), is wholly behind what was drawn in.</summary>
    public bool Hides(in BoundingBox box, in Matrix4x4 world)
    {
        if (!Ready) return false;
        var m = world * _view;
        var size = box.Max - box.Min;
        var first = Vector4.Transform(box.Min, m);
        var (alongX, alongY, alongZ) = (new Vector4(m.M11, m.M12, m.M13, m.M14) * size.X, new Vector4(m.M21, m.M22, m.M23, m.M24) * size.Y, new Vector4(m.M31, m.M32, m.M33, m.M34) * size.Z);
        float left = float.MaxValue, right = float.MinValue, low = float.MaxValue, high = float.MinValue, nearest = float.MaxValue;
        for (var i = 0; i < 8; i++)
        {
            var p = first;
            if ((i & 1) != 0) p += alongX;
            if ((i & 2) != 0) p += alongY;
            if ((i & 4) != 0) p += alongZ;
            if (!(p.W > Near)) return false;        // reaches the eye (or is not a number)
            nearest = MathF.Min(nearest, p.W);
            var (x, y) = (p.X / p.W, p.Y / p.W);
            (left, right, low, high) = (MathF.Min(left, x), MathF.Max(right, x), MathF.Min(low, y), MathF.Max(high, y));
        }
        // Off the picture is not hidden: whoever asks looks at what is in view first.
        if (left >= 1 || right <= -1 || low >= 1 || high <= -1) return false;
        int x0 = Pixel(left, Width) - 1, x1 = Pixel(right, Width) + 1, y0 = Pixel(low, Height) - 1, y1 = Pixel(high, Height) + 1;
        (x0, y0, x1, y1) = (Math.Max(x0, 0), Math.Max(y0, 0), Math.Min(x1, Width - 1), Math.Min(y1, Height - 1));
        var nearness = Bias / nearest;
        for (var ty = y0 / Tile; ty <= y1 / Tile; ty++)
            for (var tx = x0 / Tile; tx <= x1 / Tile; tx++)
            {
                if (_least[ty * TilesAcross + tx] > nearness) continue;
                var (fromX, toX) = (Math.Max(x0, tx * Tile), Math.Min(x1, tx * Tile + Tile - 1));
                for (var y = Math.Max(y0, ty * Tile); y <= Math.Min(y1, ty * Tile + Tile - 1); y++)
                    foreach (var value in _nearness.AsSpan(y * Width + fromX, toX - fromX + 1)) if (value <= nearness) return false;
            }
        Interlocked.Increment(ref _hidden);
        return true;
    }

    static int Pixel(float at, int size) => (int)MathF.Floor(Math.Clamp((at * .5f + .5f) * size, -2, size + 2));

    /// <summary>How near what covers a place in the picture is (one over metres; 0 for nothing), x and y from 0 to 1 with y up: for tests and for looking at it.</summary>
    public float At(float x, float y) => _nearness[Math.Clamp((int)(y * Height), 0, Height - 1) * Width + Math.Clamp((int)(x * Width), 0, Width - 1)];

    // ---------------------------------------------------------------- ground

    /// <summary>
    /// Ground as something to hide behind: a coarse sheet that is nowhere above the real one, each of its points being the lowest height in all the squares it is a corner of.
    /// </summary>
    public sealed class LowGround
    {
        internal readonly Vector3[] Points;
        internal readonly int Across;

        /// <param name="heights">Metres, <paramref name="resolution"/> × <paramref name="resolution"/>, row by row.</param>
        /// <param name="size">How far it reaches in x and z, middle at 0.</param>
        public LowGround(Func<int, float> heights, int resolution, Vector2 size, int most = 96)
        {
            var step = Math.Max(1, (int)MathF.Ceiling((resolution - 1) / (float)most));
            Across = (resolution - 1 + step - 1) / step + 1;
            var squares = new float[(Across - 1) * (Across - 1)];
            Parallel.For(0, Across - 1, z =>
            {
                for (var x = 0; x < Across - 1; x++)
                {
                    var low = float.MaxValue;
                    for (var j = z * step; j <= Math.Min((z + 1) * step, resolution - 1); j++)
                        for (var i = x * step; i <= Math.Min((x + 1) * step, resolution - 1); i++) low = MathF.Min(low, heights(j * resolution + i));
                    squares[z * (Across - 1) + x] = low;
                }
            });
            Points = new Vector3[Across * Across];
            for (var z = 0; z < Across; z++)
                for (var x = 0; x < Across; x++)
                {
                    var low = float.MaxValue;
                    for (var j = Math.Max(z - 1, 0); j <= Math.Min(z, Across - 2); j++)
                        for (var i = Math.Max(x - 1, 0); i <= Math.Min(x, Across - 2); i++) low = MathF.Min(low, squares[j * (Across - 1) + i]);
                    Points[z * Across + x] = new Vector3((Math.Min(x * step, resolution - 1) / (float)(resolution - 1) - .5f) * size.X, low,
                        (Math.Min(z * step, resolution - 1) / (float)(resolution - 1) - .5f) * size.Y);
                }
        }

        sealed class Made { public int Version = -1, Seen = -1, Still; public Vector3 Size; public Task<LowGround>? Work; }
        static readonly ConditionalWeakTable<Terrain, Made> Known = [];

        /// <summary>A terrain's, once it has been still for some frames and it is worked out (in the background); null until then and while it is being shaped.</summary>
        public static LowGround? Of(Terrain terrain)
        {
            var made = Known.GetValue(terrain, static _ => new Made());
            if (made.Version == terrain.HeightVersion && made.Size == terrain.Size) return made.Work is { IsCompletedSuccessfully: true } done ? done.Result : null;
            if (made.Seen != terrain.HeightVersion) { (made.Seen, made.Still) = (terrain.HeightVersion, 0); return null; }
            if (++made.Still < 20) return null;
            var (resolution, size) = (terrain.Resolution, terrain.Size);
            var heights = terrain.Data.AllHeights();
            (made.Version, made.Size) = (terrain.HeightVersion, size);
            // (a little lower still: the ground is drawn with less detail further off)
            made.Work = Task.Run(() => new LowGround(i => heights[i] / 65535f * size.Y - .25f, resolution, new Vector2(size.X, size.Z)));
            return null;
        }
    }
}
