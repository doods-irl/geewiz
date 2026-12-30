using System.Numerics;
using Geewiz.Editor.Builtins;

namespace Geewiz.Editor.Tests;

/// <summary>The 2D toolkit: sheets, sprites, tilemaps, the flat camera, and moving about in flat levels.</summary>
[Collection("Prefabs")]
public class FlatTests
{
    static SpriteSheet Sheet() => new()
    {
        CellWidth = 16, CellHeight = 16, PixelsPerMetre = 16,
        Animations = [new() { Name = "Run", Frames = [2, 3, 4], FramesPerSecond = 10, EventFrame = 1, Event = "step" }, new() { Name = "Hit", Frames = [5, 6], FramesPerSecond = 10, Loops = false }, new() { Name = "Idle", Frames = [0] }],
        AutoTiles = [new() { Name = "Ground", Tiles = [.. Enumerable.Range(100, 16)] }],
    };

    static (GameSession Game, Scene Scene) Play(params Entity[] roots)
    {
        var scene = new Scene();
        foreach (var root in roots) scene.Attach(root, null);
        return (new GameSession(scene), scene);
    }

    static Entity Map(Action<Tilemap> paint, TileSolid solid = TileSolid.Yes)
    {
        var entity = new Entity { Name = "Map" };
        entity.Add(new MeshRenderer { Shader = "Sprite" });
        var map = new Tilemap { Sheet = Sheet(), Solid = solid };
        paint(map);
        entity.Add(map);
        return entity;
    }

    static Entity Hero(Vector2 at, Action<PlatformerMovement>? set = null)
    {
        var hero = new Entity { Name = "Hero" };
        hero.Transform.Position = new(at, 0);
        hero.Add(new CharacterController { Height = 1.4f, Radius = .34f, StepHeight = .05f });
        var move = new PlatformerMovement { PlayerControlled = false };
        set?.Invoke(move);
        hero.Add(move);
        return hero;
    }

    static void Run(GameSession game, float seconds, Action? each = null) { for (var i = 0; i < seconds * 60; i++) { game.Tick(1 / 60f); each?.Invoke(); } }

    [Fact]
    public void A_sprite_plays_its_animations_and_goes_on_to_the_next()
    {
        var entity = new Entity();
        var sprite = new Sprite { Sheet = Sheet(), Animation = "Run" };
        entity.Add(sprite);
        var (game, _) = Play(entity);
        using (game)
        {
            var seen = new HashSet<int>();
            Run(game, .5f, () => seen.Add(sprite.Frame));
            Assert.Equal([2, 3, 4], seen.Order());
            Assert.True(sprite.Play("Hit", then: "Idle"));
            Assert.Equal(5, sprite.Frame);
            Run(game, .12f);
            Assert.Equal(6, sprite.Frame);
            Run(game, .15f);
            Assert.Equal("Idle", sprite.Playing);
            Assert.False(sprite.Play("Fly"));
        }
    }

    [Fact]
    public void A_sprites_mesh_is_as_big_as_its_picture_and_turns_over_about_its_pivot()
    {
        var entity = new Entity();
        var renderer = new MeshRenderer { Shader = "Sprite" };
        var sheet = Sheet();
        sheet.Pivot = new(0, 0);
        var sprite = new Sprite { Sheet = sheet, Color = new(1, 0, 0, 1) };
        entity.Add(renderer);
        entity.Add(sprite);
        Assert.Equal((0f, 1f), (renderer.Mesh().Bounds.Min.X, renderer.Mesh().Bounds.Max.X));
        Assert.Equal([1f, 0, 0, 1], renderer.Properties["Color"]);
        sprite.FlipX = true;
        Assert.Equal((-1f, 0f), (renderer.Mesh().Bounds.Min.X, renderer.Mesh().Bounds.Max.X));
        (sprite.FlipX, sprite.Fill, sprite.Size) = (false, SpriteFill.Tiled, new(2.5f, 1));
        Assert.Equal(12, renderer.Mesh().Positions.Count);
        (sprite.Fill, sprite.Edges) = (SpriteFill.Sliced, new(4, 4, 4, 4));
        Assert.Equal(36, renderer.Mesh().Positions.Count);
        Assert.Equal(2.5f, renderer.Mesh().Bounds.Max.X, 3);
    }

    [Fact]
    public void Tiles_are_kept_joined_up_and_made_solid_as_few_boxes()
    {
        var map = Map(m => { TilemapTools.AutoTile = 0; TilemapTools.Box(m, (0, 0), (9, 2)); m.Set(20, -3, 7 + Tilemap.FlippedX); }).Get<Tilemap>()!;
        TilemapTools.AutoTile = -1;
        Assert.Equal(115, map[5, 1]);                       // in the middle: neighbours all round
        Assert.Equal(100 + 2 + 4, map[0, 2]);               // the top left corner
        Assert.Equal(7, map[20, -3]);
        Assert.Equal(Tilemap.None, map[4, 5]);
        Assert.Equal(2, map.SolidBoxes().Count);
        map.Clear(5, 2);
        Assert.Equal(100 + 2 + 4 + 8, map[5, 1]);
        Assert.Equal(4, map.SolidBoxes().Count);
        Assert.Equal((0, -3, 21, 3), map.Extent);

        var again = new Tilemap { Sheet = map.Sheet, Rows = map.Rows };
        Assert.Equal(map.Cells.OrderBy(c => c.Key), again.Cells.OrderBy(c => c.Key));
        again.Sheet!.OpenTiles.Add(7);
        Assert.False(again.IsSolid(20, -3));
    }

