using System;
using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Net;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using TReS.Adapters.AC1;
using TReS.Adapters.ACC;
using TReS.Adapters.EVO;
using TReS.Adapters.F1;
using TReS.Adapters.LMU;
using TReS.Telemetry;
using Xunit;

namespace TReS.Domain.Tests;

/// <summary>
/// Synthetic telemetry feeders: each one impersonates a simulator on its real
/// transport (UDP port / JSON file / named shared memory) so the adapters and
/// the coordinator can be exercised end to end without the games. Modes let a
/// test switch a running feeder between healthy data, malfunction data and
/// silence, and back, without restarting anything.
/// </summary>
public enum FeederMode
{
    Good,
    Garbage,
    Silent
}

[CollectionDefinition("SyntheticTelemetry", DisableParallelization = true)]
public sealed class SyntheticTelemetryCollection
{
}

public abstract class SyntheticFeeder : IDisposable
{
    private int _mode = (int)FeederMode.Good;

    public FeederMode Mode
    {
        get => (FeederMode)Volatile.Read(ref _mode);
        set => Volatile.Write(ref _mode, (int)value);
    }

    public abstract Task RunAsync(CancellationToken cancellationToken);

    public virtual void Dispose()
    {
    }

    protected static async Task DelayAsync(int milliseconds, CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(milliseconds, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Loop condition will exit.
        }
    }

    public static int FreeUdpPort()
    {
        using var probe = new UdpClient(0);
        return ((IPEndPoint)probe.Client.LocalEndPoint!).Port;
    }
}

/// <summary>
/// F1 over UDP in any format the game can emit (2023/2024 legacy, 2025
/// native, 2026 Season Pack): Session + Participants at low frequency
/// (every 5 s, like the real game and the issue #4 regression), LapData,
/// Motion (world XYZ for every car), Car Telemetry and Car Status at 20 Hz,
/// Session History cycling cars.
/// Packet sizes/strides follow the official EA specification per format, so
/// a parser that assumes one format's layout fails here exactly as it would
/// in the real game (that is how 2026 Motion, 54 B/car, was being rejected).
/// </summary>
public sealed class F1Feeder : SyntheticFeeder
{
    public const ulong SessionUid = 0x1234_5678_9ABC_DEF0UL;
    private const ushort TrackLength = 7000;
    private readonly UdpClient _sender = new();
    private readonly IPEndPoint _endpoint;
    private readonly ushort _format;

    public F1Feeder(int port, ushort format = 2025)
    {
        _endpoint = new IPEndPoint(IPAddress.Loopback, port);
        _format = format;
    }

    private int CarSlots => _format == 2026 ? 24 : 22;

    /// <summary>Session type byte; defaults to a race in the format's numbering.</summary>
    public byte SessionType { get; set; } = 15;

    /// <summary>Send LapData deltas as the 65535/255 sentinel, as in practice/qualifying.</summary>
    public bool DeltaSentinel { get; set; }

    public override async Task RunAsync(CancellationToken cancellationToken)
    {
        var started = DateTimeOffset.UtcNow;
        var tick = 0;
        var lastMode = FeederMode.Silent;
        var versionProbePending = false;
        while (!cancellationToken.IsCancellationRequested)
        {
            var mode = Mode;
            var elapsed = (DateTimeOffset.UtcNow - started).TotalSeconds;
            try
            {
                if (mode == FeederMode.Garbage)
                    versionProbePending = true;
                if (mode == FeederMode.Good)
                {
                    if (lastMode != FeederMode.Good || tick % 100 == 0)
                    {
                        Send(SessionPacket(SessionUid));
                        Send(ParticipantsPacket(activeCars: 4, colours: 1));
                    }

                    // First LapData after a garbage phase uses PacketVersion 9:
                    // it must still be accepted (PacketId lives at offset 6).
                    var version = versionProbePending ? (byte)9 : (byte)1;
                    versionProbePending = false;
                    Send(LapPacket(elapsed, version));
                    Send(MotionPacket(elapsed));
                    Send(CarTelemetryPacket());
                    Send(CarStatusPacket());
                    if (tick % 20 == 0)
                    {
                        Send(CarSetupsPacket());
                        Send(TyreSetsPacket());
                    }

                    if (tick % 100 == 0)
                    {
                        Send(EventPacket("SCAR", writer =>
                        {
                            writer.Write((byte)1); // full safety car
                            writer.Write((byte)0); // deployed
                        }));
                        Send(FinalClassificationPacket());
                    }
                    if (tick % 10 == 0)
                        Send(CarDamagePacket());
                    Send(SessionHistoryPacket(tick % 4));
                }
                else if (mode == FeederMode.Garbage && tick % 4 == 0)
                {
                    SendGarbage(tick / 4 % 18, elapsed);
                }
            }
            catch (SocketException)
            {
                // Adapter socket may not be bound yet; next tick retries.
            }

            lastMode = mode;
            tick++;
            await DelayAsync(50, cancellationToken).ConfigureAwait(false);
        }
    }

    private void SendGarbage(int kind, double elapsed)
    {
        switch (kind)
        {
            case 0:
                var random = new byte[64];
                for (var i = 0; i < random.Length; i++)
                    random[i] = (byte)(i * 37 + 11);
                Send(random);
                break;
            case 1:
                Send(LapPacket(elapsed, 1)[..100]); // truncated
                break;
            case 2:
                Send(ParticipantsPacket(activeCars: 99, colours: 1)); // grid overflow
                break;
            case 3:
                Send(ParticipantsPacket(activeCars: 4, colours: 9)); // too many colours
                break;
            case 4:
                Send(SessionPacket(SessionUid + 1)); // foreign session UID
                break;
            case 5:
                Send(LapPacket(elapsed, 1, nanDistance: true));
                break;
            case 6:
                Send(LapPacket(elapsed, 1, duplicatePositions: true));
                break;
            case 7:
                Send(MotionPacket(elapsed)[..100]); // truncated Motion
                break;
            case 8:
                Send(MotionPacket(elapsed, nanPosition: true));
                break;
            case 9:
                Send(CarTelemetryPacket()[..100]); // truncated Car Telemetry
                break;
            case 10:
                Send(CarStatusPacket()[..100]); // truncated Car Status
                break;
            case 11:
                Send(CarTelemetryPacket(nanPedals: true)); // NaN throttle/brake/pressures
                break;
            case 12:
                Send(CarStatusPacket(unknownCompound: true)); // visual compound 99
                break;
            case 13:
                Send(CarSetupsPacket()[..100]); // truncated Car Setups
                break;
            case 14:
                Send(CarDamagePacket()[..100]); // truncated Car Damage
                break;
            case 15:
                Send(EventPacket("PENA", writer => writer.Write(new byte[7]))[..40]); // truncated Event
                break;
            case 16:
                Send(FinalClassificationPacket()[..100]); // truncated Final Classification
                break;
            default:
                Send(TyreSetsPacket()[..100]); // truncated Tyre Sets
                break;
        }
    }

