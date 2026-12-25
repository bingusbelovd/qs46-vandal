using System;
using System.Collections.Generic;
using System.Linq;
using Cysharp.Threading.Tasks;
using HarmonyLib;
using NuclearOption.Networking;
using QS46Vandal.Runtime;
using UnityEngine;

namespace QS46Vandal
{
    /// <summary>
    /// The strip launcher of the Combined bay: rounds hang on a strip that slides through the hull and out of the left side, like the feed strip of a 1909 machine gun. First a track runs out with the strip on it;
    /// then the strip moves on by a third of a column for every round, stands still while the round slides off along its own nose, and moves again.
    ///
    /// Every round is a MountedMissile of the game, so station, ammunition, rearming, price and the messages between the machines are the game's. The game calls MountedMissile.Fire on every machine: on the
    /// shooter's at once, on the others by its own CmdLaunchMissile and RpcLaunchMissile. All that is replaced is what follows locally, MountedMissile.RailLaunch: wait, slide along the rail, and on the server
    /// spawn the missile. So each machine runs its own strip, and nothing has to be sent.
    ///
    /// Where the strip belongs follows from the first round that is still to go. Nothing else is remembered, so no copy can drift off. If this class fails, the game's own RailLaunch runs, and the rounds leave
    /// from inside the bay once the doors are open.
    /// </summary>
    internal sealed class StripLauncher : MonoBehaviour
    {
        private const float Close = .004f;          // m; counts as in place
        private const float Patience = 5f;          // s; a round waits at most so long for its turn and then leaves from where it is. Nothing should ever get there: it is for a door that cannot open
        /// <summary>
        /// s the doors are told to stay open while the strip is out. The strip moves with the frames, the doors count this down in physics steps, and in a hitch the game runs a tenth of a second of those before the next
        /// frame: with .1 the doors would begin to shut on the strip.
        /// </summary>
        private const float Keep = .5f, LetGo = .1f;

        /// <summary>A part that slides from one place to another in a given time, gently at both ends.</summary>
        private sealed class Slide
        {
            public Transform[] Bodies;
            public Vector3[] Rest, Axis;            // localPosition when stowed, way out in the frame of the parent
            public float At, To;                    // m
            private float from, start, time;

            public Slide(Transform root, Vector3 way, IEnumerable<Transform> bodies)
            {
                Bodies = bodies.Where(b => b != null).ToArray();
                Rest = Bodies.Select(b => b.localPosition).ToArray();
                Axis = Bodies.Select(b => b.parent.InverseTransformDirection(root.TransformDirection(way))).ToArray();
            }

            public bool Rests => At == To;

            public void Go(float to, float wait, float seconds, float now)
            {
                from = At; To = to; start = now + wait; time = Mathf.Max(seconds, .01f);
            }

            public void Step(float now)
            {
                if (At == To) return;
                float x = (now - start) / time;
                At = x >= 1f ? To : Mathf.Lerp(from, To, Mathf.SmoothStep(0f, 1f, x));
                for (int i = 0; i < Bodies.Length; i++) if (Bodies[i] != null) Bodies[i].localPosition = Rest[i] + Axis[i] * At;
            }
        }

        private sealed class Round
        {
            public MountedMissile Weapon;
            public Transform Body;
            public Vector3 Rest;
            public float Travel;                    // m of the strip at which this round is let go
            public bool There => Body != null && Body.gameObject.activeSelf && Weapon.GetAmmoLoaded() > 0;
        }

        private sealed class Shot
        {
            public Round Round;
            public Unit Owner, Target;
            public float Since, Slid;
        }

