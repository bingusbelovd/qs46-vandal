using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using UnityEngine;

namespace QS46Vandal
{
    /// <summary>
    /// The rotor housings of the two engine upgrades, near and far model, right and left, as v24\housing\export\export.py wrote them; the format stands in FORMAT.md beside it. Places are metres in the frame of the part engine_R or engine_L.
    /// Only reads and checks: it calls nothing that needs a running game.
    /// </summary>
    internal sealed class HousingData
    {
        /// <summary>One of the four objects whose mesh is exchanged, and how the Standard's mesh on it looks. The new meshes fit this one mesh only: its frame, its order of materials.</summary>
        public sealed class Part
        {
            public string Name; public int Vertices; public Vector3 Low, High; public string[] Materials; public int[] Indices;
        }

        public sealed class Shape
        {
            public Vector3 Low, High; public Vector3[] Places, Normals; public Vector4[] Tangents; public Color32[] Colours; public Vector2[] Uv;
            /// <summary>Of all materials one after the other; Counts says how many belong to each.</summary>
            public ushort[] Triangles; public int[] Counts;
        }

        public sealed class Kind
        {
            public string Name; public uint Stamp;
            /// <summary>The nozzle this housing was built round: radius of the opening with the burner full (0 = not known), and where its fixed piece stands, seen from nozzle_R.</summary>
            public float Exit; public Vector3 Fixed;
            /// <summary>In the order of <see cref="Parts"/>.</summary>
            public Shape[] Shapes;
        }

        public Part[] Parts;
        public readonly Dictionary<string, Kind> Kinds = new Dictionary<string, Kind>(StringComparer.Ordinal);

        public static HousingData Read(byte[] file)
        {
            using (var r = new BinaryReader(new MemoryStream(file)))
            {
                if (Encoding.ASCII.GetString(r.ReadBytes(4)) != "QSHO" || r.ReadInt32() != 1) throw new InvalidDataException("not a housing file of version 1");
                var d = new HousingData { Parts = new Part[Count(r, 16)] };
                for (int i = 0; i < d.Parts.Length; i++)
                {
                    var p = d.Parts[i] = new Part { Name = r.ReadString(), Vertices = r.ReadInt32(), Low = V3(r), High = V3(r) };
                    int slots = Count(r, 32); p.Materials = new string[slots]; p.Indices = new int[slots];
                    for (int k = 0; k < slots; k++) { p.Materials[k] = r.ReadString(); p.Indices[k] = r.ReadInt32(); }
                }
                for (int n = Count(r, 16); n > 0; n--)
                {
                    var e = new Kind { Name = r.ReadString(), Stamp = r.ReadUInt32(), Exit = r.ReadSingle(), Fixed = V3(r), Shapes = new Shape[d.Parts.Length] };
                    for (int i = 0; i < e.Shapes.Length; i++) e.Shapes[i] = One(r, d.Parts[i].Materials.Length, e.Name + " " + d.Parts[i].Name);
                    d.Kinds.Add(e.Name, e);
                }
                if (r.BaseStream.Position != r.BaseStream.Length) throw new InvalidDataException("the housing file is longer than its contents");
                return d;
            }
        }

        private static Shape One(BinaryReader r, int slots, string what)
        {
            var s = new Shape { Low = V3(r), High = V3(r) }; int n = Count(r, 65535);
            s.Places = new Vector3[n]; s.Normals = new Vector3[n]; s.Tangents = new Vector4[n]; s.Colours = new Color32[n]; s.Uv = new Vector2[n];
            for (int i = 0; i < n; i++)
            {
                s.Places[i] = V3(r); s.Normals[i] = V3(r); s.Tangents[i] = new Vector4(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                s.Colours[i] = new Color32(r.ReadByte(), r.ReadByte(), r.ReadByte(), r.ReadByte()); s.Uv[i] = new Vector2(r.ReadSingle(), r.ReadSingle());
            }
            s.Counts = new int[slots]; int all = 0;
            for (int k = 0; k < slots; k++) { s.Counts[k] = Count(r, 1 << 20); if (s.Counts[k] % 3 != 0) throw new InvalidDataException(what + ": half a triangle"); all += s.Counts[k]; }
            s.Triangles = new ushort[all];
            for (int i = 0; i < all; i++) if ((s.Triangles[i] = r.ReadUInt16()) >= n) throw new InvalidDataException(what + ": triangle without a vertex");
            return s;
        }

        private static int Count(BinaryReader r, int most) { int n = r.ReadInt32(); return n > 0 && n <= most ? n : throw new InvalidDataException("the housing file has a count of " + n); }
        private static Vector3 V3(BinaryReader r) => new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
    }

