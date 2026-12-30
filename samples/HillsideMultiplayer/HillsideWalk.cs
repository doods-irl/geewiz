using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using Geewiz;

public sealed class HillsideWalk : Script
{
    public int players = 3;
    public string room = "Hillside";
    public bool impaired, localOnly;
    public string model = "";

    // All simulation units are millimetres and ticks (30 Hz). No mutable physics engine
    // objects, frame timers or animation events are read by a replayed step.
    public struct Body
    {
        public int X, Y, Z, VX, VY, VZ, Grounded, Buttons, FacingX, FacingZ, Outfit;
        public Vector3 At => new(X*.001f,Y*.001f,Z*.001f);
    }

    public struct Party
    {
        public Body A, B, C, D, Ball;
        public Body At(int i) => i switch { 0 => A, 1 => B, 2 => C, _ => D };
    }

    public sealed class Course : IPeerWorld<Party>
    {
        readonly Terrain land;
        readonly int sx,sz;
        readonly Dictionary<(int,int),List<(int X,int Z,int Radius)>> obstacles = new();
        public Course(Terrain terrain, Vector3 spawn)
        {
            land=terrain;
            sx=(int)(spawn.X*1000);
            sz=(int)(spawn.Z*1000);
        }

        public void Block(Vector3 at,float radius)
        {
            if(Math.Abs(at.X)>104 || Math.Abs(at.Z)>104) return;
            int x=(int)(at.X*1000), z=(int)(at.Z*1000), r=(int)(radius*1000)+320;
            for(int i=(x-r)>>12;i<=(x+r)>>12;i++)
            for(int j=(z-r)>>12;j<=(z+r)>>12;j++)
            {
                if(!obstacles.TryGetValue((i,j),out var list)) obstacles[(i,j)]=list=new();
                list.Add((x,z,r));
            }
        }