        /// <summary>Private members of the game. One that a game update renames throws at the first round, with its name, and the game's own launch takes over.</summary>
        private static class Stock
        {
            public static readonly AccessTools.FieldRef<Weapon, Hardpoint> Hardpoint = AccessTools.FieldRefAccess<Weapon, Hardpoint>(Game.Need(typeof(Weapon), "hardpoint"));
            public static readonly AccessTools.FieldRef<MountedMissile, float> RailLength = AccessTools.FieldRefAccess<MountedMissile, float>(Game.Need(typeof(MountedMissile), "railLength")),
                RailSpeed = AccessTools.FieldRefAccess<MountedMissile, float>(Game.Need(typeof(MountedMissile), "railSpeed"));
            public static readonly AccessTools.FieldRef<MountedMissile, AudioClip> Sound = AccessTools.FieldRefAccess<MountedMissile, AudioClip>(Game.Need(typeof(MountedMissile), "deploySound"));
            public static readonly Action<MountedMissile> PlaySound = AccessTools.MethodDelegate<Action<MountedMissile>>(AccessTools.Method(typeof(MountedMissile), "PlayLaunchSound") ?? throw new MissingMethodException("MountedMissile", "PlayLaunchSound"));
        }

        private StripSettings set;
        private Slide strip, track;
        private Transform[] wheels;                 // the star wheels on the track whose teeth stand in the strip's notches: one notch, 60 degrees
        private float turned;
        private Round[] rounds;                     // in the order in which the game fires them
        private readonly List<Shot> waiting = new List<Shot>();
        private Shot leaving;
        private float nextAt, holdUntil;
        private bool held;                          // test call "strip out"
        private bool kept;                          // the doors were told to wait for the strip and not yet to shut
        private Hardpoint hardpoint;
        private Aircraft craft;
        private SideDoors doors;
        private Action run;

        // ------------------------------------------------------------------------------------------------ set-up

        /// <summary>From Plugin.OnBundleReady: onto the prefabs, before the first aircraft exists.</summary>
        public static void Install()
        {
            foreach (WeaponMount m in ModAssets.Mounts)
            {
                if (m.prefab == null || m.prefab.GetComponent<StripSettings>() == null || m.prefab.GetComponent<StripLauncher>() != null) continue;
                m.prefab.AddComponent<StripLauncher>();
                if (m.sortWeapons) Log.Error("strip_order", "mount", m.jsonKey, "note", "sortWeapons must be off: the game would fire the rounds by their place and not by their priority");
            }
        }

        private void Awake()
        {
            enabled = false;                        // Update runs only while something moves
            run = Run;
            Guard.Run("strip_awake", () =>
            {
                set = GetComponent<StripSettings>();
                Vector3 way = set.slide.normalized;
                strip = new Slide(transform, way, set.strips);
                track = new Slide(transform, way, new[] { set.track });
                wheels = set.track == null ? new Transform[0] : set.track.GetComponentsInChildren<Transform>(true).Where(t => t.name.StartsWith("feed_", StringComparison.Ordinal)).ToArray();
                rounds = GetComponentsInChildren<MountedMissile>(true).OrderBy(w => w.priority)
                    .Select((w, i) => new Round { Weapon = w, Body = w.transform, Rest = w.transform.localPosition, Travel = set.firstTravel + i * set.stepTravel }).ToArray();
            });
        }

        /// <summary>Knows its aircraft and doors? The hangar's copy does too, but nothing fires there, so its strip never moves.</summary>
        private bool Attached()
        {
            if (craft != null) return true;
            if (rounds == null || rounds.Length == 0) return false;
            hardpoint = Stock.Hardpoint(rounds[0].Weapon);
            if (hardpoint == null || !(rounds[0].Weapon.attachedUnit is Aircraft a) || a == null) return false;
            doors = new SideDoors(hardpoint);
            craft = a;
            return true;
        }

        // ------------------------------------------------------------------------------------------------ what the game hands over

        /// <summary>The wait, the slide and the launch of one round. Runs on every machine, once per round, after Fire has taken the round off the station and opened the doors.</summary>
        [HarmonyPatch(typeof(MountedMissile), "RailLaunch")]
        private static class Launch
        {
            private static bool Prefix(MountedMissile __instance, Unit owner, Unit target, ref UniTask __result)
            {
                bool taken = false;
                Guard.Run("strip_queue", () =>
                {
                    StripLauncher strip = __instance.GetComponentInParent<StripLauncher>();
                    taken = strip != null && strip.Take(__instance, owner, target);
                });
                if (!taken) return true;
                __result = UniTask.CompletedTask;
                return false;
            }
        }

