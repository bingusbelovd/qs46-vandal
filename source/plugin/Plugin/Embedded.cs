using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;

namespace QS46Vandal
{
    /// <summary>
    /// The files that travel inside this DLL (folder plugin\Data, see Plugin.csproj): shapes and pictures of the two new nozzles, the simulated flames, the simulated sounds. They are not in the bundle, so the bundle need not be built again
    /// for them. This file only reads and calculates; it calls nothing that needs a running game, and the test console (v22\stub\readertest) runs this very file. A file that is missing or broken costs one line in the log:
    /// whoever asked gets null and leaves that part out.
    /// </summary>
    internal static class Embedded
    {
        private static readonly HashSet<string> Said = new HashSet<string>(StringComparer.Ordinal);

        /// <summary>The whole file, or null.</summary>
        public static byte[] Bytes(string name)
        {
            using (Stream s = typeof(Embedded).Assembly.GetManifestResourceStream(name))
            {
                if (s == null) { Missing(name, "not in the DLL"); return null; }
                var b = new byte[s.Length];
                for (int n = 0; n < b.Length;) { int k = s.Read(b, n, b.Length - n); if (k <= 0) throw new EndOfStreamException(name); n += k; }
                return b;
            }
        }

        public static bool Has(string name) => typeof(Embedded).Assembly.GetManifestResourceInfo(name) != null;

        /// <summary>Reads a file with the given reader; anything wrong with it is said once and gives null.</summary>
        public static T Read<T>(string name, Func<byte[], T> with) where T : class
        {
            try { byte[] b = Bytes(name); return b != null ? with(b) : null; }
            catch (Exception e) { Missing(name, e.Message); return null; }
        }

        private static void Missing(string name, string why)
        {
            if (Said.Add(name)) Log.Warn("embedded_" + name, "file", name, "why", why);              // the name is part of the event: the log lets only one line of a kind through per second
        }
    }

    /// <summary>
    /// One nozzle for one side: rigid pieces on hinges, and the mesh they carry. Written by v22\nozzle\export.py, where the format is described; the left side is mirrored in the file. Places are metres, in the frame of nozzle_R or nozzle_L.
    /// Pose is the same maths as the pose.py of the two models, which the exporter and the test console check vertex by vertex.
    /// </summary>
    internal sealed class NozzleData
    {
        public enum Move : byte { Still, Swing, Hinge, RodBody, RodEnd }

        public sealed class Piece
        {
            public string Name; public Move Kind; public int Parent;
            public Vector3 At; public Quaternion Turn;                         // in the parent, nozzle shut and straight
            public Vector3 A, B, Axis;                                         // hinge: A = axis. Rods: A = upper pin in the parent, B = lower pin in the swinging piece, Axis = the direction it was modelled in
            public float Dry, Lit;                                             // hinge: degrees. Swinging piece: Lit = the most it may turn, 0 = it does not
        }

        public string Name;
        /// <summary>Radius of the opening, shut and wide.</summary>
        public float RadiusDry, RadiusLit;
        public Vector3 Centre, Size, ExitDry, ExitLit;                         // the exits in the frame of the swinging piece; the jet leaves along that frame's -y
        public Piece[] Pieces;
        public int Swing = -1;
        public Vector3[] Places, Normals; public Vector4[] Tangents; public Vector2[] Uv; public byte[] Owner; public ushort[] Triangles;

        /// <summary>name -> right, left</summary>
        public static Dictionary<string, NozzleData[]> Read(byte[] file)
        {
            var all = new Dictionary<string, NozzleData[]>(StringComparer.Ordinal);
            using (var r = new BinaryReader(new MemoryStream(file)))
            {
                if (Encoding.ASCII.GetString(r.ReadBytes(4)) != "QSNZ" || r.ReadInt32() != 2) throw new InvalidDataException("not a nozzle file of version 2");
                for (int n = r.ReadInt32(); n > 0; n--)
                {
                    string name = r.ReadString(); float dry = r.ReadSingle(), lit = r.ReadSingle();
                    all[name] = new[] { Side(r, name, dry, lit), Side(r, name, dry, lit) };
                }
                if (r.BaseStream.Position != r.BaseStream.Length) throw new InvalidDataException("the nozzle file is longer than its contents");
            }
            return all;
        }

