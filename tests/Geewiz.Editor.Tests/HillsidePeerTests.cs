using System.Net;
using System.Net.Sockets;

namespace Geewiz.Editor.Tests;

public class HillsidePeerTests
{
    static int Step(int state, int tick, ReadOnlySpan<uint> input, int mask)
    {
        foreach (uint x in input) state = unchecked(state * 7 + (int)x);
        return unchecked(state + mask);
    }

    internal static string ScriptPath => Path.GetFullPath("../../../../../samples/HillsideMultiplayer/HillsideWalk.cs", AppContext.BaseDirectory);

    [Fact]
    public void TwoScriptInstancesWalkAndObserveEachOther()
    {
        var compiler = new Geewiz.Scripting.ScriptCompiler([typeof(Scene).Assembly.Location,typeof(Geewiz.Core.Log).Assembly.Location],Geewiz.Scripting.ScriptKind.Game);
        var result = compiler.Compile("Hikers", [ScriptPath]);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        var type = System.Reflection.Assembly.Load(result.Image!).GetType("HillsideWalk")!;
        string room = Guid.NewGuid().ToString();
        Entity Start()
        {
            var scene = new Scene();
            scene.Create("Land").Add(new Terrain());
            scene.Create("Peer status").Add(new UIText());
            var cam = scene.Create("Trail");
            var script = (Script)Activator.CreateInstance(type)!;
            type.GetField("localOnly")!.SetValue(script,true);
            type.GetField("players")!.SetValue(script,3);
            type.GetField("room")!.SetValue(script,room);
            cam.Add(script);
            ScriptRunner.Send(cam,"Start");
            return cam;
        }
        var a = Start();
        var b = Start();
        Entity? c = null;
        try
        {
            Time.Reset();
            Input.Reset();
            void Pump(Entity camera,params Key[] keys)
            {
                Input.Update(keys,default,false,false,false);
                ScriptRunner.Send(camera,"Update");
            }
            System.Numerics.Vector3 Ball(Entity camera) => camera.Scene!.All().Single(e=>e.Name=="Trail ball").Transform.Position;
            for(int frame=0; frame<90; frame++)
            {
                Time.Advance(1f/30);
                if (frame>=65 && frame<77) Pump(a,Key.W);
                else if (frame==77) Pump(a,Key.E,Key.Space);
                else Pump(a);
                Pump(b);
            }
            Assert.True(Ball(a).Y>1);
            Assert.Contains(a.Scene!.All(),e=>e.Name.StartsWith("Hiker ") && e.Transform.Position.Y>.5f);
            c=Start();
            for(int frame=0;frame<200;frame++)
            {
                Time.Advance(1f/30);
                if(frame>=40 && frame<145) { Pump(a,Key.W); Pump(b,Key.S); }
                else { Pump(a); Pump(b); }
                Pump(c);
            }
            Assert.True(Ball(a).Z>3);
            Assert.True(System.Numerics.Vector3.Distance(Ball(a),Ball(c))<.01f);
            Assert.True(System.Numerics.Vector3.Distance(Ball(a),Ball(b))<.01f);
            var positions = new List<System.Numerics.Vector3>();
            foreach (var name in new[]{"Hiker 1","Hiker 2","Hiker 3"})
            {
                var pos = a.Scene!.All().Single(e=>e.Name==name).Transform.Position;
                var other = b.Scene!.All().Single(e=>e.Name==name).Transform.Position;
                Assert.True(System.Numerics.Vector3.Distance(pos,other)<.01f);
                var late = c.Scene!.All().Single(e=>e.Name==name);
                Assert.True(late.Active);
                Assert.NotNull(late.Get<Animator>());
                Assert.True(System.Numerics.Vector3.Distance(pos,late.Transform.Position)<.01f);
                positions.Add(pos);
            }
            Assert.Contains(positions,p=>p.Z>6);
            Assert.Contains(positions,p=>p.Z< -6);
        }
        finally
        {
            ScriptRunner.Send(a,"OnDestroy");
            ScriptRunner.Send(b,"OnDestroy");
            if(c!=null) ScriptRunner.Send(c,"OnDestroy");
            Input.Reset();
            Time.Reset();
        }
    }

