using System.Numerics;

namespace Geewiz.Editor.Builtins;

/// <summary>
/// Clickable icons in the Scene view for things you can't otherwise click on: cameras and lights. Each is
/// drawn where its object is, in a shape that says what it is (lights in their own colour), and clicking it
/// selects the object, ahead of any mesh behind it.
/// </summary>
public static class SceneIcons
{
    public enum Kind { Camera, Sun, Point, Spot, Area, Mesh, Laser, Sound, Listener, Particles, Decal, Line }

    /// <summary>An icon on screen: whose, which, where (pixels in the view) and how far from the camera.</summary>
    public readonly record struct Placed(Entity Entity, Kind Kind, Vector2 Screen, float Depth, Vector4 Color);

    /// <summary>Clicks this close to an icon's middle (pixels) pick it.</summary>
    public const float HitRadius = 13f;

    /// <summary>Every visible icon, nearest last (so it draws on top).</summary>
    public static List<Placed> Place(Scene scene, Matrix4x4 viewProjection, Vector2 size)
    {
        var icons = new List<Placed>();
        foreach (var entity in scene.All())
        {
            if (!entity.IsActiveInHierarchy() || KindOf(entity, out var color) is not { } kind) continue;
            var clip = Vector4.Transform(new Vector4(entity.Transform.WorldPosition(), 1), viewProjection);
            if (clip.W <= 0.01f) continue; // behind the camera
            var ndc = new Vector2(clip.X, clip.Y) / clip.W;
            if (MathF.Abs(ndc.X) > 1.1f || MathF.Abs(ndc.Y) > 1.1f) continue;
            icons.Add(new Placed(entity, kind, new Vector2((ndc.X + 1) / 2 * size.X, (1 - ndc.Y) / 2 * size.Y), clip.W, color));
        }
        icons.Sort((a, b) => b.Depth.CompareTo(a.Depth));
        return icons;
    }

    static Kind? KindOf(Entity entity, out Vector4 color)
    {
        color = new Vector4(0.86f, 0.88f, 0.92f, 1);
        if (entity.Components.OfType<ILightSource>().FirstOrDefault() is { Enabled: true } light)
        {
            // The light's own colour, kept bright enough to see.
            var c = new Vector3(light.Color.X, light.Color.Y, light.Color.Z);
            c = Vector3.Lerp(c / MathF.Max(MathF.Max(c.X, MathF.Max(c.Y, c.Z)), 1e-3f), Vector3.One, 0.25f);
            color = new Vector4(c, 1);
            return light.Kind switch
            {
                LightType.Directional => Kind.Sun,
                LightType.Spot => Kind.Spot,
                LightType.Area => Kind.Area,
                LightType.Mesh => Kind.Mesh,
                LightType.Laser => Kind.Laser,
                _ => Kind.Point,
            };
        }
        if (entity.Get<Camera>() is not null) return Kind.Camera;
        if (entity.Get<ParticleSystem>() is { Enabled: true }) { color = new Vector4(1f, 0.72f, 0.3f, 1); return Kind.Particles; }
        if (entity.Get<Decal>() is { Enabled: true } decal) { color = new Vector4(Vector3.Lerp(new(decal.Color.X, decal.Color.Y, decal.Color.Z), Vector3.One, 0.4f), 1); return Kind.Decal; }
        if (entity.Components.OfType<RibbonRenderer>().FirstOrDefault() is { Enabled: true } && entity.Get<MeshRenderer>() is null) { color = new Vector4(0.55f, 0.85f, 1f, 1); return Kind.Line; }
        if (entity.Get<AudioSource>() is { Enabled: true }) { color = new Vector4(0.95f, 0.55f, 0.72f, 1); return Kind.Sound; }
        if (entity.Get<AudioListener>() is { Enabled: true }) { color = new Vector4(0.95f, 0.55f, 0.72f, 1); return Kind.Listener; }
        return null;
    }

    /// <summary>The object whose icon is under the mouse (the nearest to the camera, if several overlap), or null.</summary>
    public static Entity? Pick(IReadOnlyList<Placed> icons, Vector2 mouse) =>
        icons.Where(i => Vector2.Distance(i.Screen, mouse) <= (IsDot(i.Kind) ? 7f : HitRadius)).OrderBy(i => i.Depth).Select(i => i.Entity).FirstOrDefault();

    /// <summary>A decal shows itself, so its icon is a small dot that doesn't cover it; other things need the full size.</summary>
    static bool IsDot(Kind kind) => kind == Kind.Decal;

    static readonly Vector4 Halo = new(0.08f, 0.09f, 0.11f, 0.72f);
    static readonly Vector4 SelectedRing = new(1f, 0.62f, 0.15f, 1f);
    static readonly Vector4 HoverRing = new(1f, 1f, 1f, 0.55f);

    /// <summary>Draws the icons over the view: a dark disc, the glyph, and a ring when selected or hovered.</summary>
    public static void Draw(Gui gui, IReadOnlyList<Placed> icons, IReadOnlyCollection<Entity> selected, Vector2? mouse)
    {
        var hovered = mouse is { } m ? Pick(icons, m) : null;
        foreach (var icon in icons)
        {
            var c = icon.Screen;
            gui.OverlayCircle(c, IsDot(icon.Kind) ? 4.2f : 11.5f, Halo, filled: true);
            Glyph(gui, icon.Kind, c, icon.Color);
            if (selected.Contains(icon.Entity)) gui.OverlayCircle(c, IsDot(icon.Kind) ? 6f : 12.5f, SelectedRing, thickness: 2f);
            else if (icon.Entity == hovered) gui.OverlayCircle(c, IsDot(icon.Kind) ? 6f : 12.5f, HoverRing, thickness: 1.5f);
        }
    }