    private void Send(byte[] packet) => _sender.Send(packet, packet.Length, _endpoint);

    private static byte[] Build(Action<BinaryWriter> write)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        write(writer);
        writer.Flush();
        return stream.ToArray();
    }

    private void WriteHeader(BinaryWriter writer, byte packetId, ulong uid, byte packetVersion = 1)
    {
        writer.Write(_format);
        // gameYear is the game's year even for legacy formats.
        writer.Write((byte)25);
        writer.Write((byte)1);
        writer.Write((byte)0);
        writer.Write(packetVersion);
        writer.Write(packetId);
        writer.Write(uid);
        writer.Write(12.5f);
        writer.Write((uint)10);
        writer.Write((uint)11);
        writer.Write((byte)0);
        writer.Write((byte)255);
    }

    private byte[] SessionPacket(ulong uid) => Build(writer =>
    {
        WriteHeader(writer, 1, uid);
        writer.Write((byte)0);
        writer.Write((sbyte)30);
        writer.Write((sbyte)20);
        writer.Write((byte)57);
        writer.Write(TrackLength);
        writer.Write(_format == 2023 && SessionType == 15 ? (byte)10 : SessionType);
        writer.Write((sbyte)5);
        writer.Write((byte)0);
        writer.Write((ushort)1800); // sessionTimeLeft seconds
        writer.Write((ushort)3600); // sessionDuration seconds
    });

    private byte[] ParticipantsPacket(byte activeCars, byte colours) => Build(writer =>
    {
        WriteHeader(writer, 4, SessionUid);
        writer.Write(activeCars);
        for (var i = 0; i < CarSlots; i++)
        {
            writer.Write((byte)0);
            if (_format == 2026)
            {
                writer.Write((ushort)(i < 4 ? i + 1 : 0));
                writer.Write((ushort)(i < 4 ? i + 11 : 0));
                writer.Write((ushort)3);
            }
            else
            {
                writer.Write((byte)(i < 4 ? i + 1 : 0));
                writer.Write((byte)(i < 4 ? i + 11 : 0));
                writer.Write((byte)3);
            }

            writer.Write((byte)0);
            writer.Write((byte)(i < 4 ? 44 + i : 0));
            writer.Write((byte)1);
            WriteFixedString(writer, i < 4 ? $"Driver {i + 1}" : string.Empty, _format >= 2025 ? 32 : 48);
            writer.Write((byte)1);
            writer.Write((byte)1);
            if (_format >= 2024)
                writer.Write((ushort)100);
            writer.Write((byte)1);
            if (_format >= 2025)
            {
                writer.Write(i == 0 ? colours : (byte)0);
                for (var colour = 0; colour < 4; colour++)
                {
                    writer.Write((byte)255);
                    writer.Write((byte)0);
                    writer.Write((byte)0);
                }
            }
        }
    });

    private byte[] LapPacket(
        double elapsedSeconds,
        byte packetVersion,
        bool nanDistance = false,
        bool duplicatePositions = false) => Build(writer =>
    {
        WriteHeader(writer, 2, SessionUid, packetVersion);
        for (var i = 0; i < CarSlots; i++)
        {
            var distance = i < 4 ? (float)((elapsedSeconds * 55 + i * 400) % TrackLength) : 0f;
            writer.Write((uint)120000);
            writer.Write((uint)60000);
            writer.Write((ushort)30000); // sector 1 of current lap
            writer.Write((byte)0);
            writer.Write((ushort)31000); // sector 2 of current lap
            writer.Write((byte)0);
            if (_format == 2023)
            {
                // Legacy deltas: plain uint16 ms, no minutes part.
                writer.Write(DeltaSentinel && i < 4 ? ushort.MaxValue : (ushort)(i == 0 ? 0 : 1000));
                writer.Write(DeltaSentinel && i < 4 ? ushort.MaxValue : (ushort)(i * 1000));
            }
            else
            {
                writer.Write(DeltaSentinel && i < 4 ? ushort.MaxValue : (ushort)(i == 0 ? 0 : 1000));
                writer.Write(DeltaSentinel && i < 4 ? byte.MaxValue : (byte)0);
                writer.Write(DeltaSentinel && i < 4 ? ushort.MaxValue : (ushort)(i * 1000));
                writer.Write(DeltaSentinel && i < 4 ? byte.MaxValue : (byte)0);
            }
            writer.Write(nanDistance && i == 0 ? float.NaN : distance);
            writer.Write(distance);
            writer.Write(0f);
            writer.Write((byte)(i < 4 ? (duplicatePositions ? 1 : i + 1) : 0));
            writer.Write((byte)(i < 4 ? 4 : 0));
            writer.Write((byte)0); // pit status
            writer.Write((byte)0); // pit stops
            writer.Write((byte)(i < 4 ? 2 : 0)); // sector: 2 = in sector 3
            writer.Write((byte)0); // lap invalid
            writer.Write(new byte[5]);
            writer.Write((byte)(i < 4 ? i + 1 : 0));
            writer.Write((byte)4);
            writer.Write((byte)2);
            writer.Write((byte)0);
            writer.Write((ushort)0);
            writer.Write((ushort)0);
            writer.Write((byte)0);
            if (_format != 2023)
            {
                writer.Write(300f);
                writer.Write((byte)3);
            }
        }

        writer.Write((byte)255);
        writer.Write((byte)255);
    });

    private byte[] MotionPacket(double elapsedSeconds, bool nanPosition = false) => Build(writer =>
    {
        WriteHeader(writer, 0, SessionUid);
        for (var i = 0; i < CarSlots; i++)
        {
            var distance = i < 4 ? (elapsedSeconds * 55 + i * 400) % TrackLength : 0;
            var angle = distance / TrackLength * 2 * Math.PI;
            writer.Write(nanPosition && i == 0 ? float.NaN : (float)(Math.Cos(angle) * 800));
            writer.Write(5f);
            writer.Write((float)(Math.Sin(angle) * 500));
            writer.Write(new byte[_format == 2026 ? 42 : 48]); // rest of the car stride (54 B in 2026, 60 B before)
        }
    });

    private byte[] SessionHistoryPacket(int carIndex) => Build(writer =>
    {
        WriteHeader(writer, 11, SessionUid);
        writer.Write((byte)carIndex);
        writer.Write((byte)4); // num laps including current
        writer.Write((byte)1); // num tyre stints
        writer.Write((byte)2); // best lap achieved on lap 2
        writer.Write(new byte[3]); // best sector lap numbers
        for (var lap = 1; lap <= 100; lap++)
        {
            // Three completed laps (numLaps 4 includes the current partial):
            // 91+i, 90+i (best, so qualifying gaps are leader +i, interval
            // +1) and 92+i seconds, each split into sectors summing to the
            // lap time; the last completed sector 3 is 30 s for every car.
            var lapTime = lap switch
            {
                1 => (uint)(91000 + carIndex * 1000),
                2 => (uint)(90000 + carIndex * 1000),
                3 => (uint)(92000 + carIndex * 1000),
                _ => 0u
            };
            writer.Write(lapTime);
            if (lapTime > 0)
            {
                writer.Write((ushort)(lap == 2 ? 29000 : 30000)); // sector 1 ms part
                writer.Write((byte)0);
                writer.Write((ushort)(lap == 3 ? 32000 : 31000)); // sector 2 ms part
                writer.Write((byte)0);
                writer.Write((ushort)30000); // sector 3 ms part
                writer.Write((byte)0);
                writer.Write((byte)0x0F); // lap + all sectors valid
            }
            else
            {
                writer.Write(new byte[10]);
            }
        }

        writer.Write(new byte[24]); // tyre stint history
    });

    // Car Telemetry (PacketId 6), real layout per format: 60 B/car in
    // 2023-2025, 59 B/car in 2026 (engine temperature uint8). Player (car 0)
    // at 300 km/h, full throttle, gear 7, DRS open; pressures on the wire
    // are RL 21.0, RR 21.5, FL 22.0, FR 22.5 psi for every car.
    private byte[] CarTelemetryPacket(bool nanPedals = false) => Build(writer =>
    {
        WriteHeader(writer, 6, SessionUid);
        for (var i = 0; i < CarSlots; i++)
        {
            writer.Write((ushort)(i < 4 ? 300 - i * 10 : 0)); // speed km/h
            writer.Write(nanPedals && i == 0 ? float.NaN : i < 4 ? 0.85f : 0f); // throttle
            writer.Write(0f); // steer
            writer.Write(nanPedals && i == 0 ? float.NaN : 0f); // brake
            writer.Write((byte)0); // clutch
            writer.Write((sbyte)(i < 4 ? 7 : 0)); // gear
            writer.Write((ushort)12000); // engine RPM
            writer.Write((byte)(i == 0 ? 1 : 0)); // DRS
            writer.Write((byte)90); // rev lights percent
            writer.Write((ushort)0); // rev lights bit value
            for (var wheel = 0; wheel < 4; wheel++)
                writer.Write((ushort)(i < 4 ? 450 : 0)); // brakes temperature uint16
            for (var wheel = 0; wheel < 4; wheel++)
                writer.Write((byte)(i < 4 ? 95 : 0)); // tyre surface temperature
            for (var wheel = 0; wheel < 4; wheel++)
                writer.Write((byte)(i < 4 ? 100 : 0)); // tyre inner temperature
            if (_format == 2026)
                writer.Write((byte)110); // engine temperature uint8
            else
                writer.Write((ushort)110); // engine temperature uint16
            writer.Write(nanPedals && i == 0 ? float.NaN : 21.0f); // RL psi
            writer.Write(21.5f); // RR psi
            writer.Write(22.0f); // FL psi
            writer.Write(22.5f); // FR psi
            writer.Write(new byte[4]); // surface type[4]
        }

        writer.Write((byte)255); // MFD panel index
        writer.Write((byte)255); // MFD panel index secondary player
        writer.Write((sbyte)0); // suggested gear
    });

    // Car Status (PacketId 7), real layout per format: 55 B/car in
    // 2023-2025, 59 B/car in 2026 (extra ERS harvest-limit float after the
    // tyre fields). Visual compounds: Blando/Medio/Duro/Intermedio for cars
    // 0-3, tyre age 5+i laps.
    private byte[] CarStatusPacket(bool unknownCompound = false) => Build(writer =>
    {
        WriteHeader(writer, 7, SessionUid);
        byte[] visualCompounds = { 16, 17, 18, 7 };
        for (var i = 0; i < CarSlots; i++)
        {
            writer.Write(new byte[5]); // traction, ABS, fuel mix, brake bias, pit limiter
            writer.Write(50f); // fuel in tank
            writer.Write(110f); // fuel capacity
            writer.Write(20f); // fuel remaining laps
            writer.Write((ushort)15000); // max RPM
            writer.Write((ushort)4000); // idle RPM
            writer.Write((byte)8); // max gears
            writer.Write((byte)1); // DRS allowed
            writer.Write((ushort)0); // DRS activation distance
            writer.Write((byte)18); // actual compound
            writer.Write(unknownCompound && i == 0
                ? (byte)99
                : i < 4 ? visualCompounds[i] : (byte)0); // visual compound
            writer.Write((byte)(i < 4 ? 5 + i : 0)); // tyres age laps
            writer.Write((sbyte)1); // vehicle FIA flags
            writer.Write(0f); // engine power ICE
            writer.Write(0f); // engine power MGU-K
            writer.Write(0f); // ERS store energy
            writer.Write((byte)0); // ERS deploy mode
            writer.Write(0f); // ERS harvested MGU-K
            writer.Write(0f); // ERS harvested MGU-H
            if (_format == 2026)
                writer.Write(0f); // ERS harvested limit per lap (2026 only)
            writer.Write(0f); // ERS deployed this lap
            writer.Write((byte)0); // network paused
        }
    });

    // Car Setups (PacketId 5), real layout per format: 49 B/car in 2023
    // (no engine braking), 50 B/car from 2024, plus next-front-wing float.
    // Player car (index 0) carries a recognisable setup.
    private byte[] CarSetupsPacket() => Build(writer =>
    {
        WriteHeader(writer, 5, SessionUid);
        for (var i = 0; i < CarSlots; i++)
        {
            writer.Write((byte)(i == 0 ? 32 : 20)); // front wing
            writer.Write((byte)28); // rear wing
            writer.Write((byte)55); // differential on throttle
            writer.Write((byte)45); // differential off throttle
            writer.Write(-3.40f); // front camber
            writer.Write(-1.90f); // rear camber
            writer.Write(0.05f); // front toe
            writer.Write(0.15f); // rear toe
            writer.Write((byte)35); // front suspension
            writer.Write((byte)12); // rear suspension
            writer.Write((byte)8); // front anti-roll bar
            writer.Write((byte)6); // rear anti-roll bar
            writer.Write((byte)22); // front ride height
            writer.Write((byte)38); // rear ride height
            writer.Write((byte)98); // brake pressure
            writer.Write((byte)56); // brake bias
            if (_format != 2023)
                writer.Write((byte)70); // engine braking (F1 24+)
            writer.Write(21.0f); // rear left pressure psi
            writer.Write(21.0f); // rear right
            writer.Write(23.5f); // front left
            writer.Write(23.5f); // front right
            writer.Write((byte)0); // ballast
            writer.Write(12.5f); // fuel load
        }

        writer.Write(33f); // next front wing value
    });

    // Event (PacketId 3): 45 B, code + 12 B detail union.
    private byte[] EventPacket(string code, Action<BinaryWriter> detail) => Build(writer =>
    {
        WriteHeader(writer, 3, SessionUid);
        writer.Write(Encoding.ASCII.GetBytes(code));
        var start = writer.BaseStream.Position;
        detail(writer);
        writer.Write(new byte[12 - (writer.BaseStream.Position - start)]);
    });

    // Final Classification (PacketId 8): 45 B/car in 2023, 46 B from 2024.
    private byte[] FinalClassificationPacket() => Build(writer =>
    {
        WriteHeader(writer, 8, SessionUid);
        writer.Write((byte)4);
        for (var i = 0; i < CarSlots; i++)
        {
            writer.Write((byte)(i + 1));
            writer.Write((byte)10);
            writer.Write((byte)(i + 1));
            writer.Write((byte)(i == 0 ? 25 : 0));
            writer.Write((byte)1);
            writer.Write((byte)3);
            if (_format != 2023)
                writer.Write((byte)2);
            writer.Write(60000u + (uint)(i * 500));
            writer.Write(600.0 + i * 2.5);
            writer.Write((byte)0);
            writer.Write((byte)0);
            writer.Write((byte)2);
            writer.Write(new byte[] { 18, 19, 0, 0, 0, 0, 0, 0 });
            writer.Write(new byte[] { 16, 17, 0, 0, 0, 0, 0, 0 });
            writer.Write(new byte[] { 5, 10, 0, 0, 0, 0, 0, 0 });
        }
    });

    // Tyre Sets (PacketId 12): 231 B, carIdx + 20 sets of 10 B + fittedIdx.
    private byte[] TyreSetsPacket() => Build(writer =>
    {
        WriteHeader(writer, 12, SessionUid);
        writer.Write((byte)0);
        for (var i = 0; i < 20; i++)
        {
            writer.Write((byte)18);
            writer.Write((byte)16);
            writer.Write((byte)(i * 2));
            writer.Write((byte)1);
            writer.Write((byte)0);
            writer.Write((byte)20);
            writer.Write((byte)25);
            writer.Write((short)0);
            writer.Write((byte)(i == 0 ? 1 : 0));
        }

        writer.Write((byte)0);
    });

    // Car Damage (PacketId 10): 42 B/car in 2023, 46 B/car from 2024.
    // Tyre wear percent on the wire is RL, RR, FL, FR.
    private byte[] CarDamagePacket() => Build(writer =>
    {
        WriteHeader(writer, 10, SessionUid);
        var stride = _format == 2023 ? 42 : 46;
        for (var i = 0; i < CarSlots; i++)
        {
            writer.Write(i < 4 ? 12f : 0f); // RL wear %
            writer.Write(i < 4 ? 12f : 0f); // RR
            writer.Write(i < 4 ? 10f : 0f); // FL
            writer.Write(i < 4 ? 10f : 0f); // FR
            writer.Write(new byte[stride - 16]); // damage/blisters/engine wear
        }
    });

    private static void WriteFixedString(BinaryWriter writer, string value, int length)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        writer.Write(bytes);
        for (var i = bytes.Length; i < length; i++)
            writer.Write((byte)0);
    }

    public override void Dispose() => _sender.Dispose();
}