    /// <summary>
    /// Puts the housing of an engine on both nacelles: only MeshFilter.sharedMesh of engine_R, engine_L and their far models changes, on this one aircraft. Objects, renderers, materials, paint, damage and the hull stay as they are,
    /// so a wreck or a torn-off nacelle keeps its shape, and a Vandal carried in a C-75, which is copied from the prefab, is a Standard one.
    /// Housing and nozzle belong together: a collar of the new size would stand out of the old tail, and the old nozzle would be lost in the new one. Whenever either of them cannot be had, both stay the Standard ones, on both sides;
    /// engine, flame and sound work all the same. That is decided once per aircraft and engine and costs one line in the log.
    /// </summary>
    internal static class Housings
    {
        private const string File = "housings.bin";

        /// <summary>What one aircraft wears.</summary>
        private sealed class Worn
        {
            public MeshFilter[] Parts; public Mesh[] Standard; public EngineKind Now;
            /// <summary>Kinds this aircraft cannot wear.</summary>
            public readonly HashSet<EngineKind> Never = new HashSet<EngineKind>();
        }

        private static readonly ConditionalWeakTable<AircraftDriver, Worn> All = new ConditionalWeakTable<AircraftDriver, Worn>();
        private static readonly Dictionary<EngineKind, Mesh[]> Made = new Dictionary<EngineKind, Mesh[]>();                                     // once per game
        private static HousingData data;
        private static bool read;

        private static string NameOf(EngineKind kind) => kind == EngineKind.Economizer ? "eco" : "ab";

        /// <summary>Housing and nozzle of an engine, both or neither. May be called again and again; the same engine twice does no harm.</summary>
        internal static void Fit(AircraftDriver d, EngineKind kind)
        {
            bool on = false;
            Guard.Run("housing_fit", () => on = Wear(d, kind));
            if (!on) Back(d);
            NozzleRig.Fit(d.Aircraft, kind, on);
            if (!on || kind == EngineKind.Standard || NozzleRig.Fitted(d.Aircraft)) return;
            All.GetOrCreateValue(d).Never.Add(kind); Back(d); Log.Warn("housing_without_nozzle", "engine", kind, "shown", EngineKind.Standard);
            NozzleRig.Fit(d.Aircraft, kind, false);
        }

        /// <summary>The Standard housing, whatever happened before, also half an exchange. Not through Guard.Run: that stops calling after 20 faults, and then a new housing would stay on around the Standard nozzle.</summary>
        private static void Back(AircraftDriver d)
        {
            try { if (All.TryGetValue(d, out Worn w)) Put(w, w.Standard, EngineKind.Standard); }
            catch (Exception e) { Guard.Caught("housing_back", e); }
        }

        /// <summary>True: this aircraft now wears the housing of that engine. False: it cannot, and has to wear the Standard one.</summary>
        private static bool Wear(AircraftDriver d, EngineKind kind)
        {
            if (d == null || d.Aircraft == null) return false;
            Worn w = All.GetOrCreateValue(d);
            if (w.Now == kind) return true;
            if (kind == EngineKind.Standard) { Put(w, w.Standard, kind); return true; }
            Mesh[] m = null;
            if (!w.Never.Contains(kind))
            {
                w.Never.Add(kind);                                   // stays so if anything below goes wrong
                if (Find(d, w) && (m = Meshes(kind)) != null) w.Never.Remove(kind);
            }
            if (m == null) return false;                             // Fit puts the Standard one back
            Put(w, m, kind);
            return true;
        }

        private static void Put(Worn w, Mesh[] meshes, EngineKind kind)
        {
            for (int i = 0; w.Parts != null && i < w.Parts.Length; i++) if (w.Parts[i] != null) w.Parts[i].sharedMesh = meshes[i];          // null: this nacelle is gone for good
            w.Now = kind;
        }

        /// <summary>The four objects, once per aircraft, while it is whole. They must carry the very meshes the file was made for: other places or another order of materials would look terrible.</summary>
        private static bool Find(AircraftDriver d, Worn w)
        {
            if (w.Parts != null) return true;
            HousingData file = Data(); if (file == null) return false;
            List<MeshFilter> all = d.All<MeshFilter>(); var parts = new MeshFilter[file.Parts.Length];
            for (int i = 0; i < parts.Length; i++)
            {
                HousingData.Part p = file.Parts[i]; MeshFilter f = parts[i] = all.FirstOrDefault(x => x != null && x.name == p.Name);
                string why = f == null ? "no such object" : Other(p, f.sharedMesh) ?? (f.TryGetComponent(out MeshRenderer r) && r.sharedMaterials.Length == p.Materials.Length ? null : "other materials");
                if (why != null) { Log.Warn("housing_not_ours", "part", p.Name, "why", why); return false; }
            }
            w.Standard = parts.Select(f => f.sharedMesh).ToArray(); w.Parts = parts;
            return true;
        }

