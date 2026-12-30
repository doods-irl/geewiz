using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;

namespace Geewiz;

/// <summary>Pure fixed-step game logic. Called again during correction. Slots retain their indices after departure.</summary>
public delegate T PeerStep<T>(T state, int tick, ReadOnlySpan<uint> inputs, int activeMask) where T : unmanaged;

/// <summary>
/// Direct UDP input mesh for up to 8 trusted players (one alone plays on by itself). Every machine uses the same fresh match ID, ordered
/// endpoints, initial value and deterministic step. Call Advance on one thread every frame and Dispose on teardown.
/// Independent of server RPCs, NetworkTransform and the scene's NetworkManager.
/// </summary>
public sealed partial class PeerSession<T> : IDisposable where T : unmanaged
{
    const int Window = 32, Header = 32, MaxPacket = Header + Window * 4;
    const byte Version = 2;
    readonly Socket socket;
    readonly IPEndPoint[] addresses;
    readonly Guid match;
    readonly PeerStep<T> step;
    readonly int rate;
    readonly int[] remoteConfirmed, exit, received;
    readonly bool[] acknowledged, seen;
    readonly int[] theirLead;
    readonly double[] lead;
    readonly uint[,] history;
    readonly T[] states = new T[Window + 1];
    int dirty = int.MaxValue;
    double elapsed, resend;
    bool disposed;

    public int Slot { get; }
    public int Tick { get; private set; }
    /// <summary>Number of local ticks for which every active input has arrived.</summary>
    public int ConfirmedTick { get; private set; }
    public T State => states[Tick % states.Length];
    public T ConfirmedState => states[ConfirmedTick % states.Length];
    public int ReplayedTicks { get; private set; }
    public bool Ready => seen.All(s => s);
    public bool Leaving => exit[Slot] != int.MaxValue;
    public bool LeaveComplete => Leaving && Enumerable.Range(0, addresses.Length)
        .All(i => i == Slot || acknowledged[i] || exit[i] != int.MaxValue);
    public int ActiveMask => Mask(Tick);
    public bool Stalled => !Leaving && Ready && !CanAdvance();

    public PeerSession(Guid matchId, int slot, IReadOnlyList<IPEndPoint> players, T initial,
        PeerStep<T> simulate, int tickRate = 60)
    {
        if (matchId == Guid.Empty) throw new ArgumentException("Use a fresh match ID.", nameof(matchId));
        if (players.Count is < 1 or > 8 || players.Distinct().Count() != players.Count ||
            players.Any(p => p.AddressFamily != AddressFamily.InterNetwork || p.Port == 0 || p.Address.Equals(IPAddress.Any)))
            throw new ArgumentException("Supply 1–8 distinct IPv4 endpoints with ports.", nameof(players));
        if ((uint)slot >= players.Count) throw new ArgumentOutOfRangeException(nameof(slot));
        if (tickRate is < 1 or > 120) throw new ArgumentOutOfRangeException(nameof(tickRate));
        step = simulate ?? throw new ArgumentNullException(nameof(simulate));
        match = matchId;
        Slot = slot;
        rate = tickRate;
        addresses = players.Select(p => new IPEndPoint(p.Address, p.Port)).ToArray();
        int count = addresses.Length;
        remoteConfirmed = new int[count];
        received = new int[count];
        theirLead = new int[count];
        lead = new double[count];
        exit = Enumerable.Repeat(int.MaxValue, count).ToArray();
        acknowledged = new bool[count];
        seen = new bool[count];
        seen[slot] = true;
        history = new uint[count, 2 * Window];
        states[0] = initial;
        socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        try
        {
            socket.Bind(new IPEndPoint(IPAddress.Any, addresses[slot].Port));
            socket.Blocking = false;
        }
        catch { socket.Dispose(); throw; }
    }

    uint Last(int i) => received[i] == 0 ? 0 : history[i, (received[i] - 1) % (2 * Window)];

    int Mask(int tick)
    {
        int mask = 0;
        for (int i = 0; i < exit.Length; i++)
            if (tick < exit[i]) mask |= 1 << i;
        return mask;
    }