/// <summary>LMU-Socket style JSON datagrams over UDP at 10 Hz.</summary>
public sealed class LmuFeeder : SyntheticFeeder
{
    private readonly UdpClient _sender = new();
    private readonly IPEndPoint _endpoint;
    private int _sequence;

    public LmuFeeder(int port) => _endpoint = new IPEndPoint(IPAddress.Loopback, port);

    public override async Task RunAsync(CancellationToken cancellationToken)
    {
        var started = DateTimeOffset.UtcNow;
        var tick = 0;
        while (!cancellationToken.IsCancellationRequested)
        {
            var mode = Mode;
            var elapsed = (DateTimeOffset.UtcNow - started).TotalSeconds;
            try
            {
                if (mode == FeederMode.Good)
                {
                    Send(SessionJson(4, 100 + elapsed));
                    Send(ChunkJson(elapsed, vehicles: 4));
                }
                else if (mode == FeederMode.Garbage && tick % 2 == 0)
                {
                    SendGarbage(tick / 2 % 6, elapsed);
                }
            }
            catch (SocketException)
            {
            }

            tick++;
            await DelayAsync(100, cancellationToken).ConfigureAwait(false);
        }
    }

    private void SendGarbage(int kind, double elapsed)
    {
        switch (kind)
        {
            case 0:
                Send("[]"); // valid JSON, non-object root
                break;
            case 1:
                Send("\"just a string\"");
                break;
            case 2:
                Send("{\"Type\":\"ScoringVehicles\",\"mScoringSeq\":"); // truncated
                break;
            case 3:
                Send("{\"Type\":\"ScoringInfoV01\",\"mTrackName\":123}"); // wrong types
                break;
            case 4:
                // Over-complete grid: session says 2, chunk carries 3 unique ids.
                Send(SessionJson(2, 100 + elapsed));
                Send(ChunkJson(elapsed, vehicles: 3));
                break;
            default:
                Send("{\"Type\":\"ScoringVehicles\",\"mScoringSeq\":1,\"mChunk\":0,\"mVehicles\":[{\"mID\":1,\"mLapDist\":NaN}]}");
                break;
        }
    }