        int Floor(int x,int z) => (int)MathF.Round(land.HeightAtLocal(x*.001f,z*.001f)*1000);
        public Party Initial => new() { Ball = new() { X=sx, Z=sz+2300,Y=Floor(sx,sz+2300) } };
        public byte[] Save(Party state) => MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref state,1)).ToArray();
        public bool TryLoad(ReadOnlySpan<byte> bytes,out Party state)
        {
            state=default;
            if(bytes.Length != 220 || !BitConverter.IsLittleEndian) return false;
            state=MemoryMarshal.Read<Party>(bytes);
            for(int i=0;i<5;i++)
            {
                var b=i==4 ? state.Ball : state.At(i);
                if(b.Outfit is < 0 or > 3 || b.X is < -97000 or > 97000 || b.Z is < -97000 or > 97000 ||
                   b.Y is < -1000000 or > 1000000 || b.VX is < -1000 or > 1000 ||
                   b.VZ is < -1000 or > 1000 || b.VY is < -2000 or > 2000) return false;
            }
            return true;
        }

        public Party Rebind(Party old,ReadOnlySpan<int> slots)
        {
            Party next = new() { Ball=old.Ball };
            Span<Body> people=MemoryMarshal.CreateSpan(ref next.A,4);
            int taken=0;
            foreach(int slot in slots) if(slot>=0) taken|=1<<old.At(slot).Outfit;
            for(int i=0;i<slots.Length;i++)
            {
                if(slots[i]>=0) { people[i]=old.At(slots[i]); continue; }
                int x=sx+(2*i-slots.Length+1)*650;
                int outfit=BitOperations.TrailingZeroCount((uint)~taken);
                taken|=1<<outfit;
                people[i]=new() { Outfit=outfit,X=x,Z=sz,Y=Floor(x,sz),Grounded=1,FacingZ=1 };
            }
            return next;
        }

        bool Blocked(int x,int z)
        {
            if(!obstacles.TryGetValue((x>>12,z>>12),out var list)) return false;
            foreach(var item in list)
            {
                long dx=x-item.X,dz=z-item.Z;
                if(dx*dx+dz*dz<(long)item.Radius*item.Radius) return true;
            }
            return false;
        }

        void Push(ref Body b,int x,int z)
        {
            x=Math.Clamp(b.X+x,-97000,97000);
            z=Math.Clamp(b.Z+z,-97000,97000);
            if(!Blocked(x,z)) (b.X,b.Z)=(x,z);
        }

        // Peers only exchange buttons, so everybody needs the same ground and the same trees.
        // Two copies of the project that differ get different marks, and don't meet.
        public uint Mark()
        {
            uint mark=2166136261;
            void Mix(int v) => mark=(mark^(uint)v)*16777619;
            Mix(sx); Mix(sz);
            for(int x=-96000;x<=96000;x+=3000)
                for(int z=-96000;z<=96000;z+=3000) Mix(Floor(x,z));
            foreach(var cell in obstacles.OrderBy(c=>c.Key))
                foreach(var o in cell.Value.OrderBy(o=>o)) { Mix(o.X); Mix(o.Z); Mix(o.Radius); }
            return mark;
        }

        static int Approach(int v,int target,int delta) => v+Math.Clamp(target-v,-delta,delta);

        void Integrate(ref Body b,bool ball)
        {
            int x=Math.Clamp(b.X+b.VX,-97000,97000), z=Math.Clamp(b.Z+b.VZ,-97000,97000);
            int step=ball?120:260;
            if(!Blocked(x,b.Z) && Floor(x,b.Z)<=b.Y+step) b.X=x;
            else b.VX=ball?-b.VX/2:0;
            if(!Blocked(b.X,z) && Floor(b.X,z)<=b.Y+step) b.Z=z;
            else b.VZ=ball?-b.VZ/2:0;
            int floor=Floor(b.X,b.Z);
            b.VY=Math.Max(-1100,b.VY-11);
            b.Y+=b.VY;
            if(b.Y<=floor || (!ball && b.Grounded==1 && b.Y-floor<180 && b.VY<=0))
            {
                b.Y=floor;
                b.VY=ball && b.VY< -40 ? -b.VY*3/5 : 0;
                b.Grounded=b.VY==0?1:0;
            }
            else b.Grounded=0;
        }

        public Party Step(Party p,int tick,ReadOnlySpan<uint> controls,int mask)
        {
            Span<Body> people=MemoryMarshal.CreateSpan(ref p.A,4);
            ref Body ball=ref p.Ball;
            for(int i=0;i<controls.Length;i++)
            {
                if((mask&(1<<i))==0) continue;
                ref Body b=ref people[i];
                uint bits=controls[i];
                int x=Math.Clamp((int)(bits&511)-256,-195,195);
                int z=Math.Clamp((int)((bits>>9)&511)-256,-195,195);
                if(bits==0) x=z=0;
                int buttons=(int)(bits>>18),pressed=buttons&~b.Buttons;
                b.Buttons=buttons;
                int accel=b.Grounded==1?32:8;
                b.VX=Approach(b.VX,x,accel);
                b.VZ=Approach(b.VZ,z,accel);
                if(x!=0 || z!=0) { b.FacingX=x; b.FacingZ=z; }
                if((pressed&1)!=0 && b.Grounded==1) b.VY=158;
                Integrate(ref b,false);
                for(int j=0;j<i;j++)
                {
                    if((mask&(1<<j))==0) continue;
                    ref Body other=ref people[j];
                    int dx=b.X-other.X,dz=b.Z-other.Z;
                    if(Math.Abs(dx)>620 || Math.Abs(dz)>620 || Math.Abs(b.Y-other.Y)>1600) continue;
                    int d=(int)Math.Sqrt(dx*dx+dz*dz);
                    if(d>=620) continue;
                    if(d==0) { dx=1; d=1; }
                    // Each gives way by half, whichever slot they have; against a tree the other gives way by all of it.
                    int px=dx*(620-d)/d,pz=dz*(620-d)/d;
                    bool mine=!Blocked(b.X+px-px/2,b.Z+pz-pz/2),theirs=!Blocked(other.X-px/2,other.Z-pz/2);
                    if(mine && theirs) { Push(ref b,px-px/2,pz-pz/2); Push(ref other,-px/2,-pz/2); }
                    else if(mine) Push(ref b,px,pz);
                    else if(theirs) Push(ref other,-px,-pz);
                }
                int bx=ball.X-b.X,bz=ball.Z-b.Z;
                if(Math.Abs(bx)>1450 || Math.Abs(bz)>1450 || Math.Abs(ball.Y-b.Y)>1100) continue;
                int range=Math.Max(1,(int)Math.Sqrt(bx*bx+bz*bz));
                bool kick=(pressed&2)!=0 && range<1450;
                if(kick || range<570)
                {
                    int force=kick?370:113;
                    ball.VX=bx*force/range+b.VX/2;
                    ball.VZ=bz*force/range+b.VZ/2;
                    if(kick) ball.VY=157;
                }
            }
            if(ball.Grounded!=0)
            {
                ball.VX=Approach(ball.VX,0,5);
                ball.VZ=Approach(ball.VZ,0,5);
            }
            Integrate(ref ball,true);
            return p;
        }
    }

    PeerParty<Party>? party;
    PeerSession<Party>? current;
    Terrain land=null!;
    UIText hud=null!;
    Entity ball=null!;
    readonly Entity[] bodies=new Entity[4];
    readonly Animator[] anim=new Animator[4];
    readonly int[] outfits=[-1,-1,-1,-1];
    readonly float[] speed=new float[4];
    float yaw=MathF.PI,pitch=-.24f;
    string mark="";
    bool done,first;
    uint latched;
    static readonly Vector4[] jackets=[new(.72f,.28f,.09f,1),new(.12f,.36f,.66f,1),new(.85f,.58f,.14f,1),new(.48f,.17f,.63f,1)];

    void Start()
    {
        var scene=Entity!.Scene!;
        hud=Find("Peer status")!.Get<UIText>()!;
        land=scene.Active<Terrain>().Single();
        if(int.TryParse(Environment.GetEnvironmentVariable("GEEWIZ_PARTY"),out int n)) players=n;
        players=Math.Clamp(players,2,4);
        room=Environment.GetEnvironmentVariable("GEEWIZ_ROOM")??room;
        impaired|=Environment.GetEnvironmentVariable("GEEWIZ_IMPAIRED")=="1";
        localOnly|=Environment.GetEnvironmentVariable("GEEWIZ_LOCAL")=="1";
        var course=new Course(land,Position);
        foreach(var grove in scene.Active<PaintedInstances>())
            foreach(var tree in grove.Items.Items)
                if(grove.Palette[tree.Brush].Name is "Oak" or "Birch" or "Spreading Oak" or "Upland Birch" or "Hill Pine" or "Field Maple")
                    course.Block(tree.Position,.21f*tree.Scale);
        foreach(var e in scene.All())
            if(e.Name is "Weathered boulder" or "Exposed rock face" && e.Transform.Scale.Y>.5f)
                course.Block(e.Transform.Position,.52f*e.Transform.Scale.Y);
        mark=course.Mark().ToString("X8")[..4];
        Console.WriteLine($"Hillside party: room {room}, up to {players}, world {mark}");
        try
        {
            party=new PeerParty<Party>(room+"/"+mark,players,course.Initial,course,course.Step,30,localOnly,
                impaired?new PeerConditions(80,45,10,Random.Shared.Next()):null);
        }
        catch(Exception e) { hud.Text="LAN unavailable  "+e.Message; done=true; return; }

        for(int i=0;i<players;i++)
        {
            var root=bodies[i]=scene.Create("Hiker "+(i+1));
            var look=new MeshRenderer { Model=HumanoidModel.Path, Shader="PBR", Color=jackets[i] };
            look.Properties["Smoothness"]=[.17f];
            root.Add(look);
            anim[i]=new Animator { Controller=HumanoidMoves.Controller };
            root.Add(anim[i]);
            root.Active=false;
        }
        ball=scene.Create("Trail ball");
        ball.Add(new MeshRenderer { Shape=PrimitiveShape.Sphere, Shader="PBR", Color=new(.96f,.44f,.06f,1) });
        ball.Transform.Scale=new(.50f);
        ball.Active=false;
    }

    void Update()
    {
        if(done || party==null) return;
        float dt=Time.UnscaledDelta;
        if(Input.Pressed(Key.L))
        {
            if(current==null || party.Joining) { Finish(); return; }
            current.Leave();
        }
        yaw-=Input.MouseDelta.X*.003f;
        pitch=Math.Clamp(pitch-Input.MouseDelta.Y*.003f,-.85f,.2f);
        var move=new Vector3((Input.Down(Key.D)?1:0)-(Input.Down(Key.A)?1:0),0,(Input.Down(Key.S)?1:0)-(Input.Down(Key.W)?1:0));
        if(move!=Vector3.Zero) move=Vector3.Transform(Vector3.Normalize(move),Quaternion.CreateFromAxisAngle(Vector3.UnitY,yaw))*(Input.Down(Key.Shift)?195:110);
        if(Input.Pressed(Key.Space)) latched|=1;
        if(Input.Pressed(Key.E)) latched|=2;
        uint bits=(uint)(256+(int)MathF.Round(move.X)) | ((uint)(256+(int)MathF.Round(move.Z))<<9) | (latched<<18);
        int before=current?.Tick??0;
        party.Advance(dt,bits);
        if(party.Session is not { } peer)
        {
            hud.Text=$"LAN   {room}    {party.Count}/{players}    World {mark}    Waiting for another hiker    L  leave";
            return;
        }
        if(peer.Tick!=before) latched=0;
        if(peer.LeaveComplete) { Finish(); return; }
        first=current!=peer;
        current=peer;
        Cursor.Locked=true;
        var state=peer.State;
        for(int i=0;i<players;i++)
        {
            var root=bodies[i];
            root.Active=(peer.ActiveMask&(1<<i))!=0;
            if(!root.Active) continue;
            var w=state.At(i);
            var look=root.Get<MeshRenderer>()!;
            if(outfits[i]!=w.Outfit)
            {
                outfits[i]=w.Outfit;
                string asset=string.IsNullOrEmpty(model)?$"Assets/Hiker{w.Outfit}.fbx":model;
                bool packed=Models.Load(asset)!=null;
                look.Model=packed?asset:HumanoidModel.Path;
                look.Color=packed?Vector4.One:jackets[w.Outfit];
                if(packed && string.IsNullOrEmpty(model)) look.Textures["Texture"]="Assets/HikerAtlas.png";
                else look.Textures.Remove("Texture");
            }
            var tr=root.Transform;
            tr.Position=first?w.At:Vector3.Lerp(tr.Position,w.At,1-MathF.Exp(-dt*(i==peer.Slot?38:16)));
            if(w.FacingX!=0 || w.FacingZ!=0) tr.Rotation=new(0,MathF.Atan2(-w.FacingX,-w.FacingZ)*180/MathF.PI+(look.Model==HumanoidModel.Path?0:180),0);
            var motion=i==peer.Slot?w:peer.ConfirmedState.At(i);
            speed[i]=float.Lerp(speed[i],new Vector2(motion.VX,motion.VZ).Length()*.03f,1-MathF.Exp(-dt*10));
            anim[i].SetFloat("Speed",speed[i]);
            anim[i].SetFloat("VerticalSpeed",motion.VY*.03f);
            anim[i].SetBool("Falling",motion.Grounded==0);
            anim[i].SetBool("Walking",motion.Grounded!=0);
        }
        ball.Active=true;
        var center=state.Ball.At+Vector3.UnitY*.25f;
        ball.Transform.Position=first?center:Vector3.Lerp(ball.Transform.Position,center,1-MathF.Exp(-dt*26));
        var target=bodies[peer.Slot].Transform.Position+Vector3.UnitY*1.35f;
        var eye=target+Vector3.Transform(new Vector3(0,0,4),Quaternion.CreateFromYawPitchRoll(yaw,pitch,0));
        eye.Y=Math.Max(eye.Y,land.HeightAtLocal(eye.X,eye.Z)+.6f);
        Position=eye;
        Transform.SetWorldRotation(Maths.LookRotation(target-eye));
        string status=peer.Leaving?"Leaving":party.Joining?"Syncing":peer.Stalled?"Waiting for peers":
            peer.RecoveredSlot>=0?"Recovered":impaired?"Simulated WAN":"LAN";
        hud.Text=$"{status}    You {peer.Slot+1}    Party {BitOperations.PopCount((uint)peer.ActiveMask)}/{players}    Tick {party.Tick}    Repairs {peer.Repairs}    WASD  move    Shift  run    Space  jump    E  kick    L  leave";
    }

    void Finish()
    {
        done=true;
        hud.Text="Left the expedition";
        OnDestroy();
    }

    void OnDestroy()
    {
        Cursor.Locked=false;
        party?.Dispose();
    }
}
