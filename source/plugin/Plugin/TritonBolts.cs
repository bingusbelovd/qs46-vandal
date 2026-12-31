using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace QS46Vandal
{
    /// <summary>
    /// How the Triton's bolts fly and hit: they are bullets of the game (BulletSim), without drop and drag, in another colour. The machine that flies finds the hit, the server does the damage, everybody else only draws; all of that is the game's.
    /// What is ours: every bolt ends after 11,111 m (<see cref="TritonFlight"/>), none bounces off, the line of light ends where it has hit, and the flash there is blue. And it begins at the window: see <see cref="Hold"/>.
    /// One for each aircraft, but not on it: bolts that are on their way when the aircraft is lost fly on.
    /// </summary>
    [DefaultExecutionOrder(60)]      // after BulletSim (0) and TritonLaser (51) of the same step. A bullet that is over is taken out by the game in its next step, so everyone is seen here once more
    internal sealed class TritonBolts : MonoBehaviour
    {
        /// <summary>m/s to any side at most, as BulletSim takes it, times 1.2. The twin guns have 1.2 at a third of the speed.</summary>
        private const float Spread = 4.5f;
        /// <summary>
        /// Emission of the tracer: as bright as that of the twin guns. The middle of the line is white at any such strength, the colour is in its rim and glow; against the first one (20, 62, 150) there is less red and more blue in them, by day and at night, and the line is no darker.
        /// Size is the game's tracerSize; .8 if a bolt reads as a ball from behind. Both can be set by test call.
        /// </summary>
        internal static Color Colour = new Color(10f, 70f, 230f, 1f);
        internal static float Size = 1.2f;
        /// <summary>
        /// The game's tracer is dark at its ends: seen from behind its light begins at .010 of the length, has a quarter of its strength at .019 and all of it at .034. What lies on the outlet is the quarter, bright enough to be white; at 50 m that is .95 m from the rear end, and the faint tip
        /// before it, .45 m, is inside the head, which reaches .7 m back.
        /// </summary>
        internal const float Tail = .019f;
        /// <summary>For a line longer than usual: where its light begins, in lengths, and how far the head reaches back from its window, m. That much of the faint tip can hide in it.</summary>
        private const float Dark = .010f, Behind = .7f;
        /// <summary>The splash in water, that of the stand-in Gun. From TritonBay.Install.</summary>
        internal static GameObject Splash;

        /// <summary>Private members of the game, apart, so that a renamed one throws inside Guard.Run, with its name.</summary>
        private static class Stock
        {
            public static readonly AccessTools.FieldRef<BulletSim, List<BulletSim.Bullet>> Bullets = AccessTools.FieldRefAccess<BulletSim, List<BulletSim.Bullet>>(Game.Need(typeof(BulletSim), "bullets"));
            public static readonly AccessTools.FieldRef<Gun, GameObject[]> Effects = AccessTools.FieldRefAccess<Gun, GameObject[]>(Game.Need(typeof(Gun), "<ImpactEffectsPrefabs>k__BackingField"));
        }

        /// <summary>Reads the private names once, before the first aircraft: a renamed one keeps the Triton out of the bay and does not wait for the first shot.</summary>
        internal static void Check() { if (Stock.Bullets == null || Stock.Effects == null) throw new MissingFieldException("BulletSim.bullets, Gun.ImpactEffectsPrefabs"); }

        private sealed class Flight
        {
            public BulletSim.Bullet Bullet;
            public GlobalPosition From;
            public Vector3 Way;                               // m/s, never changes
            public int Looks, Most;                          // how often the game has looked for a hit; and how often it will at most
            public bool Fresh;
            public Transform Outlet;
            public double Seen = -1.0;                       // the last step before the first picture that showed it; see Hold
            public BulletSim.TracerView Kept;                // its line, taken over from the game because it has hit before anybody saw it. Only while it is in leaving: Drop gives it back
        }

        private readonly List<Flight> flights = new List<Flight>(256);
        private readonly List<Flight> leaving = new List<Flight>(4);          // still at the window, see Hold
        private readonly TritonFlash flash = new TritonFlash();
        private Action step, hold;
        private Aircraft craft;
        private WeaponInfo info;
        private Gun carrier;
        private BulletSim sim;
        private Transform beyond;                            // see Begin
        private const float Near = 20f;                      // m, farther than any point of our propellers from a window
        private bool local, over;                            // local: the present sim finds hits
        private double looked;                               // when Hold ran last

        // for the test calls
        internal int Fired { get; private set; }
        internal int Hits { get; private set; }
        internal int Faded { get; private set; }
        internal int Held { get; private set; }              // kept back, our own aircraft was in the way
        internal int Through { get; private set; }           // begun behind our own propeller, see Begin
        internal float LastEnd { get; private set; }         // m from the outlet to the end of the last bolt that met nothing
        internal float LastHit { get; private set; }         // m to the last hit
        internal int Flying => flights.Count;
        internal TritonFlash Flash => flash;

        internal static TritonBolts Make(Aircraft craft, WeaponInfo info)
        {
            var g = new GameObject("triton_bolts");
            g.transform.SetParent(Datum.origin, false);
            TritonBolts b = g.AddComponent<TritonBolts>();
            b.craft = craft; b.info = info; b.step = b.Step; b.hold = b.Hold; b.looked = Time.fixedTimeAsDouble;
            return b;
        }

        /// <summary>No more bolts come from this aircraft. What still flies goes on to its end.</summary>
        internal void Finish() => over = true;

        /// <summary>
        /// A stock Gun that never wakes, because the thing it sits on is never active: BulletSim takes the weapon's data and the effects of a hit from it. Those on ground, concrete and armor are ours and stay empty here; the splash is the game's.
        /// </summary>
        private void Ready()
        {
            if (carrier == null)
            {
                var g = new GameObject("triton_data"); g.SetActive(false);
                g.transform.SetParent(transform, false);
                carrier = g.AddComponent<Gun>();
                carrier.info = info; carrier.attachedUnit = craft;
                Stock.Effects(carrier) = new GameObject[] { null, null, null, Splash, null };
            }
            if (sim != null && local == craft.LocalSim) return;                              // it takes itself away after 25 s without a bullet; and who finds the hits is settled when it is made
            local = craft.LocalSim;
            sim = BulletSim.Create(craft, carrier, null);
        }

        /// <summary>
        /// One bolt, from an outlet along the lens' own line: it is a gun, one aims it. The game's law for the spread, but added here, because the length is fitted to the speed afterwards. False: kept back, and nothing is to be seen or heard of it.
        /// </summary>
        internal bool Fire(Transform outlet, Vector3 line, int side)
        {
            if (Own(outlet.position, line)) { Held++; return false; }
            Vector3 way = line * info.muzzleVelocity + (craft.rb != null ? craft.rb.linearVelocity : Vector3.zero) + UnityEngine.Random.insideUnitSphere.normalized * UnityEngine.Random.Range(0f, 1.2f * Spread);
            flash.Shot(outlet, side);
            TritonFlight.Fit(way.magnitude, out float scale, out float timer, out int looks);
            way *= scale;
            Ready();
            Transform start = Begin(outlet, way.normalized);
            GlobalPosition from = start.position.ToGlobalPosition();
            sim.AddBullet(start, way, 0f, timer, true, Size, Colour, 0f, null);             // looks once at once
            List<BulletSim.Bullet> all = Stock.Bullets(sim);
            var f = new Flight { Bullet = all[all.Count - 1], From = from, Way = way, Looks = 1, Most = looks, Fresh = true, Outlet = outlet };
            flights.Add(f); leaving.Add(f);
            Fired++;
            return true;
        }

        /// <summary>
        /// Where the bolt begins. In slow flight, the nacelles half way, our own propeller turns between the window and a target far to the side. The game has a disc there that stops every bullet and is no part that could be hit.
        /// The gun fires between the blades: the bolt begins where its line comes out of the disc, some metres on.
        /// </summary>
        private Transform Begin(Transform outlet, Vector3 way)
        {
            float past = 0f; Conversion c = Conversion.Of(craft);
            if (c != null)
                foreach (RotorUnit r in c.Rotors)
                {
                    Collider disc = r.Prop != null ? Game.PropDisc(r.Prop) : null;
                    if (disc != null && disc.enabled && disc.Raycast(new Ray(outlet.position + way * Near, -way), out RaycastHit back, Near)) past = Mathf.Max(past, Near - back.distance + .05f);       // seen from the far side
                }
            if (past <= 0f) return outlet;
            if (beyond == null) { beyond = new GameObject("triton_beyond").transform; beyond.SetParent(transform, false); }
            beyond.SetPositionAndRotation(outlet.position + way * past, outlet.rotation);
            Through++;
            return beyond;
        }

        /// <summary>A bolt is settled two steps before it leaves. Should a wing have come before the head since, it is kept back. Asked by the machine that finds the hits only.</summary>
        private bool Own(Vector3 from, Vector3 line)
        {
            if (!craft.LocalSim || !Physics.Raycast(from, line, out RaycastHit hit, TritonBay.Hull, ~(int)PhysicsLayers.ExclusionZonesMask, QueryTriggerInteraction.Ignore)) return false;
            IDamageable d = hit.collider.GetComponent<IDamageable>();
            return d != null ? ReferenceEquals(d.GetUnit(), craft) : hit.collider.transform.IsChildOf(craft.transform);
        }

        private void FixedUpdate() => Guard.Run("triton_bolts", step);

        private void Step()
        {
            float dt = Time.fixedDeltaTime;
            if (Time.fixedTimeAsDouble > looked + 1.0) while (leaving.Count > 0) Drop(leaving.Count - 1);          // Hold does not run any more, an error has switched it off: no line stays in the air for it
            for (int i = flights.Count - 1; i >= 0; i--)
            {
                Flight f = flights[i]; BulletSim.Bullet b = f.Bullet;
                if (f.Fresh) f.Fresh = false; else f.Looks++;
                if (b.active && !b.impacted) { if (f.Looks > f.Most + 5) flights.RemoveAt(i); continue; }                // the second: its sim is gone, nobody moves it any more
                flights.RemoveAt(i);
                Vector3 start = (f.From + f.Way * ((f.Looks - 1) * dt)).ToLocalPosition();
                if (b.impacted)
                {
                    b.active = false;                                                       // light does not bounce off
                    Vector3 at = b.position.ToLocalPosition();
                    Draw(b, start, at);
                    b.velocity = Vector3.zero;                                              // in slow motion the game moves the line on with it
                    if (f.Seen < 0.0 && b.tracer != null && leaving.Contains(f)) { f.Kept = b.tracer; b.tracer = null; }       // the game puts the line away in its next step, which can be before the next picture. Not in leaving: its outlet was gone before anybody saw it, and nobody would give the line back
                    Hits++; LastHit = (b.position - f.From).magnitude;
                    if (b.position.y > .3f) flash.Hit(at, f.Way);                           // on water the game has drawn its own splash
                }
                else
                {
                    GlobalPosition end = b.position + f.Way * (1.5f * dt);                  // so far its last look has gone
                    Draw(b, start, end.ToLocalPosition());
                    Faded++; LastEnd = (end - f.From).magnitude;
                    flash.Fade(end.ToLocalPosition(), f.Way);
                }
            }
            if (over && flights.Count == 0 && leaving.Count == 0) Destroy(gameObject);
        }

        private void LateUpdate() => Guard.Run("triton_bolts_hold", hold);

        /// <summary>
        /// Every frame, after everything has moved. The game puts a tracer where the muzzle was in the physics step and leaves it there until the next one. The aircraft is drawn elsewhere: between two steps on the machine that flies it, a whole step further on all others. At 119 m/s that is up to 2 m,
        /// so the line would begin behind the head or before it, as it happens. Until the first step after the first picture of it the line hangs at the outlet as it is drawn now, also if several steps fall into one picture: below 60 pictures/s it would else be seen for the first time
        /// 50 or 100 m on, and at 30 that goes for a whole burst. Only the picture: the bullet itself, and what it hits, stays where the step has put it.
        /// In slow motion the game moves the line on in every frame, and it is seen leaving; that stays.
        /// </summary>
        private void Hold()
        {
            flash.Show();
            double now = Time.fixedTimeAsDouble;
            for (int i = leaving.Count - 1; i >= 0; i--)
            {
                Flight f = leaving[i];
                BulletSim.TracerView line = f.Kept != null ? f.Kept : f.Bullet.tracer;
                if (f.Seen >= 0.0 && f.Seen != now || line == null || f.Outlet == null) { Drop(i); continue; }
                f.Seen = now;
                if (Time.timeScale < 1f) continue;
                Transform t = line.transform; Vector3 from = f.Outlet.position, s = t.localScale;
                s.x = s.y = Wide(from);                                                     // the game makes it wider with every step
                if (f.Bullet.impacted)                                                      // it has hit already: the other end stays there
                {
                    Vector3 way = f.Bullet.position.ToLocalPosition() - from;
                    if (Vector3.Dot(way, f.Way) <= 0f) continue;
                    t.rotation = Quaternion.LookRotation(way);
                    float far = way.magnitude; s.z = Mathf.Max(Mathf.Min(far / (1f - Tail), (far + Behind) / (1f - Dark)), .01f);
                }
                t.localScale = s;
                t.position = from - t.forward * Mathf.Min(Tail * s.z, Dark * s.z + Behind);
            }
            looked = now;
        }

        /// <summary>This bolt has left the window. A line that was taken over goes back to the game, once and here only. When a mission ends all lines go with its world, as the game's own do.</summary>
        private void Drop(int i)
        {
            BulletSim.TracerView line = leaving[i].Kept;
            leaving[i].Kept = null; leaving.RemoveAt(i);
            if (line != null) BulletSim.ReleaseTracer(line);
        }

        /// <summary>The last piece of the line of light. The game leaves it where it was a step before, and at the first step 3 km long.</summary>
        private static void Draw(BulletSim.Bullet b, Vector3 from, Vector3 to)
        {
            if (b.tracer == null) return;
            Transform t = b.tracer.transform; Vector3 way = to - from; float length = way.magnitude;
            float wide = Wide(from);
            t.position = from;
            if (length > .01f) t.rotation = Quaternion.LookRotation(way);
            t.localScale = new Vector3(wide, wide, Mathf.Max(length, .01f));
        }

        /// <summary>The game's own law: how wide a tracer is that begins there, m.</summary>
        private static float Wide(Vector3 from)
        {
            CameraStateManager camera = SceneSingleton<CameraStateManager>.i; Camera eye = Camera.main;
            return Size * .45f + (camera != null ? Mathf.Sqrt((from - camera.transform.position).magnitude) : 0f) * .002f * (eye != null ? eye.fieldOfView : 60f);
        }

        private void OnDestroy() => flash.Destroy();
    }
}