    private void Send(string json)
    {
        var bytes = Encoding.UTF8.GetBytes(json);
        _sender.Send(bytes, bytes.Length, _endpoint);
    }

    private static string SessionJson(int vehicles, double currentEt) =>
        "{\"Type\":\"ScoringInfoV01\",\"mTrackName\":\"Spa\",\"mNumVehicles\":" + vehicles +
        ",\"mLapDist\":7000,\"mCurrentET\":" + currentEt.ToString("F3", CultureInfo.InvariantCulture) +
        ",\"mEndET\":3600.0,\"mSession\":10,\"mGamePhase\":5}";

    private string ChunkJson(double elapsed, int vehicles)
    {
        var builder = new StringBuilder();
        builder.Append("{\"Type\":\"ScoringVehicles\",\"mScoringSeq\":")
            .Append(++_sequence)
            .Append(",\"mChunk\":0,\"mVehicles\":[");
        for (var i = 0; i < vehicles; i++)
        {
            if (i > 0)
                builder.Append(',');
            var lapDist = (elapsed * 60 + i * 500) % 7000;
            builder.Append("{\"mID\":").Append(i + 1)
                .Append(",\"mDriverName\":\"Driver ").Append(i + 1).Append('"')
                .Append(",\"mVehicleName\":\"Porsche 963\",\"mVehicleClass\":\"Hypercar\"")
                .Append(",\"mPlace\":").Append(i + 1)
                .Append(",\"mTotalLaps\":2,\"mBestLapTime\":120.5,\"mLastLapTime\":121.0")
                .Append(",\"mTimeBehindLeader\":").Append((i * 1.5).ToString("F1", CultureInfo.InvariantCulture))
                .Append(",\"mLapsBehindLeader\":0")
                .Append(",\"mLapDist\":").Append(lapDist.ToString("F1", CultureInfo.InvariantCulture))
                .Append(",\"mPos\":{\"x\":").Append(lapDist.ToString("F1", CultureInfo.InvariantCulture))
                .Append(",\"y\":2.0,\"z\":3.0}}");
        }

        builder.Append("]}");
        return builder.ToString();
    }