    [Fact]
    public void WalkingIntoSomeoneMovesThem_WhicheverSlotTheyHave()
    {
        var compiler = new Geewiz.Scripting.ScriptCompiler([typeof(Scene).Assembly.Location,typeof(Geewiz.Core.Log).Assembly.Location],Geewiz.Scripting.ScriptKind.Game);
        var type = System.Reflection.Assembly.Load(compiler.Compile("Pushing", [ScriptPath]).Image!).GetType("HillsideWalk")!;
        string room = Guid.NewGuid().ToString();
        Entity Start()
        {
            var scene = new Scene();
            scene.Create("Land").Add(new Terrain());
            scene.Create("Peer status").Add(new UIText());
            var cam = scene.Create("Trail");
            var script = (Script)Activator.CreateInstance(type)!;
            type.GetField("localOnly")!.SetValue(script,true);
            type.GetField("players")!.SetValue(script,2);
            type.GetField("room")!.SetValue(script,room);
            cam.Add(script);
            ScriptRunner.Send(cam,"Start");
            return cam;
        }
        var a = Start();
        var b = Start();
        try
        {
            Time.Reset();
            Input.Reset();
            void Play(int frames, Key? first, Key? second)
            {
                for (int i=0;i<frames;i++)
                {
                    Time.Advance(1f/30);
                    Input.Update(first is { } k ? [k] : [],default,false,false,false);
                    ScriptRunner.Send(a,"Update");
                    Input.Update(second is { } l ? [l] : [],default,false,false,false);
                    ScriptRunner.Send(b,"Update");
                }
            }
            // The status line starts with who this player is: "LAN    You 2 …"
            int SlotOf(Entity camera) => camera.Scene!.All().Single(e=>e.Name=="Peer status").Get<UIText>()!.Text.Contains("You 1") ? 0 : 1;
            float[] Places() => [.. new[]{"Hiker 1","Hiker 2"}.Select(n=>a.Scene!.All().Single(e=>e.Name==n).Transform.Position.X)];
            Play(60,null,null);
            var before = Places();
            Assert.Equal(1.3f,MathF.Abs(before[0]-before[1]),2);
            // They stand side by side. The first walks towards the second (D goes to the left, seen from here), then the second pushes back.
            int slot = SlotOf(a), other = 1-slot;
            var (there,back) = before[slot]>before[other] ? (Key.D,Key.A) : (Key.A,Key.D);
            float way = MathF.Sign(before[other]-before[slot]);
            Play(30,there,null); Play(30,null,null);
            var after = Places();
            Assert.True((after[other]-before[other])*way>.5f,$"{string.Join(" ",before)} to {string.Join(" ",after)}");
            Assert.True(MathF.Abs(after[0]-after[1])>.6f);
            Play(30,null,back); Play(30,null,null);
            var last = Places();
            Assert.True((last[slot]-after[slot])*way< -.5f,$"{string.Join(" ",after)} to {string.Join(" ",last)}");
        }
        finally
        {
            ScriptRunner.Send(a,"OnDestroy");
            ScriptRunner.Send(b,"OnDestroy");
            Input.Reset();
            Time.Reset();
        }
    }

    [Fact]
    public void MulticastFindsTheSameRosterAndStartsRealSockets()
    {
        string room = Guid.NewGuid().ToString();
        using var a = new PeerLobby(room, 2, localOnly:true);
        using var b = new PeerLobby(room, 2, localOnly:true);
        using var other = new PeerLobby(room+"x", 2, localOnly:true);
        for (int i=0; i<20; i++) { a.Advance(.25); b.Advance(.25); other.Advance(.25); }
        Assert.Null(other.Players);
        Assert.NotNull(a.Players);
        Assert.NotNull(b.Players);
        Assert.Equal(a.Match, b.Match);
        Assert.NotEqual(a.Slot, b.Slot);
        using var x = new PeerSession<int>(a.Match,a.Slot,a.Players,0,Step);
        using var y = new PeerSession<int>(b.Match,b.Slot,b.Players,0,Step);
        for (int i=0; i<10; i++) { x.Advance(.05,1); y.Advance(.05,2); }
        Assert.True(x.ConfirmedTick > 0 && y.ConfirmedTick > 0);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public void CrashUnderLossAndJitter(int count)
    {
        var sockets = Enumerable.Range(0,count).Select(_=>new UdpClient(new IPEndPoint(IPAddress.Loopback,0))).ToArray();
        var players = sockets.Select(s=>(IPEndPoint)s.Client.LocalEndPoint!).ToArray();
        foreach(var s in sockets) s.Dispose();
        var id = Guid.NewGuid();
        PeerSession<int> Start(int i) => new(id,i,players,0,Step,30)
            { RecoverySeconds = 1, Conditions = new(60,50,15,231+i) };
        using var a = Start(0);
        using var b = Start(1);
        using var c = count == 3 ? Start(2) : null;
        for(int i=0;i<200;i++)
        {
            a.Advance(1d/30,1);
            b.Advance(1d/30,2);
            c?.Advance(1d/30,3);
        }
        Assert.True(a.ConfirmedTick > 140);
        Assert.True(b.DroppedPackets > 0);
        int end = a.Tick;
        a.Dispose();
        for(int i=0;i<500;i++)
        {
            b.Advance(b.Tick<400 ? 1d/30 : 0,2);
            c?.Advance(c.Tick<400 ? 1d/30 : 0,3);
        }
        if(c == null)
        {
            Assert.True(b.Stalled);
            Assert.Equal(-1,b.RecoveredSlot);
            return;
        }
        Assert.Equal(0,b.RecoveredSlot);
        Assert.Equal(0,c.RecoveredSlot);
        Assert.Equal(400,b.Tick);
        Assert.Equal(400,c.Tick);
        b.Leave();
        c.Leave();
        for (int i=0;i<60;i++) { b.Advance(.05,0); c.Advance(.05,0); }
        Assert.Equal(400,b.ConfirmedTick);
        Assert.Equal(400,c.ConfirmedTick);
        Assert.Equal(b.State,c.State);
        Assert.True(b.ConfirmedTick > end+160);
    }
}
