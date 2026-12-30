using System.Numerics;

namespace Geewiz.Editor.Builtins;

/// <summary>The Inspectors of sprites, sprite sheets and tilemaps, and the menu items that make flat things.</summary>
public static class FlatInspectors
{
    static readonly Vector4 Lines = new(1, 1, 1, .16f), Chosen = new(1, .62f, .15f, 1), Behind = new(.12f, .12f, .14f, 1), Mark = new(1, .4f, .35f, .9f);

    static void Members<T>(Gui gui, IEditorContext editor, T component, MemberEditor members, params string[] except) where T : Component
    {
        foreach (var member in ReflectionInspector.Members(typeof(T))) if (member.Name is not (nameof(Component.Entity) or nameof(Component.Enabled)) && !except.Contains(member.Name)) members.Draw(gui, editor, component, member);
    }

    /// <summary>Flat things are drawn by a Mesh Renderer with the Sprite shader: says what's missing, with a button that puts it right.</summary>
    static void Drawn(Gui gui, IEditorContext editor, Entity entity)
    {
        if (entity.Get<MeshRenderer>() is not null) return;
        gui.Callout("Nothing draws it: it needs a Mesh Renderer beside it with the Sprite shader.", TextTone.Warning);
        if (gui.Button("Add Mesh Renderer##flat")) editor.Scenes.AddComponent(entity, Look());
    }

    static MeshRenderer Look() => new() { Shader = "Sprite", CastShadows = false };

    // ---------------------------------------------------------------- a sheet's picture

    [ThreadStatic] static string? _dragging;
    [ThreadStatic] static int _dragFrom;

    /// <summary>
    /// A sheet with its pictures marked off. Returns the ones chosen by a click or a drag across them, once the button is let go: the first one's column and row, and how many across
    /// and down.
    /// </summary>
    static (int Column, int Row, int Across, int Down)? Picture(Gui gui, string id, SpriteSheet sheet, Func<int, Vector4?> marked)
    {
        if (sheet.Picture is not { } picture) return null;
        var width = MathF.Max(gui.AvailableSize.X, 60);
        var height = Math.Clamp(width * picture.Height / picture.Width, 24, 360);
        var size = gui.Canvas(id, height);
        var scale = MathF.Min(size.X / picture.Width, size.Y / picture.Height);
        var corner = (size - new Vector2(picture.Width, picture.Height) * scale) / 2;
        gui.OverlayRect(corner, corner + new Vector2(picture.Width, picture.Height) * scale, Behind);
        gui.OverlayTexture(picture, corner, corner + new Vector2(picture.Width, picture.Height) * scale);
        var (columns, rows) = (sheet.Columns, sheet.Rows);
        if (columns * rows <= 4096)
            for (var i = 0; i < columns * rows; i++)
            {
                var (min, max) = sheet.PixelsOf(i);
                gui.OverlayRect(corner + min * scale, corner + max * scale, Lines, thickness: 1);
                if (marked(i) is { } colour) gui.OverlayRect(corner + min * scale, corner + max * scale, colour, thickness: 2);
            }
        var input = gui.CanvasInteraction;
        var at = (input.MousePosition - corner) / scale;
        var column = Math.Clamp((int)((at.X - sheet.Margin) / (sheet.CellWidth + sheet.Spacing)), 0, columns - 1);
        var row = Math.Clamp((int)((at.Y - sheet.Margin) / (sheet.CellHeight + sheet.Spacing)), 0, rows - 1);
        if (input.LeftPressed) (_dragging, _dragFrom) = (id, row * columns + column);
        if (_dragging != id) return null;
        var (fromColumn, fromRow) = (_dragFrom % columns, _dragFrom / columns);
        var (c0, r0, c1, r1) = (Math.Min(column, fromColumn), Math.Min(row, fromRow), Math.Max(column, fromColumn), Math.Max(row, fromRow));
        gui.OverlayRect(corner + sheet.PixelsOf(r0 * columns + c0).Min * scale, corner + sheet.PixelsOf(r1 * columns + c1).Max * scale, Chosen, thickness: 2);
        if (input.LeftDown) return null;
        _dragging = null;
        return (c0, r0, c1 - c0 + 1, r1 - r0 + 1);
    }

    [ThreadStatic] static string? _animation;
    [ThreadStatic] static long _playedFrom;