    public override void Dispose() => _sender.Dispose();
}

/// <summary>
/// Fake ACC Broadcasting API v2 server: answers the adapter registration,
/// serves entry list / track data on request and streams realtime updates.
/// </summary>
public sealed class AccFeeder : SyntheticFeeder
{
    private const int ConnectionId = 42;
    private readonly UdpClient _server = new(new IPEndPoint(IPAddress.Loopback, 0));
    private IPEndPoint? _adapterEndpoint;
    private int _garbageRegistrationSent;

    public int Port => ((IPEndPoint)_server.Client.LocalEndPoint!).Port;

    public override async Task RunAsync(CancellationToken cancellationToken)
    {
        var receive = ReceiveLoopAsync(cancellationToken);
        var started = DateTimeOffset.UtcNow;
        var tick = 0;
        var lastMode = FeederMode.Silent;
        while (!cancellationToken.IsCancellationRequested)
        {
            var mode = Mode;
            var elapsed = (DateTimeOffset.UtcNow - started).TotalSeconds;
            try
            {
                if (mode == FeederMode.Good && _adapterEndpoint is not null)
                {
                    if (Volatile.Read(ref _garbageRegistrationSent) == 1)
                    {
                        // Registration was rejected during garbage; accept again.
                        Send(RegistrationResult(success: true));
                        Interlocked.Exchange(ref _garbageRegistrationSent, 0);
                    }

                    if (tick % 5 == 0)
                        Send(RealtimeUpdate());
                    for (var car = 0; car < 4; car++)
                        Send(RealtimeCarUpdate(car, elapsed));
                }
                else if (mode == FeederMode.Garbage && _adapterEndpoint is not null && tick % 2 == 0)
                {
                    SendGarbage(tick / 2 % 6, elapsed);
                }
            }
            catch (SocketException)
            {
            }
            catch (ObjectDisposedException)
            {
                break;
            }

            lastMode = mode;
            tick++;
            await DelayAsync(100, cancellationToken).ConfigureAwait(false);
        }

        try
        {
            await receive.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private async Task ReceiveLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            UdpReceiveResult result;
            try
            {
                result = await _server.ReceiveAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (SocketException)
            {
                continue;
            }
            catch (ObjectDisposedException)
            {
                return;
            }

            if (result.Buffer.Length == 0)
                continue;
            _adapterEndpoint = result.RemoteEndPoint;
            try
            {
                switch (result.Buffer[0])
                {
                    case 1: // Register
                        Send(RegistrationResult(success: true));
                        break;
                    case 10: // RequestEntryList
                        Send(EntryList());
                        for (var car = 0; car < 4; car++)
                            Send(EntryListCar(car));
                        break;
                    case 11: // RequestTrackData
                        Send(TrackData());
                        break;
                }
            }
            catch (SocketException)
            {
            }
        }
    }

    private void SendGarbage(int kind, double elapsed)
    {
        switch (kind)
        {
            case 0:
                Send(new byte[] { 99, 1, 2, 3 }); // unknown type
                break;
            case 1:
                Send(new byte[] { 7, 0, 0, 0 }); // BroadcastingEvent, not implemented
                break;
            case 2:
                Send(RealtimeCarUpdate(0, elapsed)[..40]); // truncated
                break;
            case 3:
                Send(RealtimeCarUpdate(0, elapsed, splitCount: 17)); // unreasonable splits
                break;
            case 4:
                if (Interlocked.Exchange(ref _garbageRegistrationSent, 1) == 0)
                    Send(RegistrationResult(success: false));
                Send(RealtimeCarUpdate(0, elapsed, nanPosition: true));
                break;
            default:
                Send(RealtimeCarUpdate(99, elapsed)); // unknown car
                break;
        }
    }

    private void Send(byte[] packet)
    {
        if (_adapterEndpoint is not null)
            _server.Send(packet, packet.Length, _adapterEndpoint);
    }

    private static byte[] Build(Action<BinaryWriter> write)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        write(writer);
        writer.Flush();
        return stream.ToArray();
    }

    private static void WriteString(BinaryWriter writer, string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        writer.Write((ushort)bytes.Length);
        writer.Write(bytes);
    }

    private static void WriteLap(BinaryWriter writer, int lapTimeMs, ushort car, ushort driver, byte splitCount = 3)
    {
        writer.Write(lapTimeMs);
        writer.Write(car);
        writer.Write(driver);
        writer.Write(splitCount);
        for (var i = 0; i < splitCount; i++)
            writer.Write(40000 + i * 1000);
        writer.Write((byte)0);
        writer.Write((byte)1);
        writer.Write((byte)0);
        writer.Write((byte)0);
    }

    private static byte[] RegistrationResult(bool success) => Build(writer =>
    {
        writer.Write((byte)1);
        writer.Write(ConnectionId);
        writer.Write((byte)(success ? 1 : 0));
        writer.Write((byte)1);
        WriteString(writer, success ? string.Empty : "Synthetic registration failure");
    });

    private static byte[] EntryList() => Build(writer =>
    {
        writer.Write((byte)4);
        writer.Write(ConnectionId);
        writer.Write((ushort)4);
        for (ushort car = 0; car < 4; car++)
            writer.Write(car);
        writer.Write((ushort)4);
        for (ushort driver = 0; driver < 4; driver++)
            writer.Write(driver);
    });

