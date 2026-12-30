# Direct peer multiplayer

Small, trusted groups can play without any server. Each machine runs the same deterministic game and sends only its own controls, straight to every other machine over UDP. No player is the host: anyone can leave, and the rest play on. No account, relay, matchmaking service or central clock takes part. The existing NetworkManager and Multiplayer Demo still use a server.

There are three layers. Most games want the first.

| Class | What it does |
| --- | --- |
| `PeerParty<T>` | A room on the local network that players join and leave while it plays. |
| `PeerSession<T>` | One match between a fixed list of players, with prediction and correction. |
| `PeerLobby` | Finds the others on the local network. |

## Walk Hillside with friends

From a checkout with .NET 10 and Vulkan, with the editor built in Release, use one of these commands.

```bash
# Three player windows on this machine, with simulated delay, jitter and loss
GEEWIZ_IMPAIRED=1 bash tools/hillside-multiplayer.sh local 3

# Run once per LAN machine with the same room and player count
bash tools/hillside-multiplayer.sh lan 3 PineTrail
```

The launcher bakes a new project under benchmarks and prints its path. **On a LAN, bake once and copy that folder to the other machines.** Set GEEWIZ_HILLSIDE to its absolute path to use it. Players only exchange controls, so everybody needs the same ground and the same trees. The HUD shows a four-character **World** mark while waiting: copies with different marks don't meet.

Play starts when two hikers are there, and up to four can come and go. Use WASD to walk, the mouse to look, Shift to run, Space to jump, E to kick the ball and L to leave. Hikers push each other and the ball, and trees and boulders stop them. Movement uses integer millimetres at 30 Hz. The script is [HillsideWalk.cs](../samples/HillsideMultiplayer/HillsideWalk.cs).

The hikers are your own licensed Synty characters when the bake finds them, with the built-in Moves animations fitted to their skeletons. Otherwise they are the built-in figure. The licensed files stay in the git-ignored project.

For direct editor runs, set players, room, localOnly and impaired on the Trail camera script, or use GEEWIZ_PARTY, GEEWIZ_ROOM, GEEWIZ_LOCAL=1 and GEEWIZ_IMPAIRED=1.

## A party players can join and leave

Give `PeerParty<T>` a room name, the most players it takes, the starting world, a codec and the step.

```csharp
struct World { public int A, B, C, D; }

sealed class Codec : IPeerWorld<World>
{
    public byte[] Save(World w) => MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref w, 1)).ToArray();
    public bool TryLoad(ReadOnlySpan<byte> bytes, out World w) => MemoryMarshal.TryRead(bytes, out w) && bytes.Length == 16;

    // The party has changed. For each new slot: the slot that player had before, or -1 for a newcomer.
    public World Rebind(World old, ReadOnlySpan<int> before)
    {
        World next = default;
        var from = MemoryMarshal.CreateSpan(ref old.A, 4);
        var to = MemoryMarshal.CreateSpan(ref next.A, 4);
        for (int i = 0; i < before.Length; i++) to[i] = before[i] >= 0 ? from[before[i]] : 0;
        return next;
    }
}

party = new PeerParty<World>("my game/level 3", 4, default, new Codec(), Step, rate: 30);
// each frame:
party.Advance(Time.UnscaledDelta, controls);
if (party.Session is { } match) Show(match.State, match.Slot, match.ActiveMask);
```

Put everything that has to be the same for everyone in the room name: the game's version, the level, and a checksum of the level's data if it is made on each machine. `TryLoad` gets bytes from other machines, so check ranges as well as length. A saved world is at most 768 bytes.

What happens when:

| | |
| --- | --- |
| **Somebody joins** | Play goes on until everyone sees the same people. Then all pause for a moment, show each other the last world they are sure of, and go on from the newest. A newcomer that never gets that far doesn't stop the others. |
| **Somebody leaves** | After `Session.Leave()`, keep calling Advance until `LeaveComplete`. The others don't pause. |
| **One of three or more vanishes** | After 5 seconds the rest agree which of its controls they had, and go on. |
| **Any other loss** (one of two, several at once, a second one later) | After 8 seconds those who are left form a smaller party from the last world they are sure of. The last one plays on alone and can be joined again. |
| **The connection comes back** | The player gets their place back if the others still have it, otherwise joins as a newcomer. |
| **The network falls in two** | Each half plays on. When they meet again, the world played for more ticks is kept and the other half's is dropped. |
| **One machine's world goes wrong** | Everyone compares worlds every 24 ticks. With three or more, a strict majority corrects the odd one out (`Repairs`). Two that differ can't tell who is right; `Disagreements` counts it. |

If more are waiting than there is room for, nobody new gets in until some of those waiting give up.

## Discovery