    /// <summary>Under a sheet's fields when its file is selected: its picture, to see how it is cut up and to choose what an animation shows.</summary>
    public static void DrawSheet(Gui gui, SpriteSheet sheet)
    {
        gui.Space();
        foreach (var problem in sheet.Problems()) gui.Callout(problem, TextTone.Warning);
        if (sheet.Picture is null) return;
        gui.Text($"{sheet.Columns} × {sheet.Rows} pictures of {sheet.CellSize.X:0.##} × {sheet.CellSize.Y:0.##} m", TextTone.Muted);

        var names = sheet.Animations.Select(a => a.Name).Prepend("None").ToList();
        var chosen = Math.Max(0, sheet.Animations.FindIndex(a => a.Name == _animation) + 1);
        if (gui.Dropdown("Animation", ref chosen, names)) (_animation, _playedFrom) = (chosen == 0 ? null : names[chosen], Environment.TickCount64);
        var animation = chosen == 0 ? null : sheet.Animations[chosen - 1];
        if (gui.Button("New Animation##sheet"))
        {
            var n = 1;
            while (sheet.Animation($"Animation {n}") is not null) n++;
            sheet.Animations.Add(new() { Name = _animation = $"Animation {n}" });
        }
        if (animation is not null)
        {
            gui.SameLine();
            if (gui.Button("Clear Frames##sheet")) animation.Frames.Clear();
        }

        var picked = Picture(gui, "##sheet", sheet, i => animation is not null ? animation.Frames.Contains(i) ? Chosen : null : sheet.OpenTiles.Contains(i) ? Mark : null);
        if (picked is { } p)
            for (var row = p.Row; row < p.Row + p.Down; row++)
                for (var column = p.Column; column < p.Column + p.Across; column++)
                {
                    var frame = row * sheet.Columns + column;
                    if (animation is not null) animation.Frames.Add(frame);
                    else if (!sheet.OpenTiles.Remove(frame)) sheet.OpenTiles.Add(frame);
                }
        gui.Paragraph(animation is not null ? "Click pictures, or drag across several, to add them to the animation in that order."
            : "Click a tile to let things pass through it on a solid tilemap (marked red). Choose an animation to put frames in it.", TextTone.Muted);

        if (animation is not { Frames.Count: > 0 }) return;
        // It plays, as large as fits.
        var size = gui.Canvas("##playing", 96);
        var now = animation.Frames[animation.StepAt((Environment.TickCount64 - _playedFrom) / 1000f % (animation.Loops ? 1e9f : animation.Seconds + .6f))];
        var (min, max) = sheet.PixelsOf(Math.Clamp(now, 0, sheet.Frames - 1));
        var zoom = MathF.Min(size.X / sheet.CellWidth, size.Y / sheet.CellHeight);
        Piece(gui, sheet.Picture!, min, max, (size - new Vector2(sheet.CellWidth, sheet.CellHeight) * zoom) / 2, zoom);
        gui.Text($"{animation.Frames.Count} frames · {animation.Seconds:0.##} s", TextTone.Muted);
    }

    /// <summary>One part of a picture, to scale.</summary>
    static void Piece(Gui gui, Texture picture, Vector2 min, Vector2 max, Vector2 at, float zoom)
    {
        var size = new Vector2(picture.Width, picture.Height);
        UIVertex Corner(float x, float y) => new(at + new Vector2(x, y) * (max - min) * zoom, (min + (max - min) * new Vector2(x, y)) / size, Vector4.One);
        gui.OverlayShape([Corner(0, 0), Corner(1, 0), Corner(1, 1), Corner(0, 0), Corner(1, 1), Corner(0, 1)], picture);
    }

    // ---------------------------------------------------------------- sprites and maps

    [ComponentInspector(typeof(Sprite))]
    public static void Draw(Gui gui, IEditorContext editor, Sprite sprite, MemberEditor members)
    {
        Drawn(gui, editor, sprite.Entity!);
        Members(gui, editor, sprite, members);
        if (sprite.Sheet is not { } sheet) return;
        if (sprite.Animation.Length > 0 && sheet.Animation(sprite.Animation) is null)
            gui.Callout($"{sheet.Name} has no animation called {sprite.Animation}. {(sheet.Animations.Count == 0 ? "It has none yet." : "It has " + string.Join(", ", sheet.Animations.Select(a => a.Name)) + ".")}", TextTone.Warning);
        if (editor.PlayMode.State != PlayState.Editing) { gui.Text(sprite.Playing is { } playing ? $"Playing {playing}" : "Not playing", TextTone.Muted); return; }
        if (Picture(gui, "##frames", sheet, i => i == sprite.Frame ? Chosen : null) is { } picked) Set(editor, "Choose Picture", sprite, picked.Row * sheet.Columns + picked.Column);
    }