    private static byte[] EntryListCar(int car) => Build(writer =>
    {
        writer.Write((byte)6);
        writer.Write((ushort)car);
        writer.Write((byte)12);
        WriteString(writer, $"Team {car + 1}");
        writer.Write(42 + car);
        WriteString(writer, "BMW M4 GT3");
        WriteString(writer, $"Team {car + 1} #{42 + car}");
        writer.Write((byte)3);
        writer.Write((byte)1);
        writer.Write((ushort)car);
        writer.Write((byte)1);
        WriteString(writer, "Driver");
        WriteString(writer, $"{car + 1}");
        WriteString(writer, $"D{car + 1}");
        WriteString(writer, $"D{car + 1}");
        writer.Write((byte)2);
    });

    private static byte[] TrackData() => Build(writer =>
    {
        writer.Write((byte)5);
        writer.Write(ConnectionId);
        WriteString(writer, "Spa");
        writer.Write(7);
        writer.Write(7000);
        writer.Write((byte)0);
        writer.Write((byte)0);
    });

    private static byte[] RealtimeUpdate() => Build(writer =>
    {
        writer.Write((byte)2);
        writer.Write((ushort)1);
        writer.Write((ushort)2);
        writer.Write((byte)10);
        writer.Write((byte)5);
        writer.Write(120000f);
        writer.Write(3600000f);
        writer.Write(-1);
        WriteString(writer, string.Empty);
        WriteString(writer, string.Empty);
        WriteString(writer, string.Empty);
        writer.Write((byte)0);
        writer.Write((ushort)1200);
        writer.Write((byte)20);
        writer.Write((byte)25);
        writer.Write((byte)0);
        writer.Write((byte)0);
        writer.Write((byte)0);
        WriteLap(writer, 120000, 0, 0);
    });

    private static byte[] RealtimeCarUpdate(
        int car,
        double elapsed,
        byte splitCount = 3,
        bool nanPosition = false)
    {
        var spline = (float)((elapsed * 0.02 + car * 0.1) % 1.0);
        return Build(writer =>
        {
            writer.Write((byte)3);
            writer.Write((ushort)car);
            writer.Write((ushort)(car < 4 ? car : 0));
            writer.Write((byte)3);
            writer.Write(nanPosition ? float.NaN : spline * 7000f);
            writer.Write(nanPosition ? float.NaN : 100f);
            writer.Write(1.25f);
            writer.Write((byte)1);
            writer.Write((ushort)240);
            writer.Write((ushort)(car < 4 ? car + 1 : 1));
            writer.Write((ushort)(car < 4 ? car + 1 : 1));
            writer.Write((ushort)(car < 4 ? car + 1 : 1));
            writer.Write(nanPosition ? float.NaN : spline);
            writer.Write((ushort)15);
            writer.Write(250);
            WriteLap(writer, 120000, (ushort)car, (ushort)car, splitCount);
            WriteLap(writer, 121000, (ushort)car, (ushort)car);
            WriteLap(writer, 60000, (ushort)car, (ushort)car);
        });
    }

    public override void Dispose() => _server.Dispose();
}

/// <summary>AC1 Python-bridge JSON file, rewritten atomically at 5 Hz.</summary>
public sealed class Ac1Feeder : SyntheticFeeder
{
    private readonly string _path;

    public Ac1Feeder(string path) => _path = path;

