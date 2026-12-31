using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace QS46Vandal
{
    /// <summary>
    /// The Helion on the stores panel: a box with a head on each side, as for the twin guns, and between them, in the shared box, how much is in the capacitor bank and in the thermal cell. Made from the same boxes and bars as everything else there.
    /// </summary>
    internal sealed partial class StoresPanel
    {
        /// <summary>One head from the side, lens to the edge of the panel: x, y of the middle, width, height, in the units of its box (164 x 100).</summary>
        private static readonly float[,] headBars =
        {
            { -53f, 3f, 4f, 24f }, { -28f, 3f, 40f, 30f }, { -3f, 3f, 6f, 22f }, { 4f, 3f, 4f, 22f }, { 11f, 3f, 4f, 22f },             // lens, head, fins
            { 24f, 3f, 14f, 8f }, { 36f, 3f, 8f, 26f }, { 57f, 3f, 30f, 8f },                                                     // axle, yoke, arm
        };

        /// <summary>A bar that gets shorter, on a faint one that stays.</summary>
        private sealed class Gauge
        {
            public GameObject Root;
            public RectTransform Fill;
            public Image[] Parts;
            public TextMeshProUGUI Name;
            public float Width;
            private float share = -1f;
            private Color painted;

            public void Show(float s, Color c)
            {
                s = Mathf.Round(Mathf.Clamp01(s) * 100f) / 100f;
                if (s != share) { share = s; Fill.sizeDelta = new Vector2(Width * s, Fill.sizeDelta.y); }
                if (c == painted) return;
                painted = c;
                foreach (Image i in Parts) i.color = c.WithAlpha(i.color.a);
                Name.color = c.WithAlpha(Name.color.a);
            }
        }

        private HelionBay helion;
        private Box headR, headL;
        private Gauge bank, cell;
        private readonly string[] headWords = new string[2];

        /// <summary>Apart from the rest: should it fail, the panel shows everything else as before.</summary>
        private void BuildHelion(Transform outerR, Transform innerR, Transform innerL, Transform outerL, Transform shared) => Guard.Run("stores_helion", () => MakeHelion(outerR, innerR, innerL, outerL, shared));

        private void MakeHelion(Transform outerR, Transform innerR, Transform innerL, Transform outerL, Transform shared)
        {
            headR = Make((RectTransform)outerR, (RectTransform)innerR, "Box_Combined_Helion", "HELION");
            headL = Make((RectTransform)innerL, (RectTransform)outerL, "Box_Combined_HelionL", "HELION");
            for (int i = 0; i < headBars.GetLength(0); i++)
            {
                headR.Bars.Add(Bar(headR.Root.transform, headBars[i, 0], headBars[i, 1], headBars[i, 2], headBars[i, 3]));
                headL.Bars.Add(Bar(headL.Root.transform, -headBars[i, 0], headBars[i, 1], headBars[i, 2], headBars[i, 3]));
            }
            // The shared box keeps its size, whatever the game gives it: everything in shares of that. It is small, 50 x 22 pixels of the display: two rows fit and no third. So the bars stand where the two words of the box stand for other loads.
            Vector2 size = ((RectTransform)shared).rect.size;
            bank = Make(shared, "BANK", .24f * size.y, size);
            cell = Make(shared, "CELL", -.22f * size.y, size);
        }

        private Gauge Make(Transform box, string name, float y, Vector2 size)
        {
            var g = new GameObject("helion_" + name, typeof(RectTransform)) { layer = box.gameObject.layer };
            var r = (RectTransform)g.transform;
            r.SetParent(box, false);
            r.anchorMin = r.anchorMax = r.pivot = new Vector2(.5f, .5f); r.anchoredPosition = new Vector2(0f, y); r.sizeDelta = size;
            float width = .44f * size.x, height = .18f * size.y, left = .01f * size.x;
            Image back = Bar(r, left + .5f * width, 0f, width, height), fill = Bar(r, left, 0f, width, height);
            back.color = back.color.WithAlpha(Gone);
            fill.rectTransform.pivot = new Vector2(0f, .5f); fill.rectTransform.anchoredPosition = new Vector2(left, 0f);
            TextMeshProUGUI t = Instantiate(sharedTitle, r, false);
            t.name = "Name"; t.text = name; t.alignment = TextAlignmentOptions.Center;
            t.rectTransform.anchorMin = t.rectTransform.anchorMax = t.rectTransform.pivot = new Vector2(.5f, .5f);
            t.rectTransform.anchoredPosition = new Vector2(-.24f * size.x, 0f);
            g.SetActive(false);
            return new Gauge { Root = g, Fill = fill.rectTransform, Parts = new[] { back, fill }, Name = t, Width = width };
        }

        private void RefreshHelion(Color good, Color bad)
        {
            for (int i = 0; i < 2; i++)
            {
                Box b = i == 0 ? headR : headL;
                string w = helion.WordOf(i);
                if (!ReferenceEquals(w, headWords[i])) { headWords[i] = w; b.Value.text = w; }
                b.Paint(w == "LOST" || w == "CHARGING" ? bad : good);
            }
            bank.Show(helion.Power.BankShare, helion.Power.Locked ? bad : good);
            cell.Show(helion.Power.CellShare, helion.Power.CellShare < .3f ? bad : good);
            Paint(holds, helion.Lost(0) && helion.Lost(1) ? bad : good);
        }

        private void LayHelion()
        {
            if (cell == null) { helion = null; return; }                 // cell is made last
            bool on = helion != null;
            headR.Root.SetActive(on); headL.Root.SetActive(on); bank.Root.SetActive(on); cell.Root.SetActive(on);
            sharedTitle.enabled = sharedValue.enabled = !on;
            headWords[0] = headWords[1] = null;
        }
    }
}