    [Fact]
    public void Tilemaps_go_through_a_scene_file()
    {
        var scene = new Scene();
        scene.Attach(Map(m => { m.Set(0, 0, 3); m.SetAuto(-4, 2, 0); }), null);
        var read = SceneFile.Deserialize(SceneFile.Serialize(scene)).All().Single().Get<Tilemap>()!;
        Assert.Equal(3, read[0, 0]);
        Assert.Equal(0, read.AutoAt(-4, 2));
    }

    [Fact]
    public void Filling_stops_at_other_tiles()
    {
        var map = Map(m => { TilemapTools.Brush = new(1, 1, [1]); TilemapTools.Box(m, (0, 0), (6, 6)); TilemapTools.Brush = new(1, 1, [2]); TilemapTools.Box(m, (3, 0), (3, 6)); }).Get<Tilemap>()!;
        TilemapTools.Brush = new(1, 1, [9]);
        TilemapTools.Flood(map, (0, 0));
        Assert.Equal((9, 2, 1), (map[2, 6], map[3, 3], map[4, 0]));
        TilemapTools.Brush = TilemapTools.Stamp.First;
    }

    [Fact]
    public void It_runs_jumps_as_high_as_asked_and_stops_at_walls()
    {
        var hero = Hero(new(2, 2), m => { m.JumpHeight = 3; m.AirJumps = 0; });
        var move = hero.Get<PlatformerMovement>()!;
        var (game, _) = Play(Map(m => { for (var x = 0; x < 20; x++) m.Set(x, 0, 1); for (var y = 1; y < 8; y++) m.Set(19, y, 1); }), hero);
        using (game)
        {
            Run(game, .8f);
            Assert.True(move.IsGrounded);
            var floor = hero.Transform.Position.Y;
            Assert.Equal(1.7f, floor, 1);
            move.Jump();
            var top = 0f;
            Run(game, 1.2f, () => top = MathF.Max(top, hero.Transform.Position.Y - floor));
            Assert.InRange(top, 2.7f, 3.15f);
            move.Jump(held: false);
            top = 0;
            Run(game, 1.2f, () => top = MathF.Max(top, hero.Transform.Position.Y - floor));
            Assert.InRange(top, .5f, 2f);
            move.Go(1);
            Run(game, 4);
            Assert.InRange(hero.Transform.Position.X, 18.4f, 18.7f);
            Assert.Equal(0, hero.Transform.Position.Z);
        }
    }

    [Fact]
    public void It_slides_down_walls_and_jumps_off_them()
    {
        var hero = Hero(new(2, 9), m => { m.AirJumps = 0; m.WallSlideSpeed = 2; });
        var move = hero.Get<PlatformerMovement>()!;
        var (game, _) = Play(Map(m => { for (var y = 0; y < 20; y++) m.Set(3, y, 1); for (var x = -10; x < 3; x++) m.Set(x, 0, 1); }), hero);
        using (game)
        {
            move.Go(1);
            Run(game, .6f);
            Assert.Equal(1, move.OnWall);
            Assert.Equal(-2, move.Velocity.Y, 1);
            move.Jump();
            Run(game, .1f);
            Assert.True(move.Velocity.X < 0 && move.Velocity.Y > 0, $"{move.Velocity}");
        }
    }

    [Fact]
    public void It_jumps_up_through_platforms_lands_on_them_and_drops_off()
    {
        var hero = Hero(new(2.5f, 1.8f), m => m.JumpHeight = 4);
        var move = hero.Get<PlatformerMovement>()!;
        var platforms = Map(m => { for (var x = 0; x < 6; x++) m.Set(x, 3, 1); }, TileSolid.OneWay);
        var (game, _) = Play(Map(m => { for (var x = 0; x < 6; x++) m.Set(x, 0, 1); }), platforms, hero);
        using (game)
        {
            Run(game, .5f);
            move.Jump();
            Run(game, 1.5f);
            Assert.True(move.IsGrounded);
            Assert.Same(platforms, move.Platform);
            Assert.Equal(4.7f, hero.Transform.Position.Y, 2);
            move.Drop();
            Run(game, 1);
            Assert.Equal(1.7f, hero.Transform.Position.Y, 1);
        }
    }

