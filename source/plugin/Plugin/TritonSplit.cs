using System.Collections.Generic;

namespace QS46Vandal
{
    /// <summary>
    /// Which locked target each of the two heads shoots at, when the pilot has locked more than one. Two targets that can be reached: one for each head. Only one: both take it. Of several, those that were locked first; and a head keeps what it has until that is destroyed, let go
    /// or out of its reach for a moment, so nothing swaps to and fro while the aircraft turns. Every machine works this out by itself from the list that the game sends round.
    /// Nothing of Unity in here, the tests run this very file.
    /// </summary>
    internal sealed class TritonSplit
    {
        /// <summary>One locked target. Metres: to where the bolt would meet it. Right, Left: so many degrees it lies inside the field of the right and of the left head, below 0 outside. Yaw: degrees to the right of the nose.</summary>
        internal struct Lock { public object Unit; public bool Alive, Known; public float Metres, Right, Left, Yaw; }

        /// <summary>s: so long a head stays with a target that nobody reaches, or only the other head, which has a good one already. That one fires its bolts meanwhile</summary>
        private const double Patience = .5;
        /// <summary>degrees: so far inside its field a target must lie before a head takes it</summary>
        private const float Well = 2f;

        private readonly object[] has = new object[2];
        private readonly double[] reached = new double[2];              // when the head could last reach what it has

        internal object Right => has[0];
        internal object Left => has[1];

        /// <summary>One target, or none: both heads have the same.</summary>
        internal void Both(object unit) { has[0] = has[1] = unit; reached[0] = reached[1] = -9.0; }

        private static bool Can(Lock k) => k.Alive && k.Known && k.Metres <= TritonFlight.End;
        private static float Inside(Lock k, int side) => side == 0 ? k.Right : k.Left;
        private bool Keeps(Lock k, int side, double now) => k.Alive && ReferenceEquals(k.Unit, has[side]) && now - reached[side] <= Patience && now >= reached[side];
        private bool May(Lock k, int side, double now) => Keeps(k, side, now) || Can(k) && Inside(k, side) >= Well;

        /// <summary>In every step. locks: in the order in which they were locked. False: none of them can be reached, and the heads have nothing from here.</summary>
        internal bool Choose(double now, List<Lock> locks)
        {
            foreach (Lock k in locks)
                for (int side = 0; side < 2; side++) if (ReferenceEquals(k.Unit, has[side]) && Can(k) && Inside(k, side) >= 0f) reached[side] = now;

            int right = -1, left = -1; long least = long.MaxValue;
            for (int r = 0; r < locks.Count; r++)
            {
                if (!May(locks[r], 0, now)) continue;
                for (int l = 0; l < locks.Count; l++)
                {
                    if (ReferenceEquals(locks[r].Unit, locks[l].Unit) || !May(locks[l], 1, now)) continue;
                    // the fewest changes, and no waiting for a target that has gone over to the other head's side; then who was locked first; then no crossing: the one further right for the right head
                    long cost = (New(locks[r], 0) + New(locks[l], 1) + Over(locks[r], 0) + Over(locks[l], 1)) * 1000000L + (r < l ? r * 1000L + l : l * 1000L + r) * 2L + (locks[r].Yaw < locks[l].Yaw ? 1L : 0L);
                    if (cost < least) { least = cost; right = r; left = l; }
                }
            }
            for (int i = 0; right < 0 && i < locks.Count; i++)          // no two: one for both. First the one that a head has already and still reaches: the other one joins it
            {
                Lock k = locks[i];
                if (!Keeps(k, 0, now) && !Keeps(k, 1, now) && !(Can(k) && (k.Right >= 0f || k.Left >= 0f))) continue;
                long cost = (New(k, 0) == 0 && May(k, 0, now) || New(k, 1) == 0 && May(k, 1, now) ? 0L : 1000L) + i;
                if (cost < least) { least = cost; left = i; }
            }
            if (left < 0) { Both(null); return false; }
            if (right < 0) right = left;
            Take(0, locks[right], now); Take(1, locks[left], now);
            return true;
        }

        private int New(Lock k, int side) => ReferenceEquals(k.Unit, has[side]) ? 0 : 1;
        private static int Over(Lock k, int side) => Inside(k, side) < 0f && Inside(k, 1 - side) >= Well ? 1 : 0;

        private void Take(int side, Lock k, double now)
        {
            if (ReferenceEquals(k.Unit, has[side])) return;
            has[side] = k.Unit; reached[side] = Can(k) && Inside(k, side) >= 0f ? now : -9.0;
        }
    }
}
