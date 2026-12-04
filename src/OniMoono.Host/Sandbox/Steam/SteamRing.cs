#nullable enable
using System;
using System.Threading;

namespace OniMoono.Host.Sandbox.Steam
{
    /// The memory the broker shares with the game for what the game asks every frame
    /// (docs/SANDBOX.md, "Steam"): a header with Steam's state, the controller snapshot, and a
    /// ring of records the broker writes and the game reads (callbacks, the results of the game's
    /// calls, received network messages). The game maps all of it read-only; the one value it
    /// writes, the ring's read position, is on a page of its own (the reader page). The broker
    /// keeps its write position to itself (it publishes it and never reads it back) and checks
    /// the read position against it before each record: nothing the game writes becomes an
    /// offset or a length in the broker. Plain .NET on blocks of memory: the tests run it on their own.
    ///
    /// Layout: header (4 KB): magic, version, the ring's write position (u64), a spare slot
    /// (the read position when one block holds both, as in the tests), the overlay's state,
    /// records dropped, the broker's heartbeat; the controller snapshot (64 KB, a sequence count
    /// around it); the ring (a power of two). The reader page: the read position (u64).
    internal sealed unsafe class SteamShared
    {
        public const uint Magic = 0x4D53_5453; // "STSM"
        public const int Version = 1;
        public const int HeaderBytes = 4096, ControllerBytes = 64 * 1024, RingBytes = 8 << 20;
        public const int TotalBytes = HeaderBytes + ControllerBytes + RingBytes;
        /// The reader page: the one the game maps writable.
        public const int ReaderBytes = 4096;
        const long RingMask = RingBytes - 1;

        // Header offsets.
        const int OffMagic = 0, OffVersion = 4, OffWrite = 8, OffRead = 16, OffOverlay = 24, OffDropped = 28, OffBeat = 32;

        readonly byte* at;
        readonly long* readAt;
        // The broker's: its write position and the snapshot's count, never read back from the
        // shared memory.
        long write;
        uint sequence;
        int dropped;

        /// `memory` (TotalBytes) and the reader page (ReaderBytes, or null: the read position
        /// in `memory`'s header, as the tests do).
        public SteamShared(byte* memory, byte* reader = null)
        {
            at = memory;
            readAt = reader != null ? (long*)reader : (long*)(memory + OffRead);
        }

        /// Set up a fresh block (the broker, once, and again for a new game).
        public void Init()
        {
            new Span<byte>(at, HeaderBytes + ControllerBytes).Clear();
            write = 0;
            sequence = 0;
            dropped = 0;
            Volatile.Write(ref *readAt, 0);
            *(uint*)(at + OffVersion) = Version;
            Volatile.Write(ref *(uint*)(at + OffMagic), Magic);
        }

        public bool Valid => *(uint*)(at + OffMagic) == Magic && *(uint*)(at + OffVersion) == Version;

        public bool Overlay
        {
            get => Volatile.Read(ref *(int*)(at + OffOverlay)) != 0;
            set => Volatile.Write(ref *(int*)(at + OffOverlay), value ? 1 : 0);
        }

        public int Dropped => Volatile.Read(ref *(int*)(at + OffDropped));

        public long Beat
        {
            get => Volatile.Read(ref *(long*)(at + OffBeat));
            set => Volatile.Write(ref *(long*)(at + OffBeat), value);
        }

        // ----- The ring: records of [u32 length][u32 kind][bytes], each padded to 8 -----

        public const int KindPad = 0, KindCallback = 1, KindCallResult = 2, KindNetMessage = 3, KindP2P = 4;

        byte* Ring => at + HeaderBytes + ControllerBytes;
        ref long WritePos => ref *(long*)(at + OffWrite);

        ref long ReadPos => ref *readAt;

        static int Padded(int n) => (n + 7) & ~7;

        /// The broker: one record, or false (counted as dropped) when the game hasn't read
        /// enough of the ring, or its read position is not one the broker could have written
        /// (unsigned, within [write - RingBytes, write] of the broker's own write position).
        /// Offsets come from the broker's write position alone.
        public bool Put(int kind, ReadOnlySpan<byte> head, ReadOnlySpan<byte> body)
        {
            if (head.Length > RingBytes || body.Length > RingBytes) return Drop();
            int length = head.Length + body.Length;
            if (length > RingBytes / 2) return Drop();
            int need = Padded(8 + length);
            ulong read = (ulong)Volatile.Read(ref ReadPos);
            if (read > (ulong)write || (ulong)write - read > RingBytes) return Drop(); // not a position the game could have
            ulong used = (ulong)write - read;
            int offset = (int)(write & RingMask);
            int toEnd = RingBytes - offset;
            ulong total = (ulong)(need <= toEnd ? need : toEnd + need);
            if (used + total > RingBytes) return Drop();
            long next = write;
            if (need > toEnd)
            {
                *(int*)(Ring + offset) = toEnd - 8;
                *(int*)(Ring + offset + 4) = KindPad;
                next += toEnd;
                offset = 0;
            }
            *(int*)(Ring + offset) = length;
            *(int*)(Ring + offset + 4) = kind;
            head.CopyTo(new Span<byte>(Ring + offset + 8, head.Length));
            body.CopyTo(new Span<byte>(Ring + offset + 8 + head.Length, body.Length));
            write = next + need;
            Volatile.Write(ref WritePos, write);
            return true;
        }

