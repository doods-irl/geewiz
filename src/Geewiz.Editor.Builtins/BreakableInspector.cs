using System.Numerics;

namespace Geewiz.Editor.Builtins;

/// <summary>The Inspectors of <see cref="Breakable"/> and <see cref="Explosive"/>, the cracks drawn in the Scene view, and ready-made things that break.</summary>
public static class BreakableInspector
{
    static readonly Dictionary<string, InspectorMember> Members = ReflectionInspector.Members(typeof(Breakable)).ToDictionary(m => m.Name);
    static readonly Dictionary<string, InspectorMember> ChargeMembers = ReflectionInspector.Members(typeof(Explosive)).ToDictionary(m => m.Name);
    static readonly BreakMaterial[] Materials = Enum.GetValues<BreakMaterial>();

    /// <summary>How far apart the Scene view draws the pieces of the selected object (0: where they are).</summary>
    internal static float Apart;
    internal static bool ShowCracks = true;

    [ComponentInspector(typeof(Breakable))]
    public static void Draw(Gui gui, IEditorContext editor, Breakable thing, MemberEditor members)
    {
        void Field(string name, string? tip = null, string? label = null, float? min = null, float? max = null)
        {
            members.Draw(gui, editor, thing, Members[name], label, min, max);
            if (tip is not null) gui.Tooltip(tip);
        }

        var made = 0;
        if (gui.Dropdown("##breakmaterial", ref made, ["Make It Like…", .. Materials.Select(m => m.ToString())]) && made > 0) MakeIt(editor, thing, Materials[made - 1]);
        gui.Tooltip("Sets everything below for a kind of stuff");

        if (editor.PlayMode.IsPlaying)
        {
            gui.Text(thing.IsBroken ? "Broken." : $"{thing.Left:P0} of its strength is left.", TextTone.Muted);
            if (!thing.IsBroken && gui.Button("Break Now##breakable")) thing.Break();
        }
        else if (thing.Entity is { } entity)
        {
            if (thing.TriangleCount == 0) gui.Callout("There is nothing to break: this object and its children draw no meshes. (Animated characters and cloth can't be broken.)", TextTone.Warning);
            else
            {
                gui.Text(thing.Outcome() is { } outcome ? outcome.Count < 2 ? "Comes out in one piece: ask for more." : $"Breaks into {outcome.Count} pieces, {Weight(outcome.Kilograms)} together." : "Working out the pieces…", TextTone.Muted);
                if (thing.TriangleCount > 20000) gui.Callout($"{thing.TriangleCount:N0} triangles take a while to cut. A simpler model breaks just as well.", TextTone.Warning);
                gui.Toggle("Show Cracks##breakable", ref ShowCracks);
                gui.Tooltip("Draws the edges of the pieces in the Scene view while this object is selected");
                if (ShowCracks) { gui.Slider("Pull Apart##breakable", ref Apart, 0, 1); gui.Tooltip("Only for looking: draws the pieces moved away from each other"); }
            }
            if (!entity.Components.OfType<Collider>().Any() && !entity.Children.Any(c => c.Get<Collider>() is not null))
                gui.Callout("Nothing can hit it without a Collider. Scripts and explosions of its own still break it.", TextTone.Warning);
        }

        if (gui.Section("Pieces"))
        {
            Field(nameof(Breakable.Pattern), "Chunks: lumps. Splinters: long pieces along its length. Bricks: rows of bricks. Shards: a star of cracks round where it was hit");
            Field(nameof(Breakable.Pieces), thing.Pattern == BreakPattern.Bricks ? "Never more bricks than this: a big wall gets bigger ones" : "About how many", thing.Pattern == BreakPattern.Bricks ? "Most Bricks" : null, 2, 200);
            if (thing.Pattern == BreakPattern.Bricks) Field(nameof(Breakable.BrickSize), "Length, height and depth of one brick, in metres");
            else Field(nameof(Breakable.Seed), "Another number, other cracks", "Variation");
            Field(nameof(Breakable.PiecesBreakAgain), "How many times over a big enough piece can break into smaller ones", min: 0, max: 2);
            Field(nameof(Breakable.PiecesStay), "Seconds before loose pieces shrink away (0: they stay)", min: 0, max: 600);
        }
        if (gui.Section("What Breaks It"))
        {
            Field(nameof(Breakable.Strength), "The damage it takes. A Bullet does its Damage, an Explosive its Damage less the further off it is; scripts call Breaking.Damage", min: 0.01f);
            Field(nameof(Breakable.BreaksOnImpact), "Breaks when it runs into something, or something runs into it");
            if (thing.BreaksOnImpact)
            {
                Field(nameof(Breakable.BreakingMomentum), "Kilograms times metres a second", "Impact It Takes", 0);
                gui.Text($"A 10 kg box breaks it at {MathF.Max(thing.BreakingMomentum / 10, 1) * 3.6f:0} km/h, a 100 kg ball at {MathF.Max(thing.BreakingMomentum / 100, 1) * 3.6f:0} km/h.", TextTone.Muted);
            }
        }
        if (gui.Section("How It Comes Apart"))
        {
            Field(nameof(Breakable.Style), "All At Once: a vase. Where It Is Hit: a wall, which keeps standing round the hole");
            if (thing.Style == BreakStyle.WhereItIsHit)
            {
                Field(nameof(Breakable.HoleSize), "How far from the blow pieces come loose, in metres. Harder blows reach further", min: 0.05f, max: 5);
                if (thing.Entity?.Get<Rigidbody>() is { Enabled: true, IsKinematic: false }) gui.Text("It moves (it has a Rigidbody), so nothing holds it up.", TextTone.Muted);
                else Field(nameof(Breakable.HeldBy), "What keeps the rest up. Pieces that nothing holds any more come down together");
            }
            Field(nameof(Breakable.FlyApart), "How fast pieces fly apart, in metres a second", min: 0, max: 20);
            if (thing.Entity?.Get<Rigidbody>() is { Enabled: true } body) gui.Text($"Its pieces share its Rigidbody's {Weight(body.Mass)}.", TextTone.Muted);
            else Field(nameof(Breakable.Density), "Kilograms for a cubic metre. Wood 550, brick 1,900, concrete 2,300, glass 2,500", "Density (kg/m³)", 1);
        }
        if (gui.Section("Look and Sound"))
        {
            Field(nameof(Breakable.OwnInside), "The broken faces look different from the outside");
            if (thing.OwnInside)
            {
                Field(nameof(Breakable.InsideColor));
                EffectInspectors.ImageSlot(gui, editor, "Inside Picture", thing.InsideTexture, "None: just the colour", v => thing.InsideTexture = v ?? "");
            }
            Field(nameof(Breakable.Dust), "A puff of dust where it breaks");
            if (thing.Dust) Field(nameof(Breakable.DustColor));
            SoundSlot(gui, editor, thing.Sound, v => thing.Sound = v, "##breaksound");
        }
    }

