#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;

namespace OniMoono.Host.Sandbox.Steam
{
    /// The broker's decisions, without Valve's library (SteamBroker gives it one; the tests their
    /// own): each call the game sends is read, its class looked up, checked, made with the
    /// broker's own interface pointer, noted and answered; each callback Steam delivers is
    /// passed on only when the table lists it or it answers a call of the game's, into the ring.
    /// One call at a time (Steam's answers and the checks' state stay in step).
    internal sealed unsafe class SteamBrokerCore
    {
        public readonly SteamTable Table;
        public readonly SteamChecks Checks;
        /// Valve's export called with the slots (SteamStubs.Invoke on its address).
        public readonly SteamCaller Invoke;
        /// The broker's interface pointer for an interface class (0: none).
        public readonly Func<string, nint> Interface;
        public readonly object Sync = new();
        public Action<string> Log = _ => { };
        /// ONI_MOONO_STEAM_TRACE=1: each call, callback and call result on the launcher's standard
        /// error (diagnosis; off by default).
        public Action<string>? Trace = Environment.GetEnvironmentVariable("ONI_MOONO_STEAM_TRACE") == "1" ? line => Console.Error.WriteLine("steam: " + line) : null;

        public delegate SteamReturn SteamCaller(SteamWire.Call call);

        public SteamBrokerCore(SteamTable table, SteamChecks checks, SteamCaller invoke, Func<string, nint> iface)
        {
            Table = table;
            Checks = checks;
            Invoke = invoke;
            Interface = iface;
        }

        /// One call from the game: its answer.
        public byte[] Handle(ReadOnlySpan<byte> request)
        {
            using var call = SteamWire.Call.Read(request, out var bad);
            if (call == null) return SteamWire.Refusal(SteamWire.Failed, "not a call the broker reads: " + bad);
            var e = call.Def;
            lock (Sync)
            {
                var cls = Table.Classes[call.Export];
                Trace?.Invoke($"call {e.Name} ({cls})");
                if (TestHookSeam.SteamRefused?.Invoke(e.Name) is { } test) return SteamWire.Refusal(SteamWire.Refused, test);
                if (cls is ExportClass.Refuse or ExportClass.Local)
                    return SteamWire.Refusal(SteamWire.Refused, cls == ExportClass.Local ? "answered in the game, not by the broker" : Table.Why[call.Export]);
                if (cls == ExportClass.Check && Checks.Check(call) is { } why)
                    return SteamWire.Refusal(SteamWire.Refused, why, SteamChecks.RefusedResult(call) is { } result ? Made(result.Id, result.Data) : 0);
                if (e.Params.Length > 0 && e.Params[0].Kind == ParamKind.Self)
                {
                    var self = Interface(e.Interface!);
                    if (self == 0) return SteamWire.Refusal(SteamWire.Failed, $"Steam has no {e.Interface}");
                    call.A[0] = (ulong)self;
                }
                var ret = Invoke(call);
                Checks.Note(call, ref ret);
                return call.Answer(ret);
            }
        }

        /// A callback Steam delivered (`id`, its bytes): into the ring when listed and the checks
        /// pass it. False when not passed on.
        public bool Callback(SteamShared ring, int id, byte[] data)
        {
            lock (Sync)
            {
                bool pass = id != 703 && Table.Callbacks.Contains(id) && Checks.Seen(id, data);
                Trace?.Invoke($"callback {id}: {(pass ? "passed" : "dropped")}");
                if (!pass) return false;
            }
            Span<byte> head = stackalloc byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(head, id);
            return ring.Put(SteamShared.KindCallback, head, data);
        }

        // The answers the broker makes for refused calls (Made), for the pump to put in the ring:
        // the ring has one writer.
        readonly List<(int Kind, byte[] Head, byte[] Data)> made = new();
        ulong madeCalls;

        /// A call result (and the same callback) for a refused call: the handle the game gets
        /// (one Steam never gives: its top bits set).
        ulong Made(int id, byte[] data)
        {
            ulong call = 0xFFFF_FF00_0000_0000UL | ++madeCalls;
            var head = new byte[16];
            BinaryPrimitives.WriteUInt64LittleEndian(head, call);
            BinaryPrimitives.WriteInt32LittleEndian(head.AsSpan(8), id);
            made.Add((SteamShared.KindCallResult, head, data));
            made.Add((SteamShared.KindCallback, BitConverter.GetBytes(id), data));
            Trace?.Invoke($"made call result {id} of {call} for a refused call");
            return call;
        }

        /// The answers made for refused calls into the ring (the pump, the ring's writer).
        public void PutMade(SteamShared ring)
        {
            (int Kind, byte[] Head, byte[] Data)[] items;
            lock (Sync)
            {
                if (made.Count == 0) return;
                items = made.ToArray();
                made.Clear();
            }
            foreach (var (kind, head, data) in items) ring.Put(kind, head, data);
        }

        /// Whether a finished call (SteamAPICallCompleted_t's handle) is one of the game's: then
        /// the broker fetches its result and passes it with CallResult.
        public bool IsGamesCall(ulong call)
        {
            lock (Sync) return Checks.CallResults.Contains(call);
        }

        /// A call result of the game's (its call, callback id, failure and bytes) into the ring.
        public bool CallResult(SteamShared ring, ulong call, int id, bool failed, byte[] data)
        {
            lock (Sync)
            {
                bool games = Checks.CallResults.Remove(call);
                Trace?.Invoke($"call result {id} of {call}: {(games ? "passed" : "not the game's, dropped")}");
                if (!games) return false;
                Checks.Seen(id, data, call);
            }
            Span<byte> head = stackalloc byte[16];
            BinaryPrimitives.WriteUInt64LittleEndian(head, call);
            BinaryPrimitives.WriteInt32LittleEndian(head[8..], id);
            BinaryPrimitives.WriteInt32LittleEndian(head[12..], failed ? 1 : 0);
            return ring.Put(SteamShared.KindCallResult, head, data);
        }

        /// A new game (a restart): the earlier one's handles and lobbies forgotten.
        public void Forget()
        {
            lock (Sync)
            {
                Checks.Queries.Clear();
                Checks.UgcFiles.Clear();
                Checks.Downloaded.Clear();
                Checks.CallResults.Clear();
                Checks.Lobbies.Clear();
                Checks.Joinable.Clear();
                made.Clear();
                Checks.ListenSockets.Clear();
                Checks.PollGroups.Clear();
                Checks.Connections.Clear();
                Checks.Staged.Clear();
                Checks.P2PChannels.Clear();
                Checks.UserChannels.Clear();
                Checks.ConnectionGroup.Clear();
                Checks.InputStarted = false;
            }
        }
    }
}