        /// <summary>
        /// A held trigger asks for a round every .2 s (WeaponInfo.fireInterval), the strip gives one every .3 s. Without this up to nine rounds would queue up and still leave after the trigger is let go.
        /// While it is held one may wait; the next is taken when that one leaves, so the pace stays the same. Every new pull counts, though, also while the strip is still coming out.
        /// A salvo over several marked targets does not ask here: the pilot ordered all of them.
        /// </summary>
        [HarmonyPatch(typeof(WeaponStation), nameof(WeaponStation.Ready))]
        private static class Trigger
        {
            private static void Postfix(WeaponStation __instance, ref bool __result)
            {
                if (!pulling || Busy.Count == 0 || !Busy.TryGetValue(__instance, out StripLauncher strip) || strip == null) return;
                bool held = Time.frameCount - strip.askedFrame <= 1 || Time.time - strip.asked < NewPull;          // asked every frame while the trigger is down
                strip.asked = Time.time;
                strip.askedFrame = Time.frameCount;
                if (held && !strip.owed) __result = false;
                else if (__result) strip.owed = false;
                else strip.owed = true;                                             // a new pull inside the game's own .2 s: it gets its round as soon as those are over
            }
        }
        /// <summary>Only the trigger counts as a pull. Displays, other mods and the test harness may ask Ready() too, and must neither use up a pull nor keep one alive.</summary>
        [HarmonyPatch(typeof(WeaponManager), nameof(WeaponManager.Fire))]
        private static class Pull
        {
            private static void Prefix() => pulling = true;
            private static void Finalizer() => pulling = false;
        }
        private static bool pulling;
        private const float NewPull = .045f;                                        // s; a frame without a question means the trigger was let go, this covers only callers in physics steps
        /// <summary>stations with a round that waits for the strip</summary>
        private static readonly Dictionary<WeaponStation, StripLauncher> Busy = new Dictionary<WeaponStation, StripLauncher>();
        private WeaponStation mine;
        private float asked;
        private int askedFrame;
        private bool owed;

        private void Queue(bool full)
        {
            if (full && mine == null) mine = craft.weaponStations.FirstOrDefault(s => s != null && s.Weapons.Contains(rounds[0].Weapon));
            if (mine == null) return;
            if (!full) { Busy.Remove(mine); return; }
            if (Busy.ContainsKey(mine)) return;
            Busy.Add(mine, this);
            asked = Time.time;
            askedFrame = Time.frameCount;
            owed = false;
        }

        private void OnDestroy() { if (!ReferenceEquals(mine, null)) Busy.Remove(mine); }

        private bool Take(MountedMissile weapon, Unit owner, Unit target)
        {
            Round round = rounds?.FirstOrDefault(r => r.Weapon == weapon);
            if (round == null || owner == null || !Attached() || Stock.RailLength == null) return false;        // the last one: finds out about a renamed field before the round is ours
            waiting.Add(new Shot { Round = round, Owner = owner, Target = target, Since = Time.time });
            Queue(true);
            enabled = true;
            return true;
        }

        // ------------------------------------------------------------------------------------------------ every frame while something moves

        private void Update()
        {
            if (Time.deltaTime > 0f) Guard.Run("strip_run", run);
        }