    static string Weight(float kilograms) => kilograms >= 1000 ? $"{kilograms / 1000:0.#} tonnes" : kilograms >= 10 ? $"{kilograms:0} kg" : $"{kilograms:0.##} kg";

    static void SoundSlot(Gui gui, IEditorContext editor, string sound, Action<string> set, string id)
    {
        void Put(string value) => editor.Undo.Execute(new UndoableAction("Change Sound", () => { set(value); editor.Scenes.MarkDirty(); }, () => { set(sound); editor.Scenes.MarkDirty(); }));
        var result = gui.Slot($"Sound{id}", sound.Length > 0 ? Path.GetFileName(sound) : null, AssetSlots.Clip(editor, sound.Length > 0 ? sound : null));
        if (result.Chosen is { } chosen) Put(chosen);
        if (result.Cleared) Put("");
        if (result.Reveal) AssetSlots.Reveal(editor, sound);
    }

    /// <summary>Every setting for a kind of stuff, as one undo step.</summary>
    static void MakeIt(IEditorContext editor, Breakable thing, BreakMaterial material)
    {
        var properties = typeof(Breakable).GetProperties().Where(p => p is { CanRead: true, CanWrite: true, SetMethod.IsPublic: true } && p.DeclaringType == typeof(Breakable)).ToList();
        var before = properties.Select(p => p.GetValue(thing)).ToList();
        editor.Undo.Execute(new UndoableAction($"Make It {material}", () => { thing.Use(material); editor.Scenes.MarkDirty(); }, () =>
        {
            for (var i = 0; i < properties.Count; i++) properties[i].SetValue(thing, before[i]);
            editor.Scenes.MarkDirty();
        }));
    }