- Each machine announces a random ID and its gameplay port on UDP 39741 five times a second, by link-local multicast and limited broadcast. Local mode uses loopback multicast only.
- Allow discovery and direct UDP between the machines. Guest Wi-Fi isolation or a firewall can prevent it.
- Room names keep groups apart. They are not passwords.
- `PeerLobby` by itself waits for an exact number of players, for a match that nobody joins later. Keep pumping it until `PeerSession.Ready`.

## Trying out bad connections

`PeerConditions` delays, jitters and drops incoming gameplay packets. Hillside's impaired mode uses 80 ms plus or minus 45 ms, and 10 percent loss. Setting `Unplugged` cuts the machine off completely, discovery included, until it is cleared.

## Run the three-process demo

From the repository root with .NET 10, run the following in Bash.

```bash
dotnet build samples/PeerDemo -c Release
match=$(uuidgen)
for slot in 0 1 2; do
    dotnet samples/PeerDemo/bin/Release/net10.0/PeerDemo.dll "$match" "$slot" \
        127.0.0.1:32171 127.0.0.1:32172 127.0.0.1:32173 &
done
wait
```

[The demo](../samples/PeerDemo/Program.cs) moves a shared integer position. Players add 1, 2 and 3 each tick. Slot zero leaves after 120 ticks. The remaining two should each print 240 confirmed ticks and position 1320, calculated as 120 × 6 + 120 × 5. Replay counts depend on packet timing.

For a LAN, run one copy per machine with a distinct slot, the same fresh GUID and the same ordered list of reachable IPv4 addresses and UDP ports. Allow UDP only between trusted machines. Each peer binds its listed port on all local interfaces. A GUID separates sessions. It offers no authentication or confidentiality.

## Drive a session from a scene script

Use one script for the match. Supply the roster and GUID through your game menu or configuration. For a two-player movement example, use the same initial positions and slot order on both machines.

```csharp
PeerSession<int>? match;

void Begin(Guid id, int slot, System.Net.IPEndPoint[] players)
{
    match = new PeerSession<int>(id, slot, players, 0, Step, 60);
}

static int Step(int x, int tick, ReadOnlySpan<uint> controls, int mask)
{
    for (int i = 0; i < controls.Length; i++)
        if ((mask & (1 << i)) != 0)
            x += (controls[i] == 1 ? 1 : controls[i] == 2 ? -1 : 0);
    return x;
}

void Update()
{
    if (match == null) return;
    float x = Input.Vector("Move").X;
    match.Advance(Time.Delta, x > .25f ? 1u : x < -.25f ? 2u : 0u);
    Position = new Vector3(match.State * .04f, 0, 0);
}

void OnDestroy() => match?.Dispose();
```

Call Begin once before play. Call Leave from the quit menu and continue Update until LeaveComplete before unloading the scene. Dispose alone closes the socket abruptly. Give the player a way to cancel a wait if the network is unavailable.

## Simulation contract

- All peers use the same game build, seed, rules, starting state, tick rate (1–120 Hz) and 1–8 fixed slots. Ready means each slot has been heard from locally. Configuration agreement is the caller's responsibility.
- Advance runs on one thread, up to eight ticks per frame. Each tick samples one 32-bit held control word per player. Latch short button presses until Tick changes. Zero means neutral.
- Keep T small and unmanaged. Use integers or deterministic arithmetic. The runtime retains 33 snapshots. A correction can rerun up to 32 steps. Keep scene mutations, audio, wall time, external randomness and ordinary engine physics outside Step.
- State includes prediction. ConfirmedTick counts consecutive ticks with all active inputs available locally. Use ConfirmedState for committed results. Set `World` on a session (a party does) to have the peers compare states and correct a minority.
- Until a player's controls arrive, they are taken to be the last ones that did. Only a control that turns out different replays ticks.
- Whoever runs ahead of the others goes up to 20 percent slower until they are level (`Lead` is how many ticks ahead this machine is). Otherwise everything it guesses would have to reach further for the whole match.
- Each packet repeats outstanding inputs, up to 160 payload bytes total. Each peer sends to every other peer, so traffic grows quadratically across the group.
- A graceful departure takes effect at the sender's next unsimulated tick. The slot stays reserved. A lost connection blocks progress after at most 32 speculative ticks. A returning process with the same in-memory session can catch up. Permanent loss pauses a bare session unless `RecoverySeconds` is set, and then it recovers from one crash among three or more. A party handles the rest.

Not included: connecting across the internet (NAT traversal), encryption, cheat prevention, and keeping a world after everyone has gone. Use a trusted network. Server RPCs and Synced fields do not take part in this simulation.

Tested with separate processes on one machine, over loopback. It has not been tried between separate machines yet.