    [Fact]
    public void A_lift_carries_it()
    {
        var hero = Hero(new(0, 3));
        var lift = new Entity { Name = "Lift" };
        lift.Transform.Position = new(0, 1, 0);
        lift.Add(Collider.Box(new(3, .4f, 1)));
        lift.Add(new OneWayPlatform());
        var (game, _) = Play(lift, hero);
        using (game)
        {
            Run(game, 1);
            Assert.Equal(1.9f, hero.Transform.Position.Y, 2);
            Run(game, 1, () => lift.Transform.Position += new Vector3(.02f, .03f, 0));
            Assert.Equal(lift.Transform.Position.Y + .9f, hero.Transform.Position.Y, 1);
            Assert.Equal(lift.Transform.Position.X, hero.Transform.Position.X, 1);
        }
    }

    [Fact]
    public void Seen_from_above_it_slides_along_walls()
    {
        var hero = new Entity { Name = "Hero" };
        hero.Transform.Position = new(1.5f, 1.5f, 0);
        var move = new TopDownMovement { PlayerControlled = false, Speed = 4 };
        hero.Add(move);
        var (game, _) = Play(Map(m => { for (var y = 0; y < 30; y++) m.Set(4, y, 1); }), hero);
        using (game)
        {
            move.Go(new(1, 1));
            Run(game, 3);
            Assert.InRange(hero.Transform.Position.X, 3.55f, 3.68f);
            Assert.InRange(hero.Transform.Position.Y, 8, 13);
        }
    }

    [Fact]
    public void Flat_bodies_stay_flat()
    {
        var crate = new Entity { Name = "Crate" };
        crate.Transform.Position = new(2, 4, 0);
        crate.Transform.Rotation = new(0, 0, 30);
        crate.Add(Collider.Box());
        var body = new Rigidbody { Flat = true };
        crate.Add(body);
        var (game, _) = Play(Map(m => { for (var x = -10; x < 20; x++) m.Set(x, 0, 1); }), crate);
        using (game)
        {
            game.Tick(1 / 60f);
            body.AddImpulse(new(1, 0, 3));
            body.AngularVelocity = new(2, 2, 0);
            Run(game, 2);
            Assert.Equal(0, crate.Transform.Position.Z, 3);
            Assert.Equal(1.5f, crate.Transform.Position.Y, 1);
            Assert.True(Vector3.TransformNormal(Vector3.UnitZ, crate.Transform.WorldMatrix()).Z > .999f);
        }
    }

    [Fact]
    public void The_flat_camera_shows_things_the_same_size_near_and_far()
    {
        var scene = new Scene();
        var eye = new Entity();
        eye.Transform.Position = new(3, 2, 10);
        var camera = new Camera { Orthographic = true, OrthographicSize = 5 };
        eye.Add(camera);
        scene.Attach(eye, null);
        var projection = camera.View() * camera.Projection(2);
        Vector2 At(Vector3 p) { var c = Vector4.Transform(new Vector4(p, 1), projection); return new(c.X / c.W, c.Y / c.W); }
        Assert.Equal(1, At(new(3, 7, 0)).Y, 3);
        Assert.Equal(1, At(new(13, 2, 0)).X, 3);
        Assert.Equal(1, At(new(3, 7, -20)).Y, 1);
        var ray = camera.ViewportPointToRay(new(1, 0));
        var hit = ray.At((0 - ray.Origin.Z) / ray.Direction.Z);
        var wide = Screen.Width / (float)Screen.Height * 5;
        Assert.Equal(3 + wide, hit.X, 2);
        Assert.Equal(7, hit.Y, 2);
    }

    [Fact]
    public void The_camera_follows_with_some_room_and_stops_at_the_levels_edge()
    {
        var hero = new Entity { Name = "Hero" };
        hero.Transform.Position = new(30, 5, 0);
        var level = Map(m => { for (var x = 0; x < 100; x++) { m.Set(x, 0, 1); m.Set(x, 29, 1); } });
        var eye = new Entity { Name = "Eye" };
        eye.Transform.Position = new(0, 0, 10);
        eye.Add(new Camera { Orthographic = true, OrthographicSize = 5 });
        var (game, _) = Play(hero, level, eye);
        eye.Add(new CameraFollow2D { Target = hero, KeepInside = level, Offset = default, Room = new(1, 1), LookAhead = 0 });
        using (game)
        {
            Run(game, .1f);
            Assert.Equal(new Vector3(30, 5, 10), eye.Transform.Position);
            hero.Transform.Position += new Vector3(.9f, 0, 0);
            Run(game, 1);
            Assert.Equal(30, eye.Transform.Position.X, 2);
            hero.Transform.Position = new(1, 1, 0);
            Run(game, 3);
            Assert.Equal(5 * Screen.Width / (float)Screen.Height, eye.Transform.Position.X, 1);
            Assert.Equal(5, eye.Transform.Position.Y, 1);
        }
    }

    [Fact]
    public void Everything_flat_can_be_made_from_the_menu()
    {
        var editor = new Host.EditorContext();
        foreach (var creator in SceneCommands.Creators.Where(c => c.Category == "2D")) creator.Create(editor);
        Assert.Contains(editor.Scenes.Active.All(), e => e.Get<Camera>() is { Orthographic: true });
    }
}