    [ComponentInspector(typeof(Explosive))]
    public static void Draw(Gui gui, IEditorContext editor, Explosive charge, MemberEditor members)
    {
        void Field(string name, string? tip = null, string? label = null, float? min = null, float? max = null)
        {
            members.Draw(gui, editor, charge, ChargeMembers[name], label, min, max);
            if (tip is not null) gui.Tooltip(tip);
        }
        Field(nameof(Explosive.When), "What sets it off", "Goes Off When");
        if (charge.When == ExplodeWhen.Broken && charge.Entity?.Get<Breakable>() is null) gui.Callout("Nothing sets it off: add a Breakable to this object, or choose something else.", TextTone.Warning);
        if (charge.When == ExplodeWhen.Told) gui.Text("A script calls Explode(), or a graph uses the Explosive's Explode block.", TextTone.Muted);
        Field(nameof(Explosive.Fuse), "Seconds from being set off to the bang", min: 0, max: 60);
        Field(nameof(Explosive.Radius), "How far it reaches, in metres (the ring in the Scene view)", min: 0.1f, max: 60);
        Field(nameof(Explosive.Damage), "Right beside it; nothing at the edge", min: 0);
        Field(nameof(Explosive.Push), "The speed it gives ten kilograms right beside it, in metres a second", min: 0, max: 60);
        Field(nameof(Explosive.ShowFire));
        SoundSlot(gui, editor, charge.Sound, v => charge.Sound = v, "##blastsound");
        if (editor.PlayMode.IsPlaying && !charge.IsLit && gui.Button("Blow It Up##explosive")) charge.Explode();
    }

    // ---------------------------------------------------------------- things to add

    static Entity Make(IEditorContext editor, string name, Vector3 size, BreakMaterial material, Vector4 color, Action<Entity>? more = null, PrimitiveShape shape = PrimitiveShape.Cube) =>
        SceneCommands.Create(editor, name, e =>
        {
            e.Transform.Scale = shape == PrimitiveShape.Cylinder ? size with { Y = size.Y / 2 } : size;
            e.Transform.Position += new Vector3(0, size.Y / 2, 0);
            e.Add(new MeshRenderer { Shape = shape, Color = color });
            e.Add(shape == PrimitiveShape.Cylinder ? Collider.Cylinder() : Collider.Box());
            var thing = new Breakable();
            thing.Use(material);
            e.Add(thing);
            more?.Invoke(e);
        });

    [MenuItem("GameObject/Breakable/Brick Wall", Order = 215)]
    public static void Wall(IEditorContext editor) => Make(editor, "Brick Wall", new(4, 2.6f, 0.22f), BreakMaterial.Brick, new(0.62f, 0.33f, 0.25f, 1));
    [MenuItem("GameObject/Breakable/Window", Order = 216)]
    public static void Window(IEditorContext editor) => Make(editor, "Window", new(1.6f, 1.6f, 0.02f), BreakMaterial.Glass, new(0.7f, 0.85f, 0.9f, 0.35f), e => { var r = e.Get<MeshRenderer>()!; r.Shader = GlassShader; r.CastShadows = false; });
    [MenuItem("GameObject/Breakable/Pillar", Order = 217)]
    public static void Pillar(IEditorContext editor) => Make(editor, "Pillar", new(0.6f, 3, 0.6f), BreakMaterial.Concrete, new(0.68f, 0.67f, 0.64f, 1), shape: PrimitiveShape.Cylinder);
    [MenuItem("GameObject/Breakable/Wooden Crate", Order = 218)]
    public static void Crate(IEditorContext editor) => Make(editor, "Wooden Crate", new(0.9f), BreakMaterial.Wood, new(0.66f, 0.47f, 0.27f, 1), e => e.Add(new Rigidbody { Mass = 25 }));
    [MenuItem("GameObject/Breakable/Pot", Order = 219)]
    public static void Pot(IEditorContext editor) => Make(editor, "Pot", new(0.45f), BreakMaterial.Pottery, new(0.72f, 0.4f, 0.26f, 1), e => { e.Components.OfType<Collider>().Single().Shape = ColliderShape.Sphere; e.Add(new Rigidbody { Mass = 4 }); }, PrimitiveShape.Sphere);
    [MenuItem("GameObject/Breakable/Explosive Barrel", Order = 220)]
    public static void Barrel(IEditorContext editor) => Make(editor, "Explosive Barrel", new(0.6f, 0.95f, 0.6f), BreakMaterial.Wood, new(0.75f, 0.12f, 0.08f, 1), e =>
    {
        e.Add(new Rigidbody { Mass = 40 });
        e.Add(new Explosive());
        var thing = e.Get<Breakable>()!;
        (thing.Pattern, thing.InsideColor, thing.Strength, thing.BreakingMomentum) = (BreakPattern.Chunks, new(0.12f, 0.1f, 0.1f, 1), 20, 300);
    }, PrimitiveShape.Cylinder);

    /// <summary>The shader see-through panes are drawn with.</summary>
    internal const string GlassShader = "Transparent";
}
