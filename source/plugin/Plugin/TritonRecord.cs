using System;
using System.Collections.Generic;
using UnityEngine;

namespace QS46Vandal
{
    /// <summary>
    /// The server's own record of the Triton's bolts, for the hits that a joined player claims. The game's record refuses everything beyond 3,000 m, a fourth of what the Triton reaches, and lets through as many claims as one likes. Here every bolt pays for one hit.
    /// An entry is made when the signal "this station fires" goes up, and for every further bolt the clock counts; what is left in store when the signal falls is entered as well, for bolts that were not counted here. So no honest claim waits long, and more than was fired does not get through.
    /// The rule and its numbers were tried out beforehand between simulated machines. Of Unity only vectors, the tests run this very file.
    /// </summary>
    internal sealed class TritonRecord
    {
        /// <summary>s and m: the longest flight of a bolt is 4.1 s; a hit is claimed where the target is by then, so a little more than the reach</summary>
        private const double Keep = 5.0;
        private const float Reach = 11300f;
        /// <summary>Bolts that may be entered at once. After that no faster than they leave.</summary>
        private const double Store = 3.0;
        /// <summary>So many bolts are believed although our copy of the bank is empty: the copies of two machines are never quite the same.</summary>
        private const int Trust = 30;
        /// <summary>The hit is put on the target where it stands when the claim arrives. Beside the line it may lie this share of the way, and always so many m and so many s of the target's own speed.</summary>
        private const float Share = .175f, Beside = 100f, Behind = .4f;
        /// <summary>degrees between the bolt and the nose: 45 to the side and 25 up is what the heads can do, the rest is delay</summary>
        private const float Field = 70f;
        /// <summary>m/s and s: a claim cannot come much before the bolt can have been there. Early is that much: hits on a near and on a far target come in another order than their bolts left, so an entry also pays for a bolt that left a little later, and every time a head
        /// goes on to a target at another distance that adds up. It lets a changed game hit sooner, but not more often</summary>
        private const float Fastest = 3400f, Early = 2.5f;
        /// <summary>m/s and s: of the bolt. An entry that is older than the way to the hit takes, by more than Late, belongs to a bolt that is still on its way to something further off; older than Longest, to none</summary>
        private const double Speed = 3000.0, Late = .75, Longest = TritonFlight.End / Speed + Late;

        /// <summary>At: by the game's clock, how long it is kept. Left: by the clock on the wall, which goes on while the server stands still, when the bolt left.</summary>
        private struct Shot { public Vector3 From, Nose; public double At, Left; }
        private readonly List<Shot> shots = new List<Shot>(96);
        private double store = Store, storeAt, late, skipped;
        private int empty;

        // for the test call
        internal int Yes { get; private set; }
        internal int No { get; private set; }
        internal int Entries { get; private set; }
        internal int Left => shots.Count;

        /// <summary>One entry pays for one claim. It comes out of the store, and when that is empty out of what <see cref="Missed"/> has put beside it; missed: out of that only. gap: s between two bolts now; bank: kJ in our copy, before this bolt; from: of the lens, measured from Datum.origin. False = none was made, there were more than can have been fired.</summary>
        internal bool Enter(double now, double gap, double bank, Vector3 from, Vector3 nose, bool missed = false)
        {
            Prune(now);
            store = Math.Min(Store, store + (now - storeAt) / gap); storeAt = now;
            if ((missed ? late : store + late) < 1.0 - 1e-6) return false;
            empty = bank < TritonPower.Bolt ? empty + 1 : bank >= TritonPower.Free ? 0 : empty;
            if (empty > Trust) return false;
            shots.Add(new Shot { From = from, Nose = nose, At = now, Left = now + skipped - (missed || store < 1.0 - 1e-6 ? late * gap : 0.0) });
            if (missed) late -= 1.0;
            else { store -= 1.0; if (store < 0.0) { late = Math.Max(0.0, late + store); store = 0.0; } }      // the last pieces of both make one
            Entries++;
            return true;
        }

        /// <summary>
        /// The server stood still for longer than its clock goes on in one frame (.1 s), so many s more. The pilot's machine has fired on in that time, and nobody here has counted those bolts: they may be entered on top of the store.
        /// Only if "this station fires" was up in that time. More than fifteen for a real second does not come together this way either.
        /// </summary>
        internal void Missed(double seconds, double gap, bool fires) { skipped += seconds; if (fires) late += seconds / gap; }
        /// <summary>The signal is down: what is left over belongs to no bolt.</summary>
        internal void Even() => late = 0.0;

        private void Prune(double now)
        {
            int old = 0; while (old < shots.Count && now - shots[old].At > Keep) old++;
            if (old > 0) shots.RemoveRange(0, old);
        }

        /// <summary>
        /// Is there a bolt that can have made this hit? Then it is used up. The oldest first, but none that is much older than the way takes as long as there is another: the two heads may shoot at a near and at a far target, and the hits on the near one would use up the bolts
        /// that are still on their way to the other.
        /// hit: from Datum.origin; way: the bolt's own, as claimed; speed: of the target.
        /// </summary>
        internal bool Pays(double now, Vector3 hit, Vector3 way, float speed)
        {
            Prune(now);
            Vector3 line = way.normalized; int old = -1, pays = -1;
            for (int i = 0; i < shots.Count && pays < 0; i++)
            {
                Shot s = shots[i];
                float far = (hit - s.From).magnitude; double age = now + skipped - s.Left;
                if (far >= Reach || (s.From + line * far - hit).magnitude >= Mathf.Max(Share * far, Beside + Behind * speed) || Vector3.Angle(way, s.Nose) >= Field || age <= far / Fastest - Early) continue;
                if (age < far / Speed + Late || age > Longest) pays = i; else if (old < 0) old = i;
            }
            if (pays < 0) pays = old;
            if (pays < 0) return false;
            shots.RemoveAt(pays);
            Yes++;
            return true;
        }

        /// <summary>A claim that nothing has paid for in a whole second.</summary>
        internal void Refused() => No++;

        /// <summary>The aircraft has changed hands.</summary>
        internal void Clear() { shots.Clear(); store = Store; late = 0.0; empty = 0; }
    }
}