        bool Drop()
        {
            Volatile.Write(ref *(int*)(at + OffDropped), ++dropped);
            return false;
        }

        /// The game: the next record (its kind and bytes), or false when there is none.
        public bool Take(out int kind, out byte[] bytes)
        {
            for (; ; )
            {
                long read = ReadPos;
                long written = Volatile.Read(ref WritePos);
                kind = 0;
                bytes = [];
                if (read >= written) return false;
                int offset = (int)(read & RingMask);
                int length = *(int*)(Ring + offset);
                kind = *(int*)(Ring + offset + 4);
                if (length < 0 || offset + 8 + length > RingBytes) { Volatile.Write(ref ReadPos, written); return false; }
                int need = Padded(8 + length);
                if (kind != KindPad) bytes = new Span<byte>(Ring + offset + 8, length).ToArray();
                Volatile.Write(ref ReadPos, read + need);
                if (kind != KindPad) return true;
            }
        }

        // ----- The controller snapshot (Steam Input), written whole between two counts -----

        public const int MostControllers = 16, MostActions = 512;

        /// One action's state: digital (bState, bActive) or analog (mode, x, y, active).
#pragma warning disable CS0649 // set by the broker, read by the game
        public struct ActionState
        {
            public ulong Controller, Action;
            public int Analog, Mode;
            public float X, Y;
            public byte State, Active;
        }
#pragma warning restore CS0649

        byte* Snapshot => at + HeaderBytes;
        // [u32 sequence][u32 count][u64 handles x16][i32 types x16][u32 actions][pad][ActionState x MostActions]
        const int SnapHandles = 8, SnapTypes = SnapHandles + 8 * MostControllers, SnapActions = SnapTypes + 4 * MostControllers, SnapEntries = SnapActions + 8;

        /// The broker: the controllers and the actions' states (after Steam Input's RunFrame).
        public void WriteControllers(ReadOnlySpan<ulong> handles, ReadOnlySpan<int> types, ReadOnlySpan<ActionState> actions)
        {
            ref uint shown = ref *(uint*)Snapshot;
            Volatile.Write(ref shown, ++sequence); // odd: being written
            int n = Math.Min(handles.Length, MostControllers);
            *(int*)(Snapshot + 4) = n;
            for (int i = 0; i < n; i++)
            {
                *(ulong*)(Snapshot + SnapHandles + 8 * i) = handles[i];
                *(int*)(Snapshot + SnapTypes + 4 * i) = i < types.Length ? types[i] : 0;
            }
            int m = Math.Min(actions.Length, MostActions);
            *(int*)(Snapshot + SnapActions) = m;
            var entries = (ActionState*)(Snapshot + SnapEntries);
            for (int i = 0; i < m; i++) entries[i] = actions[i];
            Volatile.Write(ref shown, ++sequence);
        }

        /// The game: a consistent copy of the snapshot (retried while the broker writes it).
        public void ReadControllers(out ulong[] handles, out int[] types, out ActionState[] actions)
        {
            for (int attempt = 0; ; attempt++)
            {
                uint before = Volatile.Read(ref *(uint*)Snapshot);
                int n = Math.Clamp(*(int*)(Snapshot + 4), 0, MostControllers);
                handles = new ulong[n];
                types = new int[n];
                for (int i = 0; i < n; i++)
                {
                    handles[i] = *(ulong*)(Snapshot + SnapHandles + 8 * i);
                    types[i] = *(int*)(Snapshot + SnapTypes + 4 * i);
                }
                int m = Math.Clamp(*(int*)(Snapshot + SnapActions), 0, MostActions);
                actions = new ActionState[m];
                var entries = (ActionState*)(Snapshot + SnapEntries);
                for (int i = 0; i < m; i++) actions[i] = entries[i];
                uint after = Volatile.Read(ref *(uint*)Snapshot);
                if ((before & 1) == 0 && before == after || attempt > 100) return;
                Thread.SpinWait(20);
            }
        }
    }
}