    // A sender must retain every tick the slowest active receiver could still need.
    bool CanAdvance()
    {
        if (Tick - ConfirmedTick >= Window) return false;
        for (int i = 0; i < exit.Length; i++)
            if (i != Slot && exit[i] == int.MaxValue && Tick - remoteConfirmed[i] >= Window) return false;
        return true;
    }

    /// <summary>
    /// How many ticks this machine is ahead of the one furthest behind. Each tells the others how far ahead of them it seems to be; the trip a packet takes looks the same from both ends, so half the
    /// difference is the real lead. Whoever is ahead goes a little slower until they are level: otherwise everything it guesses has to reach that much further, for as long as they play.
    /// </summary>
    public double Lead
    {
        get
        {
            double most = 0;
            for (int i = 0; i < lead.Length; i++)
                if (i != Slot && exit[i] == int.MaxValue) most = Math.Max(most, lead[i]);
            return most;
        }
    }

    double Pace => 1 - Math.Clamp((Lead - .75) * .04, 0, .2);

    /// <summary>Use held controls. A slow frame can produce several ticks. Keep pumping during a graceful leave.</summary>
    public void Advance(double seconds, uint input)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (!double.IsFinite(seconds) || seconds < 0) throw new ArgumentOutOfRangeException(nameof(seconds));
        now += seconds;
        Receive();
        while (delayed.TryPeek(out _, out double due) && due <= now)
        {
            var packet = delayed.Dequeue();
            Accept(packet.Packet, packet.Source);
        }
        Recover();
        Checkpoint();
        int before = Tick;
        if (Ready && !Leaving)
        {
            elapsed = Math.Min(8, elapsed + seconds * rate * Pace);
            while (elapsed >= 1 && CanAdvance())
            {
                history[Slot, Tick % (2 * Window)] = input;
                received[Slot] = ++Tick;
                elapsed--;
            }
            if (!CanAdvance()) elapsed = 0;
        }
        int start = Math.Min(dirty, before);
        ReplayedTicks += before - start;
        Span<uint> inputs = stackalloc uint[addresses.Length];
        for (int t = start; t < Tick; t++)
        {
            // Held controls seldom change from one tick to the next: until they arrive, they are taken to be the last ones that did.
            for (int i = 0; i < inputs.Length; i++)
                inputs[i] = t < received[i] ? history[i, t % (2 * Window)] : t < exit[i] ? Last(i) : 0;
            states[(t + 1) % states.Length] = step(states[t % states.Length], t, inputs, Mask(t));
        }
        dirty = int.MaxValue;
        ConfirmedTick = Tick;
        for (int i = 0; i < received.Length; i++)
            if (received[i] < exit[i]) ConfirmedTick = Math.Min(ConfirmedTick, received[i]);

