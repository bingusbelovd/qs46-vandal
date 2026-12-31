using System;
using Mirage;
using Mirage.RemoteCalls;
using Mirage.Serialization;
using UnityEngine;

namespace QS46Vandal
{
    /// <summary>
    /// What the other machines must know about the conversion and the wing fold, beside the game's own synced inputs. The machine that flies decides; the server passes it on.
    /// A NetworkBehaviour without Mirage's weaver: the state is written and read whole, also in the spawn message; the one call from owner to server is registered by hand.
    /// Plugin.OnBundleReady puts it on the prefab, in the same place on every machine, before the first aircraft exists.
    /// </summary>
    public sealed class ConvertNet : NetworkBehaviour
    {
        [Flags] public enum Bits : byte { None = 0, Jet = 1, Stow = 2, Jammed = 4, Lamps = 8, Valid = 128 }

        public struct Data : IEquatable<Data>
        {
            public byte Flags, Stage, Fold, Wing;                // fold and wing: 0 .. 250 = spread .. folded
            public bool Equals(Data o) => Flags == o.Flags && Stage == o.Stage && Fold == o.Fold && Wing == o.Wing;
        }

        public const byte Protocol = 1;
        private const string RpcName = "QS46Vandal.ConvertNet.CmdState";
        private const float EverySeconds = 0.25f;                 // while something moves; a flag or stage goes out at once
        private const int PerSecond = 10, Burst = 30;

        public Data Now;
        public byte ServerProtocol { get; private set; }
        public bool Seen { get; private set; }                    // a state has come from the server
        private Data sent;
        private float nextAt, tokens = 15f, tokensAt;

        private void Awake()
        {
            SyncSettings = new SyncSettings { From = SyncFrom.Server, To = SyncTo.OwnerAndObservers, Timing = SyncTiming.Variable, Interval = 0.1f };
        }

        public override bool SerializeSyncVars(NetworkWriter writer, bool initialState)
        {
            writer.WriteByte(Protocol);
            Write(writer, Now);
            if (initialState) foreach (byte b in Charge()) writer.WriteByte(b);
            return true;
        }

        public override void DeserializeSyncVars(NetworkReader reader, bool initialState)
        {
            ServerProtocol = reader.ReadByte();
            Data d = Read(reader);
            if (ServerProtocol != Protocol) return;
            if (initialState) { charge = new[] { reader.ReadByte(), reader.ReadByte(), reader.ReadByte() }; chargeAt = Time.unscaledTime; }
            Now = d;
            Seen = true;
        }

        private byte[] charge;                                    // bank, cell: 0 .. 250; locked: 0 or 1. 255: no laser yet, so a full one
        private float chargeAt;

        /// <summary>Server, once for everybody who joins and for every new aircraft: what the Helion or the Triton has left, whichever is in the bay. From then on each machine counts by itself, as before.</summary>
        private byte[] Charge()
        {
            Aircraft a = GetComponent<Aircraft>();
            HelionPower p = HelionBay.Of(a)?.Power;
            if (p != null) return Bytes(p.BankShare, p.CellShare, p.Locked);
            TritonPower t = TritonBay.Of(a)?.Power;
            return t == null ? new byte[] { 255, 255, 0 } : Bytes(t.BankShare, t.CellShare, t.Locked);
        }

        private static byte[] Bytes(float bank, float cell, bool locked) => new[] { (byte)Mathf.RoundToInt(bank * 250f), (byte)Mathf.RoundToInt(cell * 250f), (byte)(locked ? 1 : 0) };

        /// <summary>From HelionBay, when the weapon is there.</summary>
        internal void Learn(HelionPower p)
        {
            if (charge == null || charge[0] > 250 || charge[1] > 250) return;
            p.Learn(charge[0] / 250.0, charge[1] / 250.0, charge[2] == 1, Time.unscaledTime - chargeAt);
            charge = null;
        }

        /// <summary>From TritonBay, the same.</summary>
        internal void Learn(TritonPower p)
        {
            if (charge == null || charge[0] > 250 || charge[1] > 250) return;
            p.Learn(charge[0] / 250.0, charge[1] / 250.0, charge[2] == 1, Time.unscaledTime - chargeAt);
            charge = null;
        }

        private static void Write(NetworkWriter w, Data d) { w.WriteByte(d.Flags); w.WriteByte(d.Stage); w.WriteByte(d.Fold); w.WriteByte(d.Wing); }
        private static Data Read(NetworkReader r) => new Data { Flags = r.ReadByte(), Stage = r.ReadByte(), Fold = r.ReadByte(), Wing = r.ReadByte() };

        protected override int GetRpcCount() => 1;

        protected override void RegisterRpc(RemoteCallCollection collection) =>
            collection.Register(0, RpcName, true, RpcInvokeType.ServerRpc, this, Skeleton, RpcRateLimitConfig.Enabled(1f, PerSecond, Burst, 1));

        private static void Skeleton(NetworkBehaviour behaviour, NetworkReader reader, INetworkPlayer sender, int replyId) => ((ConvertNet)behaviour).Accept(Read(reader));

        /// <summary>Server. Mirage has checked that the sender owns this aircraft.</summary>
        private void Accept(Data d)
        {
            if (d.Stage > (byte)Stage.Load || d.Fold > 250 || d.Wing > 250) return;
            if (d.Equals(Now)) return;
            bool urgent = d.Flags != Now.Flags || d.Stage != Now.Stage;
            Now = d;
            Seen = true;
            if (urgent) _nextSyncTime = 0;
            SetDirtyBit(1);
        }

        /// <summary>The flying machine, each physics step; sends only what is new and not more than the server accepts.</summary>
        public void Tell(Data d)
        {
            if (NetId == 0) return;
            if (Identity.IsServer) { Accept(d); return; }
            if (!Identity.HasAuthority || (Seen && ServerProtocol != Protocol)) return;
            float now = Time.unscaledTime;
            tokens = Mathf.Min(15f, tokens + (now - tokensAt) * (PerSecond - 2)); tokensAt = now;
            bool urgent = d.Flags != sent.Flags || d.Stage != sent.Stage;
            if (d.Equals(sent) || (!urgent && now < nextAt) || tokens < 1f) return;
            tokens--; nextAt = now + EverySeconds; sent = d; Now = d;
            PooledNetworkWriter writer = NetworkWriterPool.GetWriter();
            try { Write(writer, d); ServerRpcSender.Send(this, 0, writer, Channel.Reliable, true); }
            catch (ReturnRpcException) { sent = default; }        // over the limit on this side: again next time
            finally { writer.Release(); }
        }
    }
}
