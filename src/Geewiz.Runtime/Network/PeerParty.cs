using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Geewiz;

/// <summary>Encode the whole replayable world using a stable, bounded format. Do not include presentation state.</summary>
public interface IPeerWorld<T> where T : unmanaged
{
    byte[] Save(T world);
    bool TryLoad(ReadOnlySpan<byte> bytes, out T world);
    /// <summary>The world for a new roster. For each new slot, the slot that player had before, or -1 for a newcomer.</summary>
    T Rebind(T world, ReadOnlySpan<int> previousSlots);
}

/// <summary>
/// A trusted LAN party that players come to and go from while it plays, without a host. Whenever who is there changes, those who are agree on it by telling each other, show each other the last
/// world they are sure of, and all go on from the newest (the same one: ties go by ID).
/// <para>
/// Nobody stops playing until everyone is ready for the change, so a newcomer that never gets there doesn't hold the others up. When players vanish and those left can't settle it between them
/// (see <see cref="PeerSession{T}.RecoverySeconds"/>), they form a smaller party after <see cref="GiveUpSeconds"/>, down to one alone. Someone whose connection was away for a while gets their place back; someone who started the game again joins as a newcomer.
/// If a network falls in two, each half plays on; when they meet again the world that has been played longer is kept.
/// </para>
/// </summary>
public sealed class PeerParty<T> : IDisposable where T : unmanaged
{
    /// <summary>How long nothing is heard before those who are left go on without the missing. More than a session's own recovery needs.</summary>
    public const double GiveUpSeconds = 8;
    const double SessionRecovery = 5, SettleSeconds = 5;

    readonly PeerLobby lobby;
    readonly IPeerWorld<T> codec;
    readonly PeerStep<T> step;
    readonly int rate, capacity;
    readonly PeerConditions? conditions;

    // The last world that was sure when no session is running, and who was in it.
    T world;
    int offset;
    Guid[] roster = [];

    // What the others are told: who should play together, and (once everybody wants that) this machine's world, which stays as it is until they do.
    Guid[] wanted = [];
    Guid proposal;
    byte[] offer = [];
    bool frozen;

    double now, progressAt, frozenAt, retryAt;
    int progress;

    public PeerSession<T>? Session { get; private set; }

    /// <summary>Ticks this world has been played for, over all its sessions.</summary>
    public int Tick => offset + (Session?.ConfirmedTick ?? 0);

    /// <summary>How many are in the room, this one included.</summary>
    public int Count => lobby.Count;
    public bool Joining => Session == null || frozen || !Session.Ready;

    /// <summary>How often the party has changed who is in it.</summary>
    public int Changes { get; private set; }

    public PeerParty(string room, int capacity, T initial, IPeerWorld<T> codec, PeerStep<T> step,
        int rate = 30, bool localOnly = false, PeerConditions? conditions = null)
    {
        (world, this.codec, this.step, this.capacity, this.rate, this.conditions) = (initial, codec, step, capacity, rate, conditions);
        if (rate is < 1 or > 120 || codec.Save(initial).Length is < 1 or > 768)
            throw new ArgumentException("Require 1–120 Hz and a world of 1–768 bytes.");
        lobby = new PeerLobby("party/3/" + rate + "/" + room, capacity, localOnly: localOnly);
    }

    public void Advance(double seconds, uint input)
    {
        if (Session?.Leaving == true) { Session.Advance(seconds, 0); return; }
        // A long hitch here isn't the others being away.
        double passed = Math.Min(seconds, .25);
        now += passed;
        lobby.Unplugged = conditions is { Unplugged: true };
        lobby.Pump(passed);
        if (Session is { } live)
        {
            if (live.ConfirmedTick != progress) (progress, progressAt) = (live.ConfirmedTick, now);
            // Everybody's controls have come, so everybody has started: nobody needs the world it started from any more.
            if (progress > 0 && !frozen && wanted.Length == 0) (proposal, offer) = (Guid.Empty, []);
        }
        if (lobby.Due)
        {
            Settle();
            lobby.Publish(proposal, offer);
        }
        if (!frozen) Session?.Advance(passed, input);
    }

    bool Lost => Session != null && now - progressAt >= GiveUpSeconds;

