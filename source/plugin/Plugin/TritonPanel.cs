using UnityEngine;

namespace QS46Vandal
{
    /// <summary>The Triton on the stores panel, laid out as the Helion (HelionPanel.cs): a box with a head on each side, and between them bank and cell. Only one of the two can be in the bay.</summary>
    internal sealed partial class StoresPanel
    {
        /// <summary>One head from the front, as it hangs under its arm; the arm goes to the middle of the panel: x, y of the middle, width, height, in the units of its box (164 x 100). Two units are one pixel of the display and the box's middle lies on half a pixel: edges on odd numbers are sharp.</summary>
        private static readonly float[,] tritonBars =
        {
            { 37f, 18f, 72f, 6f }, { -8f, 19f, 18f, 12f }, { -8f, 11f, 10f, 4f },                                                 // arm, bearing, neck
            { -8f, 7f, 18f, 4f }, { -19f, -6f, 4f, 22f }, { 3f, -6f, 4f, 22f }, { -8f, -19f, 18f, 4f },                             // housing: top, sides, bottom, the corners left open
            { -8f, -6f, 10f, 14f }, { -8f, -6f, 6f, 18f },                                                                        // the tall oval window
        };

        private TritonBay triton;
        private Box tritonR, tritonL;
        private Gauge tritonBank, tritonCell;
        private readonly string[] tritonWords = new string[2], tritonTitles = new string[2];

        /// <summary>Apart from the rest: should it fail, the panel shows everything else as before.</summary>
        private void BuildTriton(Transform outerR, Transform innerR, Transform innerL, Transform outerL, Transform shared) => Guard.Run("stores_triton", () =>
        {
            tritonR = Make((RectTransform)outerR, (RectTransform)innerR, "Box_Combined_Triton", "TRITON");
            tritonL = Make((RectTransform)innerL, (RectTransform)outerL, "Box_Combined_TritonL", "TRITON");
            for (int i = 0; i < tritonBars.GetLength(0); i++)
            {
                tritonR.Bars.Add(Bar(tritonR.Root.transform, tritonBars[i, 0], tritonBars[i, 1], tritonBars[i, 2], tritonBars[i, 3]));
                tritonL.Bars.Add(Bar(tritonL.Root.transform, -tritonBars[i, 0], tritonBars[i, 1], tritonBars[i, 2], tritonBars[i, 3]));
            }
            Vector2 size = ((RectTransform)shared).rect.size;
            tritonBank = Make(shared, "BANK", .24f * size.y, size);
            tritonCell = Make(shared, "CELL", -.22f * size.y, size);
        });

        private void RefreshTriton(Color good, Color bad)
        {
            for (int i = 0; i < 2; i++)
            {
                Box b = i == 0 ? tritonR : tritonL;
                string w = triton.WordOf(i);
                if (!ReferenceEquals(w, tritonWords[i])) { tritonWords[i] = w; b.Value.text = w; }
                string t = triton.TargetOf(i) ?? "TRITON";                 // which head has which target
                if (!ReferenceEquals(t, tritonTitles[i])) { tritonTitles[i] = t; b.Title.text = t; }
                b.Paint(w == "LOST" || w == "CHARGING" ? bad : good);
            }
            tritonBank.Show(triton.Power.BankShare, triton.Power.Locked ? bad : good);
            tritonCell.Show(triton.Power.CellShare, triton.Power.CellShare < .3f ? bad : good);
            Paint(holds, triton.Lost(0) && triton.Lost(1) ? bad : good);
        }

        /// <summary>After LayHelion, which has shown the two words of the shared box or hidden them.</summary>
        private void LayTriton()
        {
            if (tritonCell == null) { triton = null; return; }           // made last
            bool on = triton != null;
            tritonR.Root.SetActive(on); tritonL.Root.SetActive(on); tritonBank.Root.SetActive(on); tritonCell.Root.SetActive(on);
            if (on) sharedTitle.enabled = sharedValue.enabled = false;
            tritonWords[0] = tritonWords[1] = tritonTitles[0] = tritonTitles[1] = null;
        }
    }
}