        resend -= seconds;
        if (before != Tick || resend <= 0 || reply)
        {
            Broadcast();
            resend = 0.05;
            reply = false;
        }
    }

    /// <summary>Freeze local input at this tick. Keep advancing until LeaveComplete before disposing.</summary>
    public void Leave()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        exit[Slot] = Tick;
        Broadcast();
    }

    // Little endian: match GUID, protocol, sender, roster size, Hz, exclusive end, confirmed,
    // departure flags, suspect, recovered, lead over the receiver, then the sender's contiguous input suffix.
    void Broadcast()
    {
        Span<byte> data = stackalloc byte[MaxPacket];
        data[..Header].Clear();
        match.TryWriteBytes(data);
        data[16] = Version;
        data[17] = (byte)Slot;
        data[18] = (byte)addresses.Length;
        data[19] = (byte)rate;
        BinaryPrimitives.WriteInt32LittleEndian(data[20..], Tick);
        BinaryPrimitives.WriteInt32LittleEndian(data[24..], ConfirmedTick);
        data[29] = suspect[Slot];
        data[30] = (byte)(RecoveredSlot + 1);
        for (int i = 0; i < addresses.Length; i++)
        {
            if (i == Slot || (!Leaving && exit[i] != int.MaxValue && !reply)) continue;
            // Repeat unconfirmed controls on every send, including heartbeats during a stall.
            int first = Math.Clamp(remoteConfirmed[i], Math.Max(0, Tick - Window), Tick);
            for (int t = first; t < Tick; t++)
                BinaryPrimitives.WriteUInt32LittleEndian(data[(Header + 4 * (t - first))..], history[Slot, t % (2 * Window)]);
            data[31] = (byte)Math.Clamp(Tick - received[i], 0, 255);
            data[28] = (byte)((Leaving ? 1 : 0) | (exit[i] != int.MaxValue ? 2 : 0));
            Send(data[..(Header + 4 * (Tick - first))], i);
        }
    }

    void Send(ReadOnlySpan<byte> data, int i)
    {
        if (Conditions is { Unplugged: true }) return;
        try { socket.SendTo(data, addresses[i]); }
        catch (SocketException e) when (Transient(e.SocketErrorCode)) { }
    }

    static bool Transient(SocketError error) => error is SocketError.WouldBlock or SocketError.ConnectionReset
        or SocketError.ConnectionRefused or SocketError.NetworkUnreachable or SocketError.HostUnreachable
        or SocketError.NoBufferSpaceAvailable or SocketError.MessageSize;

    bool reply;
    void Receive()
    {
        Span<byte> buffer = stackalloc byte[Header + 769];
        EndPoint source = new IPEndPoint(IPAddress.Any, 0);
        for (int n = 0; n < 128; n++)
        {
            int length;
            try { length = socket.ReceiveFrom(buffer, ref source); }
            catch (SocketException e) when (Transient(e.SocketErrorCode)) { break; }
            Deliver(buffer[..length], source);
        }
    }

    internal void Accept(ReadOnlySpan<byte> data, EndPoint source)
    {
        if (data.Length < Header || new Guid(data[..16]) != match || data[16] != Version ||
            data[18] != addresses.Length || data[19] != rate || data[28] > 5) return;
        int i = data[17];
        if (i == Slot || i >= addresses.Length || !addresses[i].Equals(source)) return;
        int end = BinaryPrimitives.ReadInt32LittleEndian(data[20..]);
        int confirmed = BinaryPrimitives.ReadInt32LittleEndian(data[24..]);
        if (i == locked) return;
        if (data[28] == 5)
        {
            ReceiveCheckpoint(i,end,data[Header..]);
            return;
        }
        if (data[28] == 4)
        {
            if (RecoverySeconds > 0 && data[29] == locked + 1 && locked >= 0 &&
                end >= 0 && data.Length == Header + 4 * Math.Min(Window, end))
                votes[i] ??= data.ToArray();
            return;
        }
        if (end < received[i] || confirmed < 0 || confirmed > end ||
            end > exit[i] || data.Length > MaxPacket || data.Length % 4 != 0) return;
        int first = end - (data.Length - Header) / 4;
        if (first < 0) return;
        if (Leaving && (data[28] & 2) != 0) acknowledged[i] = true;
        if (first > received[i] || end > ConfirmedTick + Window) return;
        seen[i] = true;
        heard[i] = now;
        suspect[i] = data[29];
        if (locked >= 0 && data[30] == locked + 1) committed[i] = true;
        remoteConfirmed[i] = Math.Max(remoteConfirmed[i], confirmed);
        if ((data[28] & 1) != 0)
        {
            if (exit[i] == int.MaxValue) dirty = Math.Min(dirty, end);
            exit[i] = end;
            reply = true;
        }
        uint guess = Last(i);
        for (int t = received[i]; t < end; t++)
        {
            uint value = BinaryPrimitives.ReadUInt32LittleEndian(data[(Header + 4 * (t - first))..]);
            history[i, t % (2 * Window)] = value;
            // From the first that wasn't as guessed, everything after it is worked out again.
            if (value != guess) dirty = Math.Min(dirty, t);
        }
        received[i] = end;
        theirLead[i] = data[31];
        // Smoothed over about a quarter of a second of packets.
        lead[i] += ((Tick - end - theirLead[i]) / 2.0 - lead[i]) * .12;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        socket.Dispose();
    }
}