    static void Set(IEditorContext editor, string name, Sprite sprite, int frame)
    {
        var was = sprite.Frame;
        if (was == frame) return;
        editor.Undo.Execute(name, () => { sprite.Frame = frame; editor.Scenes.MarkDirty(); }, () => { sprite.Frame = was; editor.Scenes.MarkDirty(); });
    }

    static readonly string[] Tools = [.. Enum.GetNames<TileTool>()];

    [ComponentInspector(typeof(Tilemap))]
    public static void Draw(Gui gui, IEditorContext editor, Tilemap map, MemberEditor members)
    {
        Drawn(gui, editor, map.Entity!);
        Members(gui, editor, map, members);
        if (map.Sheet is not { } sheet) { gui.Callout("Choose the Sheet its tiles come from: Project panel > New Data Asset > Sprite Sheet makes one from an image.", TextTone.Warning); return; }
        foreach (var problem in sheet.Problems()) gui.Callout(problem, TextTone.Warning);
        gui.Text($"{map.Count:N0} tiles{(map.Solid != TileSolid.No ? $" · solid as {map.SolidBoxes().Count:N0} boxes" : "")}{(TilemapTools.Hovered is { } over ? $" · mouse over {over.X}, {over.Y}" : "")}", TextTone.Muted);
        if (editor.PlayMode.State != PlayState.Editing) return;

        var tool = (int)TilemapTools.Tool;
        if (gui.Segmented("Paint", ref tool, Tools))
        {
            // The first time, with something that joins up by itself, if the sheet has it.
            if (!TilemapTools.HasChosen && sheet.AutoTiles.Count > 0) TilemapTools.AutoTile = 0;
            TilemapTools.Tool = (TileTool)tool;
        }
        gui.Tooltip("Paint: drag over cells · Erase: drag to clear them · Box: drag a rectangle to fill it · Fill: click to fill what is alike and touches · Pick: click a tile to paint with it. Shift+drag moves the view");
        if (TilemapTools.Tool == TileTool.Off) return;

        for (var i = 0; i < sheet.AutoTiles.Count; i++)
        {
            if (i > 0) gui.SameLine();
            if (gui.Button($"{(TilemapTools.AutoTile == i ? "● " : "")}{sheet.AutoTiles[i].Name}##auto{i}")) TilemapTools.AutoTile = i;
            gui.Tooltip("Joins up by itself with others of its kind");
        }
        var brush = TilemapTools.Brush;
        if (Picture(gui, "##tiles", sheet, i => TilemapTools.AutoTile < 0 && brush.Tiles.Contains(i) ? Chosen : null) is { } p)
        {
            var tiles = new int[p.Across * p.Down];
            for (var y = 0; y < p.Down; y++) for (var x = 0; x < p.Across; x++) tiles[y * p.Across + x] = (p.Row + p.Down - 1 - y) * sheet.Columns + p.Column + x;
            TilemapTools.Brush = new(p.Across, p.Down, tiles);
            if (TilemapTools.Tool is TileTool.Erase or TileTool.Pick) TilemapTools.Tool = TileTool.Paint;
        }
        void Flip(string label, int flag)
        {
            var on = (TilemapTools.Flips & flag) != 0;
            if (gui.Toggle(label, ref on)) TilemapTools.Flips ^= flag;
        }
        Flip("Mirrored##tile", Tilemap.FlippedX);
        Flip("Upside down##tile", Tilemap.FlippedY);
        Flip("On its side##tile", Tilemap.Turned);
        if (map.Count > 0 && gui.Button("Clear All##tiles")) { var before = map.Rows; map.ClearAll(); TilemapTools.Record(editor, map, before, "Clear Tiles"); }
        gui.Paragraph("Drag across several tiles to paint them together. The Scene view's 2D button looks at the level straight on.", TextTone.Muted);
    }

    // ---------------------------------------------------------------- making them