    public override async Task RunAsync(CancellationToken cancellationToken)
    {
        var started = DateTimeOffset.UtcNow;
        var tick = 0;
        while (!cancellationToken.IsCancellationRequested)
        {
            var mode = Mode;
            var elapsed = (DateTimeOffset.UtcNow - started).TotalSeconds;
            try
            {
                if (mode == FeederMode.Good)
                {
                    WriteAtomic(SnapshotJson(DateTimeOffset.UtcNow, elapsed));
                }
                else if (mode == FeederMode.Garbage && tick % 2 == 0)
                {
                    switch (tick / 2 % 4)
                    {
                        case 0:
                            WriteAtomic("{ not json");
                            break;
                        case 1:
                            WriteAtomic(SnapshotJson(DateTimeOffset.UtcNow.AddSeconds(-30), elapsed));
                            break;
                        case 2:
                            WriteAtomic(SnapshotJson(DateTimeOffset.UtcNow, elapsed)
                                .Replace("\"protocol_version\":1", "\"protocol_version\":99"));
                            break;
                        default:
                            WriteAtomic("{\"protocol_version\":1,\"published_at_unix_s\":NaN,\"cars\":[]}");
                            break;
                    }
                }
                else if (mode == FeederMode.Silent && File.Exists(_path))
                {
                    File.Delete(_path);
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }

            tick++;
            await DelayAsync(200, cancellationToken).ConfigureAwait(false);
        }
    }

    private void WriteAtomic(string content)
    {
        var temp = _path + ".tmp";
        File.WriteAllText(temp, content);
        File.Move(temp, _path, overwrite: true);
    }

    private static string SnapshotJson(DateTimeOffset publishedAt, double elapsed)
    {
        var builder = new StringBuilder();
        builder.Append("{\"protocol_version\":1,\"simulator\":\"assetto_corsa_2014\"")
            .Append(",\"published_at_unix_s\":")
            .Append((publishedAt.ToUnixTimeMilliseconds() / 1000.0).ToString("F3", CultureInfo.InvariantCulture))
            .Append(",\"track\":\"ks_silverstone\",\"layout\":\"gp\",\"cars\":[");
        for (var i = 0; i < 4; i++)
        {
            if (i > 0)
                builder.Append(',');
            var progress = (elapsed * 0.02 + i * 0.1) % 1.0;
            builder.Append("{\"car_id\":").Append(i)
                .Append(",\"is_player\":").Append(i == 0 ? "true" : "false")
                .Append(",\"driver_name\":\"Driver ").Append(i + 1).Append('"')
                .Append(",\"car_name\":\"ks_porsche_911_gt3_r\",\"display_name\":\"Porsche 911 GT3 R\"")
                .Append(",\"lap_count\":2,\"official_position\":").Append(i + 1)
                .Append(",\"realtime_position\":").Append(i + 1)
                .Append(",\"best_lap_time_ms\":120000")
                .Append(",\"world_x\":").Append((progress * 5000).ToString("F1", CultureInfo.InvariantCulture))
                .Append(",\"world_z\":100.0")
                .Append(",\"track_position\":").Append(progress.ToString("F4", CultureInfo.InvariantCulture))
                .Append(",\"brand\":\"Porsche\",\"vehicle_class\":\"GT3\",\"team_name\":\"Team Red\",\"team_color\":\"#FF3300\"}");
        }

        builder.Append("]}");
        return builder.ToString();
    }
}

/// <summary>
/// AC EVO named shared memory: creates the three pages the adapter opens
/// read-only and mutates them at 10 Hz. Windows only.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class EvoFeeder : SyntheticFeeder
{
    private readonly MemoryMappedFile _physicsMap;
    private readonly MemoryMappedFile _graphicsMap;
    private readonly MemoryMappedFile _staticMap;
    private readonly MemoryMappedViewAccessor _physicsWriter;
    private readonly MemoryMappedViewAccessor _graphicsWriter;
    private readonly MemoryMappedViewAccessor _staticWriter;
    private readonly byte[] _physics = new byte[1024];
    private readonly byte[] _graphics = new byte[8192];
    private readonly byte[] _staticPage = new byte[2048];
    private int _physicsPacketId;

    public EvoFeeder()
    {
        _physicsMap = MemoryMappedFile.CreateOrOpen(@"Local\acevo_pmf_physics", 1024);
        _graphicsMap = MemoryMappedFile.CreateOrOpen(@"Local\acevo_pmf_graphics", 8192);
        _staticMap = MemoryMappedFile.CreateOrOpen(@"Local\acevo_pmf_static", 2048);
        _physicsWriter = _physicsMap.CreateViewAccessor(0, 1024, MemoryMappedFileAccess.ReadWrite);
        _graphicsWriter = _graphicsMap.CreateViewAccessor(0, 8192, MemoryMappedFileAccess.ReadWrite);
        _staticWriter = _staticMap.CreateViewAccessor(0, 2048, MemoryMappedFileAccess.ReadWrite);
        WriteStatic();
        WriteGraphics(elapsed: 0, activeCars: 4, duplicateGuid: false, nanCoordinates: false);
    }

    public override async Task RunAsync(CancellationToken cancellationToken)
    {
        var started = DateTimeOffset.UtcNow;
        var tick = 0;
        while (!cancellationToken.IsCancellationRequested)
        {
            var mode = Mode;
            var elapsed = (DateTimeOffset.UtcNow - started).TotalSeconds;
            if (mode == FeederMode.Good)
            {
                WriteGraphics(elapsed, activeCars: 4, duplicateGuid: false, nanCoordinates: false);
            }
            else if (mode == FeederMode.Garbage && tick % 2 == 0)
            {
                switch (tick / 2 % 3)
                {
                    case 0:
                        WriteGraphics(elapsed, activeCars: 61, duplicateGuid: false, nanCoordinates: false);
                        break;
                    case 1:
                        WriteGraphics(elapsed, activeCars: 4, duplicateGuid: true, nanCoordinates: false);
                        break;
                    default:
                        WriteGraphics(elapsed, activeCars: 4, duplicateGuid: false, nanCoordinates: true);
                        break;
                }
            }
            else if (mode == FeederMode.Silent)
            {
                WriteGraphics(elapsed, activeCars: 0, duplicateGuid: false, nanCoordinates: false);
            }

            tick++;
            await DelayAsync(100, cancellationToken).ConfigureAwait(false);
        }
    }

    private void WriteStatic()
    {
        Array.Clear(_staticPage);
        _staticPage[69] = 1;
        _staticPage[70] = 2;
        Encoding.ASCII.GetBytes("silverstone").CopyTo(_staticPage, 136);
        Encoding.ASCII.GetBytes("gp").CopyTo(_staticPage, 169);
        _staticWriter.WriteArray(0, _staticPage, 0, _staticPage.Length);
    }

    private void WriteGraphics(double elapsed, byte activeCars, bool duplicateGuid, bool nanCoordinates)
    {
        Array.Clear(_graphics);
        BinaryPrimitives.WriteUInt64LittleEndian(_graphics.AsSpan(24, 8), 1);
        BinaryPrimitives.WriteUInt64LittleEndian(_graphics.AsSpan(32, 8), 2);
        BinaryPrimitives.WriteInt32LittleEndian(_graphics.AsSpan(2384, 4), 8);
        BinaryPrimitives.WriteUInt32LittleEndian(_graphics.AsSpan(2388, 4), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(_graphics.AsSpan(2392, 4), 4);
        BinaryPrimitives.WriteInt32LittleEndian(_graphics.AsSpan(2396, 4), 121000);
        BinaryPrimitives.WriteInt32LittleEndian(_graphics.AsSpan(2400, 4), 118000);
        Encoding.ASCII.GetBytes("Player").CopyTo(_graphics, 3020);
        Encoding.ASCII.GetBytes("One").CopyTo(_graphics, 3053);
        Encoding.ASCII.GetBytes("ks_porsche_911_gt3_r").CopyTo(_graphics, 3086);
        for (var i = 0; i < 4; i++)
        {
            var x = nanCoordinates && i == 0 ? float.NaN : (float)(elapsed * 50 + i * 100);
            WriteSingle(3124 + i * 12, x);
            WriteSingle(3128 + i * 12, 2f);
            WriteSingle(3132 + i * 12, 3f);
            var guidLow = duplicateGuid && i == 1 ? 1UL : (ulong)(i * 2 + 1);
            var guidHigh = duplicateGuid && i == 1 ? 2UL : (ulong)(i * 2 + 2);
            BinaryPrimitives.WriteUInt64LittleEndian(_graphics.AsSpan(3940 + i * 16, 8), guidLow);
            BinaryPrimitives.WriteUInt64LittleEndian(_graphics.AsSpan(3948 + i * 16, 8), guidHigh);
        }

        WriteSingle(3844, 1.25f);
        _graphics[3852] = activeCars;
        _graphicsWriter.WriteArray(0, _graphics, 0, _graphics.Length);
        WritePhysics();
    }

    private void WritePhysics()
    {
        Array.Clear(_physics);
        BinaryPrimitives.WriteInt32LittleEndian(_physics.AsSpan(0, 4), ++_physicsPacketId);
        // Kunos-family physics layout: gas, brake, fuel, gear, speedKmh.
        WritePhysicsSingle(4, 0.8f);
        WritePhysicsSingle(8, 0f);
        WritePhysicsSingle(12, 40f);
        BinaryPrimitives.WriteInt32LittleEndian(_physics.AsSpan(16, 4), 5); // memory gear: 2 = 1st
        WritePhysicsSingle(28, 180f);
        _physicsWriter.WriteArray(0, _physics, 0, _physics.Length);
    }

    private void WritePhysicsSingle(int offset, float value) =>
        BinaryPrimitives.WriteInt32LittleEndian(
            _physics.AsSpan(offset, 4), BitConverter.SingleToInt32Bits(value));

    private void WriteSingle(int offset, float value) =>
        BinaryPrimitives.WriteInt32LittleEndian(
            _graphics.AsSpan(offset, 4), BitConverter.SingleToInt32Bits(value));

    public override void Dispose()
    {
        _physicsWriter.Dispose();
        _graphicsWriter.Dispose();
        _staticWriter.Dispose();
        _physicsMap.Dispose();
        _graphicsMap.Dispose();
        _staticMap.Dispose();
    }
}

/// <summary>All adapters + feeders + coordinator wired as in the real app.</summary>
public sealed class SyntheticHarness : IAsyncDisposable, IDisposable
{
    private readonly CancellationTokenSource _feederLifetime = new();
    private readonly List<Task> _feederTasks = new();
    private readonly string _tempDirectory;

    private SyntheticHarness(string tempDirectory) => _tempDirectory = tempDirectory;

    public required TelemetryCoordinator Coordinator { get; init; }
    public required IReadOnlyList<ITelemetryAdapter> Adapters { get; init; }
    public required IReadOnlyList<SyntheticFeeder> Feeders { get; init; }
    public required IReadOnlyList<string> SimulatorIds { get; init; }

    public static SyntheticHarness Create()
    {
        var tempDirectory = Path.Combine(
            Path.GetTempPath(), "tres-synthetic-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);

        var f1Port = SyntheticFeeder.FreeUdpPort();
        var lmuPort = SyntheticFeeder.FreeUdpPort();
        var accFeeder = new AccFeeder();
        var adapters = new List<ITelemetryAdapter>
        {
            new F1UdpTelemetryAdapter(f1Port),
            new LmuUdpTelemetryAdapter(lmuPort, IPAddress.Loopback),
            new AccUdpTelemetryAdapter(host: "127.0.0.1", port: accFeeder.Port),
            new Ac1JsonTelemetryAdapter(Path.Combine(tempDirectory, "ac1.json"),
                maximumAge: TimeSpan.FromSeconds(2))
        };
        var feeders = new List<SyntheticFeeder>
        {
            new F1Feeder(f1Port),
            new LmuFeeder(lmuPort),
            accFeeder,
            new Ac1Feeder(Path.Combine(tempDirectory, "ac1.json"))
        };

        if (OperatingSystem.IsWindows())
        {
            adapters.Add(new EvoSharedMemoryTelemetryAdapter());
            feeders.Add(new EvoFeeder());
        }

        return new SyntheticHarness(tempDirectory)
        {
            Coordinator = new TelemetryCoordinator(
                adapters,
                pollInterval: TimeSpan.FromMilliseconds(20),
                maximumAge: TimeSpan.FromSeconds(2)),
            Adapters = adapters,
            Feeders = feeders,
            SimulatorIds = adapters.ConvertAll(adapter => adapter.SimulatorId)
        };
    }

    public async Task StartAsync()
    {
        foreach (var feeder in Feeders)
            _feederTasks.Add(feeder.RunAsync(_feederLifetime.Token));
        await Coordinator.StartAsync().ConfigureAwait(false);
    }

    public void SetMode(FeederMode mode)
    {
        foreach (var feeder in Feeders)
            feeder.Mode = mode;
    }

    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();

    public async ValueTask DisposeAsync()
    {
        _feederLifetime.Cancel();
        await Coordinator.DisposeAsync().ConfigureAwait(false);
        try
        {
            await Task.WhenAll(_feederTasks).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }

        foreach (var feeder in Feeders)
            feeder.Dispose();

        _feederLifetime.Dispose();
        try
        {
            Directory.Delete(_tempDirectory, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}

/// <summary>
/// ACC not running yet: the registration datagram to a closed UDP port
/// triggers an ICMP port unreachable, surfaced as ConnectionReset
/// (WSAECONNRESET 10054) on Windows / ConnectionRefused on Linux. That must
/// read as "waiting for ACC", never as a fault, and the adapter must connect
/// on its own once a Broadcasting server appears on the port.
/// </summary>
[Collection("SyntheticTelemetry")]
public sealed class AccAdapterWithoutServerTests
{
    [Theory]
    [InlineData(SocketError.ConnectionReset, true)]
    [InlineData(SocketError.ConnectionRefused, true)]
    [InlineData(SocketError.HostUnreachable, true)]
    [InlineData(SocketError.NetworkUnreachable, true)]
    [InlineData(SocketError.AddressAlreadyInUse, false)]
    [InlineData(SocketError.AccessDenied, false)]
    [InlineData(SocketError.HostNotFound, false)]
    [InlineData(SocketError.Success, false)]
    public void Classifies_no_server_socket_errors(SocketError socketError, bool expected) =>
        Assert.Equal(expected, AccUdpTelemetryAdapter.IsServerUnavailableError(socketError));

    [Fact]
    public async Task Waits_instead_of_faulting_without_acc_and_connects_when_it_appears()
    {
        var port = SyntheticFeeder.FreeUdpPort();
        await using var adapter = new AccUdpTelemetryAdapter(host: "127.0.0.1", port: port);

        // Nobody listens on the port: starting must not throw or fault,
        // even after the ICMP unreachable has had time to surface and at
        // least one registration retry has gone out.
        await adapter.StartAsync(CancellationToken.None);
        try
        {
            await Task.Delay(1500);
            Assert.Equal(TReS.Domain.AdapterConnectionState.Connecting, adapter.State);
            Assert.Contains("Esperando a ACC", adapter.LastError);
            Assert.DoesNotContain("forzado", adapter.LastError, StringComparison.OrdinalIgnoreCase);

            // ACC "opens": a minimal Broadcasting server on the same port
            // answers the adapter's next registration retry.
            using var server = new UdpClient(new IPEndPoint(IPAddress.Loopback, port));
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            while (true)
            {
                var request = await server.ReceiveAsync(timeout.Token);
                if (request.Buffer.Length == 0 || request.Buffer[0] != 1)
                    continue;
                var result = RegistrationResultSuccess();
                await server.SendAsync(result, result.Length, request.RemoteEndPoint);
                break;
            }

            var deadline = DateTimeOffset.UtcNow.AddSeconds(5);
            while (adapter.State != TReS.Domain.AdapterConnectionState.Connected && DateTimeOffset.UtcNow < deadline)
                await Task.Delay(50);
            Assert.Equal(TReS.Domain.AdapterConnectionState.Connected, adapter.State);
            Assert.Null(adapter.LastError);
        }
        finally
        {
            await adapter.StopAsync(CancellationToken.None);
        }
    }

    // Broadcasting registration result: type 1, connection id, success,
    // read-only flag and an empty error string (same shape AccFeeder sends).
    private static byte[] RegistrationResultSuccess()
    {
        var packet = new byte[9];
        packet[0] = 1;
        BinaryPrimitives.WriteInt32LittleEndian(packet.AsSpan(1), 42);
        packet[5] = 1;
        packet[6] = 1;
        return packet;
    }
}