        private static NozzleData Side(BinaryReader r, string name, float dry, float lit)
        {
            var d = new NozzleData { Name = name, RadiusDry = dry, RadiusLit = lit, Centre = V3(r), Size = V3(r), ExitDry = V3(r), ExitLit = V3(r), Pieces = new Piece[r.ReadInt32()] };
            for (int i = 0; i < d.Pieces.Length; i++)
            {
                var p = new Piece { Name = r.ReadString(), Kind = (Move)r.ReadByte(), Parent = r.ReadInt16(), At = V3(r), Turn = new Quaternion(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle()), A = V3(r), B = V3(r), Dry = r.ReadSingle(), Lit = r.ReadSingle(), Axis = V3(r) };
                if (p.Parent >= i || p.Kind > Move.RodEnd) throw new InvalidDataException("piece " + p.Name);
                if (p.Kind == Move.Swing) d.Swing = i;
                if (p.Kind >= Move.RodBody && d.Swing < 0) throw new InvalidDataException("rod before the swinging piece");
                d.Pieces[i] = p;
            }
            if (d.Swing < 0) throw new InvalidDataException("no swinging piece");
            int count = r.ReadInt32();
            d.Places = new Vector3[count]; d.Normals = new Vector3[count]; d.Tangents = new Vector4[count]; d.Uv = new Vector2[count]; d.Owner = new byte[count];
            for (int i = 0; i < count; i++)
            {
                d.Places[i] = V3(r); d.Normals[i] = V3(r); d.Tangents[i] = new Vector4(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle()); d.Uv[i] = new Vector2(r.ReadSingle(), r.ReadSingle());
                if ((d.Owner[i] = r.ReadByte()) >= d.Pieces.Length) throw new InvalidDataException("vertex without a piece");
            }
            d.Triangles = new ushort[r.ReadInt32()];
            for (int i = 0; i < d.Triangles.Length; i++) if ((d.Triangles[i] = r.ReadUInt16()) >= count) throw new InvalidDataException("triangle without a vertex");
            return d;
        }

        private static Vector3 V3(BinaryReader r) => new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());

        /// <summary>Where every piece stands in its parent.</summary>
        /// <param name="open">0 shut .. 1 wide</param>
        /// <param name="vector">turn of the swinging piece, in the frame of the nozzle</param>
        public void Pose(float open, Quaternion vector, Vector3[] at, Quaternion[] turn)
        {
            for (int i = 0; i < Pieces.Length; i++)
            {
                Piece p = Pieces[i]; at[i] = p.At;
                switch (p.Kind)
                {
                    case Move.Swing: turn[i] = vector * p.Turn; break;
                    case Move.Hinge: turn[i] = p.Turn * About(p.A, p.Dry + (p.Lit - p.Dry) * open); break;
                    case Move.RodBody:
                    case Move.RodEnd:                                        // the body turns about its upper pin, the end slides in it and stays on its lower pin
                        Vector3 low = at[Swing] + turn[Swing] * p.B;
                        turn[i] = Between(p.Axis, Unit(low - p.A)) * p.Turn; at[i] = p.Kind == Move.RodBody ? p.A : low;
                        break;
                    default: turn[i] = p.Turn; break;
                }
            }
        }

        public Vector3 Exit(float open) => ExitDry + (ExitLit - ExitDry) * open;

        // Unity's own versions of these call the engine, which the test console does not have.
        public static Quaternion About(Vector3 axis, float degrees)
        {
            float half = degrees * 0.5f * Mathf.Deg2Rad, s = Mathf.Sin(half);
            axis = Unit(axis);
            return new Quaternion(axis.x * s, axis.y * s, axis.z * s, Mathf.Cos(half));
        }

        /// <summary>The shortest turn from one direction to another; both have length 1 and never point apart.</summary>
        public static Quaternion Between(Vector3 a, Vector3 b)
        {
            Vector3 c = Vector3.Cross(a, b); float w = 1f + Vector3.Dot(a, b), l = 1f / Mathf.Sqrt(c.sqrMagnitude + w * w);
            return new Quaternion(c.x * l, c.y * l, c.z * l, w * l);
        }