        private void Run()
        {
            if (!Attached()) { enabled = false; return; }
            float now = Time.time;
            if (craft.disabled || hardpoint.part == null || hardpoint.part.IsDetached()) { Drop(); return; }

            if (leaving != null && Off(leaving, Time.deltaTime))
            {
                Shot s = leaving;
                leaving = null;
                holdUntil = now + set.hold;
                Leave(s);
            }

            bool busy = waiting.Count > 0 || leaving != null || held || (now < holdUntil && !SideDoors.Grounded(craft));
            if (busy || strip.At > set.closeShare * set.firstTravel) { doors.Hold(Keep); kept = true; }
            else if (kept) { doors.Hold(LetGo); kept = false; }                     // the last centimetres need no open doors, so they start to close before the strip is home
            if (!busy && strip.At <= Close && track.At <= Close && strip.Rests && track.Rests) { enabled = false; return; }      // stowed; the doors are closing already

            if (leaving == null)                                                    // stands still while a round slides off it
            {
                if (busy) Out(now); else In(now);
                strip.Step(now);
                track.Step(now);
                float turn = 60f * (strip.At - track.At) / Mathf.Max(set.stepTravel, .001f);
                if (turn != turned) { turned = turn; foreach (Transform w in wheels) if (w != null) w.localRotation = Quaternion.Euler(0f, turn, 0f); }
            }
            if (waiting.Count == 0 || leaving != null || now < nextAt) return;
            Shot next = waiting[0];
            bool late = now - Mathf.Max(next.Since, nextAt) > Patience;
            if (!late && !(strip.Rests && track.Rests && Mathf.Abs(strip.At - next.Round.Travel) < Close && doors.Open)) return;
            if (late) Log.Warn("strip_late", "round", next.Round.Weapon.priority, "waited", now - next.Since, "doors", doors, "at", strip.At, "goal", next.Round.Travel);
            waiting.RemoveAt(0);
            if (waiting.Count == 0) Queue(false);
            leaving = next;
            nextAt = now + set.interval;
            if (Stock.Sound(next.Round.Weapon) != null) Stock.PlaySound(next.Round.Weapon);
        }

        /// <summary>The rounds that were fired come first and in their order, then the next one that is still loaded. All gone: the strip stays where the last one left it.</summary>
        private float Goal()
        {
            if (waiting.Count > 0) return waiting[0].Round.Travel;
            foreach (Round r in rounds) if (r.There) return r.Travel;
            return strip.To > 0f ? strip.To : rounds[rounds.Length - 1].Travel;
        }

        private void Out(float now)
        {
            float goal = Goal();
            if (strip.To == goal && track.To == set.trackTravel) return;
            if (!doors.AsAfter(set.doorLead)) return;                               // whatever still runs in may do so meanwhile
            float seconds = Seconds(goal - strip.At);
            if (track.To != set.trackTravel) track.Go(set.trackTravel, 0f, TrackSeconds(goal), now);
            strip.Go(goal, 0f, Mathf.Max(seconds, set.outTime * Mathf.Clamp01((goal - strip.At) / set.firstTravel)), now);
        }

        /// <summary>The way out backwards: both arrive together, so the track starts later when the strip has far to go.</summary>
        private void In(float now)
        {
            if (strip.To == 0f && track.To == 0f) return;
            float seconds = Mathf.Max(Seconds(strip.At), set.outTime * Mathf.Clamp01(strip.At / set.firstTravel)), rail = Mathf.Min(TrackSeconds(strip.At), seconds);
            strip.Go(0f, 0f, seconds, now);
            track.Go(0f, seconds - rail, Mathf.Max(rail, .2f), now);
        }

        /// <summary>How long the strip takes for so many metres: never faster than 'speed', never harder than 'accel' (a smooth step has 1.5 times the mean speed in the middle and 6 x way / time2 at the ends).</summary>
        private float Seconds(float way) => Mathf.Max(1.5f * Mathf.Abs(way) / Mathf.Max(set.speed, .1f), Mathf.Sqrt(6f * Mathf.Abs(way) / Mathf.Max(set.accel, .1f)));

        /// <summary>.60 s with the strip at the first round, .75 s with it all the way out: the times of the space checks.</summary>
        private float TrackSeconds(float strip) =>
            set.outTime * Mathf.Lerp(1f, 1.25f, Mathf.InverseLerp(set.firstTravel, set.firstTravel + Mathf.Max(set.stepTravel * (rounds.Length - 1), .001f), strip));

