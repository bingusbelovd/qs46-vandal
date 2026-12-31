using System;
using System.Collections.Generic;
using System.Linq;
using NuclearOption.UIStyleSystem;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace QS46Vandal
{
    /// <summary>
    /// The part of the cockpit's stores panel that follows what is loaded. CockpitScreen lays the panel out and the game colours its boxes; this adds what the game has no box for: the gun of the Combined bay with
    /// its rounds and the fuze word, on the side of the doors it comes out of; the strip as 21 cells that go dark one by one; the names of the heavy racks; a mark under each wing root for the pylons.
    /// Everything is made from the panel's own boxes and plain bars in the panel's own colours. Asks ten times a second, writes only what has changed.
    /// </summary>
    internal sealed partial class StoresPanel : MonoBehaviour
    {
        /// <summary>The gun from the side, muzzle left: x, y of the middle, width, height, in the units of its box (164 x 100).</summary>
        private static readonly float[,] gunBars =
        {
            { -66f, 3f, 3f, 13f }, { -60f, 3f, 3f, 13f }, { -54f, 3f, 3f, 13f }, { -60f, 3f, 16f, 5f }, { -22f, 3f, 62f, 5f }, { 22f, 3f, 42f, 17f },             // brake, barrel, receiver
            { 12f, 14.5f, 46f, 3f }, { 12f, -8.5f, 46f, 3f }, { 52f, 0f, 18f, 23f }, { 68f, 0f, 8f, 17f }, { 26f, -15f, 8f, 10f },                              // dampers, drum, mount
        };
        /// <summary>Alpha of a cell whose round is gone.</summary>
        private const float Gone = .18f;
        private const float Pause = .1f;

        /// <summary>A box as wide as two of the game's, with bars in it.</summary>
        private sealed class Box
        {
            public GameObject Root;
            public Image[] Plates;                      // back and border
            public readonly List<Image> Bars = new List<Image>();
            public TextMeshProUGUI Title, Value;
            private Color painted;

            public void Paint(Color c)
            {
                if (c == painted) return;
                painted = c;
                foreach (Image i in Plates) i.color = c.WithAlpha(i.color.a);
                foreach (Image i in Bars) i.color = c.WithAlpha(i.color.a);
                Title.color = c.WithAlpha(Title.color.a);
                Value.color = c.WithAlpha(Value.color.a);
            }
        }

        private PylonIndicator panel;
        private Aircraft craft;
        private Hardpoint[] combined, heavy, pylons;
        private Box gunBox, gunBoxL, stripBox;
        private GameObject[] rightBoxes, leftBoxes, outerMarks;
        private RectTransform[] innerMarks;
        private Image[] holds, pylonMarks;
        private Weapon[][] hung = new Weapon[0][];
        private TextMeshProUGUI rightTitle, leftTitle, sharedTitle, sharedValue;
        private GunBay gun;
        private StripLauncher strip;
        private readonly GameObject[] shown = new GameObject[5];
        private bool laidOut;
        private float nextAt;
        private int rounds = -1;
        private string word;
        private Action refresh;

        /// <summary>From CockpitScreen.Arrange, when everything it needs was found. Before the game measures and colours the panel.</summary>
        public static void Attach(PylonIndicator panel, Transform view, Aircraft craft)
        {
            StoresPanel p = panel.gameObject.AddComponent<StoresPanel>();
            p.enabled = false;
            p.Build(panel, view, craft);
            p.enabled = true;
        }

        private void Build(PylonIndicator owner, Transform view, Aircraft aircraft)
        {
            panel = owner; craft = aircraft; refresh = Refresh;
            Hardpoint[] all = craft.weaponManager.hardpointSets.SelectMany(s => s.hardpoints).Where(h => h != null && h.transform != null).ToArray();
            combined = all.Where(h => h.transform.name == "hp_combined").ToArray();
            heavy = all.Where(h => h.transform.name.StartsWith("hp_mid_", StringComparison.Ordinal)).ToArray();
            pylons = all.Where(h => h.transform.name.StartsWith("hp_root_", StringComparison.Ordinal)).OrderByDescending(h => h.transform.name, StringComparer.Ordinal).ToArray();       // right first

            Transform at = panel.transform;
            Transform outerR = at.Find("Box_TipR"), innerR = at.Find("Box_PylonR"), innerL = at.Find("Box_PylonL"), outerL = at.Find("Box_TipL"), shared = at.Find("Box_FBay");
            rightBoxes = new[] { outerR.gameObject, innerR.gameObject };
            leftBoxes = new[] { innerL.gameObject, outerL.gameObject };
            rightTitle = Words(innerR, "Title"); leftTitle = Words(innerL, "Title");
            sharedTitle = Words(shared, "Title"); sharedValue = Words(shared, "Value");
            foreach (TextMeshProUGUI t in new[] { sharedTitle, sharedValue }) Widen(t, 200f);                // "COMBINED" is longer than anything the game writes here

            gunBox = Make((RectTransform)outerR, (RectTransform)innerR, "Box_Combined_Gun", "GUN 50MM");
            gunBoxL = Make((RectTransform)innerL, (RectTransform)outerL, "Box_Combined_GunL", "GUN 50MM");       // the twin's left gun, muzzle to the other edge
            for (int i = 0; i < gunBars.GetLength(0); i++)
            {
                gunBox.Bars.Add(Bar(gunBox.Root.transform, gunBars[i, 0], gunBars[i, 1], gunBars[i, 2], gunBars[i, 3]));
                gunBoxL.Bars.Add(Bar(gunBoxL.Root.transform, -gunBars[i, 0], gunBars[i, 1], gunBars[i, 2], gunBars[i, 3]));
            }
            stripBox = Make((RectTransform)innerL, (RectTransform)outerL, "Box_Combined_Strip", "AGM-48 STRIP");
            // As the pilot's front view shows it: the strip leaves to our left, which is on the right here. Rounds go from the outer column inwards, in each from below to above.
            for (int i = 0; i < 21; i++) stripBox.Bars.Add(Bar(stripBox.Root.transform, (3 - i / 3) * 21f, -14f + i % 3 * 12.5f, 16f, 8f));
            stripBox.Bars.Add(Bar(stripBox.Root.transform, 0f, 19f, 146f, 2f));                               // the rail

            BuildHelion(outerR, innerR, innerL, outerL, shared);
            BuildTriton(outerR, innerR, innerL, outerL, shared);

            holds = new[] { view.Find("hardpoint3").GetComponent<Image>(), view.Find("hardpoint5").GetComponent<Image>() };
            innerMarks = new[] { (RectTransform)view.Find("hardpoint2"), (RectTransform)view.Find("hardpoint6") };
            outerMarks = new[] { view.Find("hardpoint1").gameObject, view.Find("hardpoint7").gameObject };
            pylonMarks = new[] { Mark(view, holds[0], "pylon_R", -35f), Mark(view, holds[0], "pylon_L", 35f) };
        }

        private static TextMeshProUGUI Words(Transform box, string name) => box.Find(name).GetComponent<TextMeshProUGUI>();
        private static void Widen(TextMeshProUGUI t, float width) => t.rectTransform.sizeDelta = new Vector2(width, t.rectTransform.sizeDelta.y);

        /// <summary>A copy of a side box over the places of two of them.</summary>
        private static Box Make(RectTransform one, RectTransform other, string name, string title)
        {
            GameObject g = Instantiate(one.gameObject, one.parent, false);
            g.name = name;
            var r = (RectTransform)g.transform;
            r.anchoredPosition = .5f * (one.anchoredPosition + other.anchoredPosition);
            r.sizeDelta = new Vector2(one.sizeDelta.x + Mathf.Abs(one.anchoredPosition.x - other.anchoredPosition.x) / Mathf.Max(one.localScale.x, .01f), one.sizeDelta.y);
            g.transform.Find("WPN")?.gameObject.SetActive(false);
            var b = new Box { Root = g, Title = Words(g.transform, "Title"), Value = Words(g.transform, "Value") };
            b.Plates = new[] { g.GetComponent<Image>(), g.transform.Find("Border")?.GetComponent<Image>() }.Where(i => i != null).ToArray();
            Widen(b.Title, 2f * r.sizeDelta.x);
            Widen(b.Value, 2f * r.sizeDelta.x);
            b.Value.rectTransform.anchoredPosition = new Vector2(0f, -34f);
            b.Title.text = title;
            g.SetActive(false);
            return b;
        }

        private static Image Bar(Transform box, float x, float y, float width, float height)
        {
            var g = new GameObject("bar", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image)) { layer = box.gameObject.layer };
            var r = (RectTransform)g.transform;
            r.SetParent(box, false);
            r.anchorMin = r.anchorMax = r.pivot = new Vector2(.5f, .5f);
            r.anchoredPosition = new Vector2(x, y);
            r.sizeDelta = new Vector2(width, height);
            Image i = g.GetComponent<Image>();
            i.raycastTarget = false;
            return i;
        }

        private static Image Mark(Transform view, Image pattern, string name, float x)
        {
            Image i = Instantiate(pattern, view, false);
            i.name = name;
            i.rectTransform.anchoredPosition = new Vector2(x, -9f);
            i.rectTransform.sizeDelta = new Vector2(10f, 10f);
            i.gameObject.SetActive(false);
            return i;
        }

        private void Update()
        {
            if (Time.unscaledTime < nextAt) return;
            nextAt = Time.unscaledTime + Pause;
            Guard.Run("stores_refresh", refresh);
        }

        /// <summary>A real null for a load that was taken away: the game's object still answers for a while, and Unity calls it equal to null.</summary>
        private static GameObject Store(Hardpoint[] of, int i)
        {
            GameObject store = i < of.Length ? of[i].GetSpawnedPrefab() : null;
            return store != null ? store : null;
        }

        private void Refresh()
        {
            if (craft == null || craft.weaponManager == null) return;
            bool changed = !laidOut;
            changed |= See(0, Store(combined, 0));
            changed |= See(1, Store(heavy, 0));
            changed |= See(2, Store(heavy, 1));
            changed |= See(3, Store(pylons, 0));
            changed |= See(4, Store(pylons, 1));
            if (changed) Lay();

            Color good = ThemeManager.Active.ColorTheme.AllClear, bad = ThemeManager.Active.ColorTheme.Alert;
            if (gun != null)
            {
                int n = gun.Rounds, r = gun.Twin ? gun.RoundsOf(0) : n, l = gun.RoundsOf(1);
                string w = gun.Fuze;
                if (n != rounds || !ReferenceEquals(w, word)) 
                {
                    rounds = n; word = w;
                    gunBox.Value.text = r > 0 ? r + " " + w : "EMPTY";
                    gunBoxL.Value.text = l > 0 ? l + " " + w : "EMPTY";
                }
                gunBox.Paint(r > 0 ? good : bad);
                gunBoxL.Paint(l > 0 ? good : bad);
                Paint(holds, n > 0 ? good : bad);
            }
            else if (strip != null)
            {
                int n = 0;
                for (int i = 0; i < 21; i++)
                {
                    bool there = strip.Loaded(i);
                    if (there) n++;
                    Image cell = stripBox.Bars[i];
                    float alpha = there ? 1f : Gone;
                    if (cell.color.a != alpha) cell.color = cell.color.WithAlpha(alpha);
                }
                if (n != rounds) { rounds = n; stripBox.Value.text = n > 0 ? n + (n == 1 ? " ROUND" : " ROUNDS") : "EMPTY"; }
                stripBox.Paint(n > 0 ? good : bad);
                Paint(holds, n > 0 ? good : bad);
            }
            else if (helion != null) RefreshHelion(good, bad);
            else if (triton != null) RefreshTriton(good, bad);
            for (int side = 0; side < pylonMarks.Length; side++)
            {
                if (shown[3 + side] == null) continue;
                Color c = pylons[side].part != null && !pylons[side].part.IsDetached() && Loaded(hung[side]) ? good : bad;
                if (pylonMarks[side].color != c) pylonMarks[side].color = c;
            }
        }

        /// <summary>By reference: with == a destroyed load and none at all would be the same, and the panel would keep the box of a gun that is gone.</summary>
        private bool See(int i, GameObject store)
        {
            if (ReferenceEquals(shown[i], store)) return false;
            shown[i] = store;
            return true;
        }

        private static void Paint(Image[] marks, Color c)
        {
            foreach (Image i in marks) if (i.color != c) i.color = c;
        }

        /// <summary>A pod without a weapon in it, the jammer, never runs out.</summary>
        private static bool Loaded(Weapon[] weapons)
        {
            if (weapons.Length == 0) return true;
            foreach (Weapon w in weapons) if (w != null && w.ammo > 0) return true;
            return false;
        }

        /// <summary>At the start and after every change of the loadout.</summary>
        private void Lay()
        {
            GameObject store = shown[0];
            gun = store != null ? store.GetComponent<GunBay>() : null;
            strip = store != null ? store.GetComponent<StripLauncher>() : null;
            helion = store != null ? store.GetComponent<HelionBay>() : null;
            triton = store != null ? store.GetComponent<TritonBay>() : null;
            bool racks = shown[1] != null || shown[2] != null;
            bool twin = gun != null && gun.Twin;
            gunBox.Root.SetActive(gun != null);
            gunBoxL.Root.SetActive(twin);
            stripBox.Root.SetActive(strip != null);
            LayHelion();
            LayTriton();
            foreach (GameObject b in rightBoxes) b.SetActive(gun == null && helion == null && triton == null);
            foreach (GameObject b in leftBoxes) b.SetActive(strip == null && !twin && helion == null && triton == null);
            rightTitle.text = racks ? "R.HEAVY" : "R.INNER";
            leftTitle.text = racks ? "L.HEAVY" : "L.INNER";
            for (int i = 0; i < innerMarks.Length; i++) innerMarks[i].anchoredPosition = new Vector2((i == 0 ? -1f : 1f) * (racks ? 37f : 28f), innerMarks[i].anchoredPosition.y);
            foreach (GameObject m in outerMarks) m.SetActive(!racks);
            sharedTitle.text = store != null ? "COMBINED" : "CARGO";
            sharedValue.text = twin ? "GUNS" : gun != null ? "GUN" : strip != null ? "STRIP" : helion != null || triton != null ? "LASER" : store != null ? "LOAD" : "CRATES";
            hung = new[] { Weapons(shown[3]), Weapons(shown[4]) };
            for (int side = 0; side < pylonMarks.Length; side++) pylonMarks[side].gameObject.SetActive(shown[3 + side] != null);
            rounds = -1; word = null;
            if (laidOut) CockpitScreen.Repaint(panel, craft);
            laidOut = true;
            Log.Event("stores_shown", "combined", twin ? "twin" : gun != null ? "gun" : strip != null ? "strip" : helion != null ? "helion" : triton != null ? "triton" : store != null ? store.name : "none", "heavy", racks, "pylons", (shown[3] != null ? 1 : 0) + (shown[4] != null ? 1 : 0));
        }

        private static Weapon[] Weapons(GameObject store) => store != null ? store.GetComponentsInChildren<Weapon>(true) : new Weapon[0];
    }
}