        /// <summary>As the pose.py of the models counts: pitch above 0 = the jet turns up in jet flight, yaw above 0 = it turns to the right of the aircraft, on both sides alike.</summary>
        public static Quaternion Vector(float pitch, float yaw)
        {
            float a = Mathf.Sqrt(pitch * pitch + yaw * yaw);
            return a < 1e-5f ? Quaternion.identity : About(new Vector3(pitch, 0f, yaw), a);
        }

        /// <summary>A turn made inside another frame, as seen from here. The frame has length 1.</summary>
        public static Quaternion Carry(Quaternion frame, Quaternion turn) => frame * turn * new Quaternion(-frame.x, -frame.y, -frame.z, frame.w);

        /// <summary>The same turn, but by no more than so many degrees.</summary>
        public static Quaternion AtMost(Quaternion q, float degrees)
        {
            var v = new Vector3(q.x, q.y, q.z); if (q.w < 0f) v = -v;
            float s = v.magnitude, a = 2f * Mathf.Atan2(s, Mathf.Abs(q.w)) * Mathf.Rad2Deg;
            return a <= degrees ? q : About(v / s, degrees);
        }

        private static Vector3 Unit(Vector3 v) { float l = v.magnitude; return l > 1e-9f ? v / l : Vector3.zero; }
    }

    /// <summary>
    /// The burner flame as the simulator saw it (v22\burnersim\plume): for twelve pressure ratios the glow summed across the flame, as seen from the side ("sheet", along x, radius up), and summed along it in 56 slices ("discs").
    /// Colour times alpha is the light; the shape is in the alpha, because the haze of the game's shader shows wherever the alpha is not 0.
    /// </summary>
    internal sealed class PlumeData
    {
        public int Frames, SheetW, SheetH, Discs, DiscH;
        public float X0, X1, RMax;
        /// <summary>m: the exit radius with the burner full that the file was made for. All other lengths in it grow with that.</summary>
        public float Exit;
        /// <summary>Cell: m from one shock diamond to the next, per frame.</summary>
        public float[] Npr, Station, Cell;
        /// <summary>Per frame four half floats per pixel, first row at the axis.</summary>
        public ushort[][] Sheet, Disc;

        public static PlumeData Read(byte[] file)
        {
            using (var r = new BinaryReader(new MemoryStream(file)))
            {
                if (Encoding.ASCII.GetString(r.ReadBytes(4)) != "QSPL" || r.ReadInt32() != 2) throw new InvalidDataException("not a flame file of version 2");
                var d = new PlumeData { Frames = r.ReadInt32(), SheetW = r.ReadInt32(), SheetH = r.ReadInt32(), Discs = r.ReadInt32(), DiscH = r.ReadInt32(), X0 = r.ReadSingle(), X1 = r.ReadSingle(), RMax = r.ReadSingle() };
                if (d.Frames < 1 || d.Frames > 64 || d.SheetW < 8 || d.SheetW > 4096 || d.SheetH < 4 || d.SheetH > 1024 || d.Discs < 1 || d.Discs > 256 || d.DiscH < 4 || d.DiscH > 1024 || !(d.X1 > d.X0) || !(d.RMax > 0f)) throw new InvalidDataException("sizes of the flame file");
                d.Npr = Floats(r, d.Frames); d.Station = Floats(r, d.Discs + 1); d.Cell = Floats(r, d.Frames); d.Exit = r.ReadSingle(); d.Sheet = new ushort[d.Frames][]; d.Disc = new ushort[d.Frames][];
                for (int i = 1; i < d.Frames; i++) if (d.Npr[i] <= d.Npr[i - 1]) throw new InvalidDataException("pressure ratios do not rise");
                foreach (float c in d.Cell) if (!(c > 0f)) throw new InvalidDataException("a shock cell without a length");
                if (!(d.Exit > 0f)) throw new InvalidDataException("no exit radius");
                for (int i = 0; i < d.Frames; i++) { d.Sheet[i] = Halves(r, d.SheetW * d.SheetH * 4); d.Disc[i] = Halves(r, d.Discs * d.DiscH * 4); }
                if (r.BaseStream.Position != r.BaseStream.Length) throw new InvalidDataException("the flame file is longer than its contents");
                return d;
            }
        }

        private static float[] Floats(BinaryReader r, int n) { var f = new float[n]; for (int i = 0; i < n; i++) f[i] = r.ReadSingle(); return f; }
        private static ushort[] Halves(BinaryReader r, int n)
        {
            byte[] b = r.ReadBytes(n * 2); if (b.Length != n * 2) throw new EndOfStreamException("the flame file is too short");
            var h = new ushort[n]; Buffer.BlockCopy(b, 0, h, 0, b.Length);
            return h;
        }

        /// <summary>The two frames beside a pressure ratio, and the share of the second.</summary>
        public void Between(float npr, out int a, out int b, out float share)
        {
            a = 0; while (a < Frames - 2 && npr >= Npr[a + 1]) a++;
            b = Math.Min(a + 1, Frames - 1);
            share = b == a ? 0f : Mathf.Clamp01((npr - Npr[a]) / (Npr[b] - Npr[a]));
        }

        /// <summary>By how much a frame has to be drawn longer so that its diamonds stand where they belong at a pressure ratio between two frames (a, b, share: from <see cref="Between"/>). Drawn as they are, two frames would show every diamond twice.</summary>
        public float Longer(int frame, int a, int b, float share) => (Cell[a] + (Cell[b] - Cell[a]) * share) / Cell[frame];

        /// <summary>The brightest place of a frame, seen from the side: 0 = there is no flame in it.</summary>
        public float Brightest(int frame)
        {
            float best = 0f; ushort[] h = Sheet[frame];
            for (int i = 0; i < h.Length; i += 4) best = Math.Max(best, Math.Max(Float(h[i]), Math.Max(Float(h[i + 1]), Float(h[i + 2]))) * Float(h[i + 3]));
            return best;
        }

        /// <summary>Half to float. Broken values (not a number, endless) count as 0.</summary>
        public static float Float(ushort h)
        {
            int e = h >> 10 & 31, m = h & 1023; if (e == 31) return 0f;
            float v = e == 0 ? m * 5.9604645e-8f : (1024 + m) * (float)Math.Pow(2, e - 25);
            return (h & 0x8000) != 0 ? -v : v;
        }
    }

    /// <summary>A sound file as the simulator writes it: one channel, 16 bit.</summary>
    internal sealed class WaveData
    {
        public int Rate; public float[] Samples;

        public static WaveData Read(byte[] b)
        {
            if (b.Length < 44 || Tag(b, 0) != "RIFF" || Tag(b, 8) != "WAVE") throw new InvalidDataException("not a wave file");
            var w = new WaveData(); bool known = false;
            for (int at = 12; at + 8 <= b.Length;)
            {
                string tag = Tag(b, at); int size = BitConverter.ToInt32(b, at + 4), from = at + 8;
                if (size < 0 || from + size > b.Length) throw new InvalidDataException("a part of the wave file is cut off");
                if (tag == "fmt ")
                {
                    int kind = BitConverter.ToInt16(b, from), channels = BitConverter.ToInt16(b, from + 2), bits = BitConverter.ToInt16(b, from + 14); w.Rate = BitConverter.ToInt32(b, from + 4);
                    if ((kind != 1 && kind != -2) || channels != 1 || bits != 16) throw new InvalidDataException("needs one channel of 16 bit, has " + channels + " of " + bits);
                    known = true;
                }
                if (tag == "data")
                {
                    if (!known) throw new InvalidDataException("sound before its description");
                    w.Samples = new float[size / 2];
                    for (int i = 0, p = from; i < w.Samples.Length; i++, p += 2) w.Samples[i] = (short)(b[p] | b[p + 1] << 8) / 32768f;
                    return w;
                }
                at = from + size + (size & 1);
            }
            throw new InvalidDataException("no sound in the wave file");
        }

        private static string Tag(byte[] b, int at) => Encoding.ASCII.GetString(b, at, 4);
    }
}