        /// <summary>What a mesh has that the Standard's does not, or null. Asks only for what can be asked of every mesh, readable or not.</summary>
        private static string Other(HousingData.Part p, Mesh m)
        {
            if (m == null) return "no mesh";
            if (m.vertexCount != p.Vertices) return m.vertexCount + " vertices instead of " + p.Vertices;
            if (m.subMeshCount != p.Indices.Length) return m.subMeshCount + " materials instead of " + p.Indices.Length;
            for (int i = 0; i < p.Indices.Length; i++) if (m.GetIndexCount(i) != p.Indices[i]) return "another order of materials";
            Bounds b = m.bounds; float off = Mathf.Max((b.min - p.Low).magnitude, (b.max - p.High).magnitude);
            return off > .001f ? "stands " + (off * 1000f).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " mm elsewhere" : null;
        }

        private static HousingData Data()
        {
            if (!read) { read = true; data = Embedded.Read(File, HousingData.Read); }
            return data;
        }

        /// <summary>The four meshes of an engine in the order of the file, or null.</summary>
        private static Mesh[] Meshes(EngineKind kind)
        {
            if (Made.TryGetValue(kind, out Mesh[] m)) return m;
            Made[kind] = null;                                       // whatever goes wrong now goes wrong every time
            HousingData file = Data(); string name = NameOf(kind);
            if (file == null) return null;
            if (!file.Kinds.TryGetValue(name, out HousingData.Kind k)) { Log.Warn("housing_missing_" + name, "file", File); return null; }
            if (!Pair(k, NozzleRig.Shape(kind))) return null;
            m = new Mesh[file.Parts.Length];
            for (int i = 0; i < m.Length; i++) m[i] = Make("qs46_housing_" + name + "_" + file.Parts[i].Name, k.Shapes[i]);
            return Made[kind] = m;
        }

        /// <summary>housings.bin and nozzles.bin are written by different scripts. A housing with the nozzle of another day would show a gap or a collar through the skin.</summary>
        private static bool Pair(HousingData.Kind k, NozzleData nozzle)
        {
            if (nozzle == null) return false;                        // NozzleRig has said it
            float radius = Mathf.Abs(nozzle.RadiusLit - k.Exit), place = (nozzle.Pieces[0].At - k.Fixed).magnitude;
            if (k.Exit <= 0f || (radius < .003f && place < .003f)) return true;
            Log.Warn("housing_nozzle_pair_" + k.Name, "housing_for_exit", k.Exit, "nozzle_exit", nozzle.RadiusLit, "nozzle_stands_off_m", place);
            return false;
        }

        private static Mesh Make(string name, HousingData.Shape s)
        {
            var m = new Mesh { name = name, hideFlags = HideFlags.HideAndDontSave };
            m.SetVertices(s.Places); m.SetNormals(s.Normals); m.SetTangents(s.Tangents); m.SetColors(s.Colours); m.SetUVs(0, s.Uv);
            m.subMeshCount = s.Counts.Length;
            for (int i = 0, at = 0; i < s.Counts.Length; at += s.Counts[i++]) m.SetTriangles(s.Triangles, at, s.Counts[i], i, false);
            m.RecalculateBounds(); m.UploadMeshData(false);           // stays readable, as the game's own mesh is
            return m;
        }

        /// <summary>When the mod is ready, after NozzleRig.Preload: in the main menu nobody notices the time it takes.</summary>
        internal static void Preload()
        {
            float start = Time.realtimeSinceStartup; int kinds = 0; string stamps = "";
            foreach (EngineKind k in new[] { EngineKind.Afterburner, EngineKind.Economizer })
                if (Meshes(k) != null) { kinds++; stamps += (stamps.Length > 0 ? ";" : "") + NameOf(k) + ":" + data.Kinds[NameOf(k)].Stamp.ToString("x8"); }
            Log.Event("engine_housings", "kinds", kinds, "made_from", stamps, "seconds", Time.realtimeSinceStartup - start);
        }

        /// <summary>For the test harness.</summary>
        internal static string Describe(AircraftDriver d) => d == null || !All.TryGetValue(d, out Worn w) || w.Parts == null ? "housing=Standard untouched"
            : "housing=" + w.Now + " never=" + string.Join(";", w.Never) + " " + string.Join(" ", w.Parts.Select(f => f != null ? f.name + "=" + (f.sharedMesh != null ? f.sharedMesh.name + "/" + f.sharedMesh.vertexCount : "none") : "gone"));
    }
}