    /// <summary>Works out who should be playing together, and changes to that once all of them say the same.</summary>
    void Settle()
    {
        var ids = lobby.Members();
        if (Session is { } live)
        {
            bool Playing(Guid id) => Array.IndexOf(roster, id) is >= 0 and var i && (live.ActiveMask & (1 << i)) != 0;
            // Those who left are still heard of for a moment. Those the others gave up on, who are back, say that they want to play.
            ids = [.. ids.Where(id => id == lobby.Id || Playing(id) || !roster.Contains(id) || lobby.Wants(id) != Guid.Empty)];
            bool missing = roster.Any(id => Playing(id) && !ids.Contains(id));
            if (missing && !Lost) { Stay(); return; }
            // More are waiting than there is room for: those already playing come first.
            if (ids.Length > capacity) ids = [.. ids.Where(Playing)];
            if (!missing && ids.All(Playing))
            {
                // Everyone is here and yet nothing moves: the others have gone on without this one, which asks to come in again.
                if (Lost) StartOver();
                else Stay();
                return;
            }
        }
        else if (ids.Length < 2) { Stay(); return; }
        if (ids.Length > capacity || now < retryAt) { Stay(); return; }

        if (!ids.SequenceEqual(wanted))
        {
            wanted = ids;
            proposal = new Guid(SHA256.HashData(ids.SelectMany(i => i.ToByteArray()).ToArray()).AsSpan(0, 16));
            (offer, frozen) = ([], false);
        }
        if (!frozen)
        {
            if (ids.Any(id => id != lobby.Id && lobby.Wants(id) != proposal)) return;
            Freeze();
        }
        if (now - frozenAt > SettleSeconds)
        {
            // Somebody can't see somebody else. Play on as before, and try again in a while.
            retryAt = now + SettleSeconds;
            Stay();
            return;
        }

        int newest = -1;
        T state = world;
        Guid[] old = [];
        using var all = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        all.AppendData(proposal.ToByteArray());
        foreach (var id in ids)
        {
            var bytes = id == lobby.Id ? offer : lobby.Offer(id, proposal);
            if (bytes.Length < 6 || bytes[4] > 8) return;
            int tick = BinaryPrimitives.ReadInt32LittleEndian(bytes);
            int header = 5 + 16 * bytes[4];
            if (tick < 0 || bytes.Length <= header || !codec.TryLoad(bytes.AsSpan(header), out var value)) return;
            all.AppendData(bytes);
            if (tick <= newest) continue;
            (newest, state) = (tick, value);
            old = new Guid[bytes[4]];
            for (int i = 0; i < old.Length; i++) old[i] = new Guid(bytes.AsSpan(5 + 16 * i, 16));
        }
        state = codec.Rebind(state, ids.Select(id => Array.IndexOf(old, id)).ToArray());
        Session?.Dispose();
        (world, offset, roster, wanted, frozen) = (state, newest, ids, [], false);
        (progress, progressAt) = (0, now);
        Changes++;
        // (Its offer goes on being told until the others have started too.)
        // The match is named after everything that was agreed, so the same people meeting twice never mix up their sessions, nor can two start from different worlds.
        Session = new PeerSession<T>(new Guid(all.GetHashAndReset().AsSpan(0, 16)), Array.IndexOf(ids, lobby.Id), ids.Select(lobby.Address).ToArray(),
            state, (s, t, inputs, mask) => step(s, t + newest, inputs, mask), rate)
            { RecoverySeconds = SessionRecovery, Conditions = conditions, World = codec };
    }

    void Freeze()
    {
        var saved = codec.Save(Session?.ConfirmedState ?? world);
        if (saved.Length is < 1 or > 768) throw new InvalidOperationException("Snapshot exceeds LAN budget.");
        offer = new byte[5 + 16 * roster.Length + saved.Length];
        BinaryPrimitives.WriteInt32LittleEndian(offer, Tick);
        offer[4] = (byte)roster.Length;
        for (int i = 0; i < roster.Length; i++) roster[i].TryWriteBytes(offer.AsSpan(5 + 16 * i));
        saved.CopyTo(offer, 5 + 16 * roster.Length);
        (frozen, frozenAt) = (true, now);
    }

    void Stay()
    {
        if (wanted.Length == 0) return;
        (wanted, proposal, offer, frozen) = ([], Guid.Empty, [], false);
    }

    void StartOver()
    {
        (world, offset) = (Session!.ConfirmedState, Tick);
        Session.Dispose();
        Session = null;
        (wanted, proposal, offer, frozen) = ([], Guid.Empty, [], false);
    }

    public void Dispose() { Session?.Dispose(); lobby.Dispose(); }
}