    static void Glyph(Gui gui, Kind kind, Vector2 c, Vector4 color)
    {
        switch (kind)
        {
            case Kind.Camera:
                gui.OverlayRect(c + new Vector2(-7, -4.5f), c + new Vector2(2.5f, 4.5f), color, 1.5f);
                gui.OverlayTriangle(c + new Vector2(2, 0), c + new Vector2(7.5f, -4.5f), c + new Vector2(7.5f, 4.5f), color);
                gui.OverlayCircle(c + new Vector2(-4.5f, -6.5f), 2f, color, filled: true);
                gui.OverlayCircle(c + new Vector2(0, -6.5f), 2f, color, filled: true);
                break;
            case Kind.Sun:
                gui.OverlayCircle(c, 3.6f, color, filled: true);
                for (var i = 0; i < 8; i++)
                {
                    var d = new Vector2(MathF.Cos(i * MathF.PI / 4), MathF.Sin(i * MathF.PI / 4));
                    gui.OverlayLine(c + d * 5.5f, c + d * 8.5f, color, 1.6f);
                }
                break;
            case Kind.Point:
                gui.OverlayCircle(c + new Vector2(0, -1.5f), 5f, color, filled: true);
                gui.OverlayRect(c + new Vector2(-2.5f, 3.5f), c + new Vector2(2.5f, 7f), color, 0.5f);
                break;
            case Kind.Spot:
                gui.OverlayTriangle(c + new Vector2(0, -7), c + new Vector2(-6.5f, 6), c + new Vector2(6.5f, 6), color);
                gui.OverlayCircle(c + new Vector2(0, -6), 2.2f, color, filled: true);
                break;
            case Kind.Area:
                gui.OverlayRect(c + new Vector2(-7, -5), c + new Vector2(7, 5), color, 1f, 1.6f);
                for (var x = -4; x <= 4; x += 4) gui.OverlayLine(c + new Vector2(x, -2), c + new Vector2(x, 2.5f), color, 1.4f);
                break;
            case Kind.Sound: // a speaker with sound waves
                gui.OverlayRect(c + new Vector2(-7, -2.5f), c + new Vector2(-4, 2.5f), color, 0.5f);
                gui.OverlayTriangle(c + new Vector2(-4, -2.5f), c + new Vector2(0, -6), c + new Vector2(0, 6), color);
                gui.OverlayTriangle(c + new Vector2(-4, -2.5f), c + new Vector2(0, 6), c + new Vector2(-4, 2.5f), color);
                gui.OverlayLine(c + new Vector2(3, -3), c + new Vector2(3, 3), color, 1.5f);
                gui.OverlayLine(c + new Vector2(6, -5), c + new Vector2(6, 5), color, 1.5f);
                break;
            case Kind.Particles: // a spray of dots
                gui.OverlayCircle(c + new Vector2(0, 4), 2.2f, color, filled: true);
                gui.OverlayCircle(c + new Vector2(-4, -1), 1.8f, color, filled: true);
                gui.OverlayCircle(c + new Vector2(4, -1), 1.8f, color, filled: true);
                gui.OverlayCircle(c + new Vector2(-2, -5), 1.4f, color, filled: true);
                gui.OverlayCircle(c + new Vector2(2.5f, -5.5f), 1.4f, color, filled: true);
                break;
            case Kind.Decal: // a dot: the picture is there to see
                gui.OverlayCircle(c, 2.6f, color, filled: true);
                break;
            case Kind.Line: // a bent line and its ends
                gui.OverlayLine(c + new Vector2(-6, 4), c + new Vector2(-1, -4), color, 1.8f);
                gui.OverlayLine(c + new Vector2(-1, -4), c + new Vector2(6, 2), color, 1.8f);
                gui.OverlayCircle(c + new Vector2(-6, 4), 2.2f, color, filled: true);
                gui.OverlayCircle(c + new Vector2(6, 2), 2.2f, color, filled: true);
                break;
            case Kind.Listener: // an ear
                gui.OverlayCircle(c, 6f, color, filled: false, thickness: 1.8f);
                gui.OverlayCircle(c + new Vector2(0, 0.5f), 2.5f, color, filled: false, thickness: 1.5f);
                break;
            case Kind.Laser: // a beam, and the dot it makes
                gui.OverlayRect(c + new Vector2(-8, -2.5f), c + new Vector2(-2.5f, 2.5f), color, 1f);
                gui.OverlayLine(c + new Vector2(-2, 0), c + new Vector2(4.5f, 0), color, 1.4f);
                gui.OverlayCircle(c + new Vector2(6, 0), 2.4f, color, filled: true);
                break;
            case Kind.Mesh:
                gui.OverlayCircle(c, 5.5f, color, filled: false, thickness: 1.8f);
                gui.OverlayCircle(c, 2.5f, color, filled: true);
                for (var i = 0; i < 4; i++)
                {
                    var d = new Vector2(MathF.Cos(i * MathF.PI / 2 + MathF.PI / 4), MathF.Sin(i * MathF.PI / 2 + MathF.PI / 4));
                    gui.OverlayLine(c + d * 7, c + d * 9, color, 1.4f);
                }
                break;
        }
    }
}