        /// <summary>Along the round's own nose, as the game's rails with direction Forward. True when it is off the rail.</summary>
        private static bool Off(Shot s, float dt)
        {
            MountedMissile w = s.Round.Weapon;
            float length = Stock.RailLength(w);
            s.Slid = Mathf.Min(s.Slid + Stock.RailSpeed(w) * dt, length);
            s.Round.Body.localPosition = s.Round.Rest + s.Round.Body.localRotation * Vector3.forward * s.Slid;
            return s.Slid >= length;
        }

        /// <summary>As the end of MountedMissile.RailLaunch: the server spawns the missile and books its price, everybody takes the picture away.</summary>
        private void Leave(Shot s)
        {
            MountedMissile w = s.Round.Weapon;
            Transform t = s.Round.Body;
            Vector3 position = t.position;
            Quaternion rotation = t.rotation;
            t.localPosition = s.Round.Rest;
            if (w.GetAmmoLoaded() == 0) t.gameObject.SetActive(false);              // 1 = rearmed while it waited: the new round lies in its place already
            if (s.Owner != null && s.Owner.IsServer)
            {
                Vector3 velocity = s.Owner.rb.GetPointVelocity(position) + rotation * Vector3.forward * Stock.RailSpeed(w);
                NetworkSceneSingleton<Spawner>.i.SpawnMissile(w.info.weaponPrefab, position, rotation, velocity, s.Target != null ? s.Target : null, s.Owner);
                if (s.Owner.NetworkHQ != null) s.Owner.NetworkHQ.missionStatsTracker.MunitionCost(s.Owner, w.info.costPerRound);
            }
            Log.Event("strip_shot", "unit", craft.persistentID.Id, "round", w.priority, "travel", strip.At, "took", Time.time - s.Since, "waiting", waiting.Count, "left", rounds.Count(r => r.There));
        }

        /// <summary>The aircraft is gone: rounds that waited for their turn never launch, and one that was sliding off is taken away, or it would hang in the air before the wreck. A strip that hangs outside stays there, and the doors do not close through it.</summary>
        private void Drop()
        {
            Log.Event("strip_drop", "unit", craft.persistentID.Id, "waiting", waiting.Count, "out", strip.At);
            waiting.Clear();
            Queue(false);
            if (leaving != null && leaving.Round.Body != null)
            {
                leaving.Round.Body.localPosition = leaving.Round.Rest;
                leaving.Round.Body.gameObject.SetActive(false);
            }
            leaving = null;
            held = false;
            if (strip.At > Close || track.At > Close) doors.Hold(600f);
            enabled = false;
        }

        // ------------------------------------------------------------------------------------------------ test calls, cockpit

        /// <summary>For the stores panel: is the round with this number (in firing order) still on the strip?</summary>
        public bool Loaded(int i) => rounds != null && i < rounds.Length && rounds[i].There;
        public int Count => rounds != null ? rounds.Length : 0;

        /// <summary>For Plugin.TestCall. out: true holds the strip outside for pictures, also on the ground; false lets it in again; null only describes.</summary>
        public static string Test(Aircraft craft, bool? hold)
        {
            StripLauncher s = craft != null ? craft.GetComponentInChildren<StripLauncher>(true) : null;
            if (s == null) return "no strip launcher on board";
            if (!s.Attached()) return "strip launcher not ready";
            if (hold.HasValue) { s.held = hold.Value; s.enabled = true; }
            return FormattableString.Invariant($"strip rounds={s.rounds.Length} loaded={s.rounds.Count(r => r.There)} waiting={s.waiting.Count} leaving={(s.leaving != null ? 1 : 0)} at={s.strip.At:0.000} goal={s.strip.To:0.000} track={s.track.At:0.000} doors={s.doors} open={(s.doors.Open ? 1 : 0)} held={(s.held ? 1 : 0)} moving={(s.enabled ? 1 : 0)}");
        }
    }
}