    [MenuItem("GameObject/2D/Sprite", Order = 130)] static void SpriteItem(IEditorContext editor) => CreateSprite(editor);
    [MenuItem("GameObject/2D/Tilemap", Order = 131)] static void MapItem(IEditorContext editor) => CreateTilemap(editor);
    [MenuItem("GameObject/2D/Platformer Player", Order = 132)] static void PlatformerItem(IEditorContext editor) => CreatePlatformer(editor);
    [MenuItem("GameObject/2D/Top-Down Player", Order = 133)] static void TopDownItem(IEditorContext editor) => CreateTopDown(editor);
    [MenuItem("GameObject/2D/Crate", Order = 134)] static void CrateItem(IEditorContext editor) => CreateCrate(editor);
    [MenuItem("GameObject/2D/2D Camera", Order = 135)] static void CameraItem(IEditorContext editor) => CreateCamera(editor);

    static void Level(Entity e, float up = 0) => e.Transform.Position = new(MathF.Round(e.Transform.Position.X), MathF.Round(e.Transform.Position.Y) + up, 0);

    public static Entity CreateSprite(IEditorContext editor) => SceneCommands.Create(editor, "Sprite", e => { Level(e); e.Add(new Sprite()); e.Add(Look()); });

    public static Entity CreateTilemap(IEditorContext editor)
    {
        var map = SceneCommands.Create(editor, "Tilemap", e =>
        {
            e.Transform.Position = Vector3.Zero;
            e.Add(new Tilemap { Sheet = DataAssets.All<SpriteSheet>().FirstOrDefault(s => s.AutoTiles.Count > 0) ?? DataAssets.All<SpriteSheet>().FirstOrDefault() });
            e.Add(Look());
        });
        TilemapTools.Tool = TileTool.Paint;
        return map;
    }

    /// <summary>A coloured block that runs and jumps, to give a picture to.</summary>
    public static Entity CreatePlatformer(IEditorContext editor) => SceneCommands.Create(editor, "Player", e =>
    {
        Level(e, 1);
        e.Tags.Add("Player");
        e.Add(new Sprite { Color = new(.35f, .7f, 1, 1), Fill = SpriteFill.Stretched, Size = new(.7f, 1.4f), Order = 10 });
        e.Add(Look());
        e.Add(new CharacterController { Height = 1.4f, Radius = .34f, StepHeight = .05f });
        e.Add(new PlatformerMovement());
    });

    public static Entity CreateTopDown(IEditorContext editor) => SceneCommands.Create(editor, "Player", e =>
    {
        Level(e);
        e.Tags.Add("Player");
        e.Add(new Sprite { Color = new(.35f, .7f, 1, 1), Fill = SpriteFill.Stretched, Size = new(.7f, .9f), Order = 10 });
        e.Add(Look());
        e.Add(Collider.Sphere(.35f));
        e.Add(new Rigidbody { IsKinematic = true, UseGravity = false, Flat = true });
        e.Add(new TopDownMovement());
    });

    /// <summary>Something loose that stays flat.</summary>
    public static Entity CreateCrate(IEditorContext editor) => SceneCommands.Create(editor, "Crate", e =>
    {
        Level(e, 1);
        e.Add(new Sprite { Color = new(.8f, .6f, .35f, 1), Order = 5 });
        e.Add(Look());
        e.Add(Collider.Box());
        e.Add(new Rigidbody { Mass = 20, Flat = true });
    });

    /// <summary>A camera without perspective that follows the scene's flat character, if it has one, and shows instead of the others.</summary>
    public static Entity CreateCamera(IEditorContext editor)
    {
        var scene = editor.Scenes.Active;
        var follow = scene.All().FirstOrDefault(e => e.Get<PlatformerMovement>() is not null || e.Get<TopDownMovement>() is not null);
        var level = scene.All().FirstOrDefault(e => e.Get<Tilemap>() is { Solid: TileSolid.Yes });
        var priority = scene.Active<Camera>().Select(c => c.Priority + 1).DefaultIfEmpty(0).Max();
        return SceneCommands.Create(editor, "2D Camera", e =>
        {
            e.Transform.Position = new(follow?.Transform.WorldPosition().X ?? 0, follow?.Transform.WorldPosition().Y ?? 0, 10);
            e.Add(new Camera { Orthographic = true, OrthographicSize = 6, Clear = CameraClear.Color, Background = new(.42f, .66f, .87f, 1), Priority = priority });
            e.Add(new CameraFollow2D { TargetId = follow?.Id, KeepInsideId = level?.Id });
        });
    }
}
