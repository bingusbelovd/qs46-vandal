using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace QS46Vandal
{
    /// <summary>
    /// The jet of one nacelle and the motor beside it. The jet has inputs of its own, so that the lever can mean rotor pull and jet thrust at different times. An idling jet
    /// pushes exactly 0 N because its loss is set above its thrust.
    /// The three engines of the loadout are one and the same Turbofan with other numbers (<see cref="Fit"/>); the burner is the game's own, which gives thrust, fuel, heat and the lever's range on every machine by itself.
    /// Its flame and sound are not used, those are ours (NozzleRig, Plume, BurnerSounds).
    /// </summary>
    internal sealed class JetUnit
    {
        /// <summary>Private members of the game that only the engines need, apart from Game: should one be renamed, the aircraft still flies as before, on the standard engines.</summary>
        private static class Stock
        {
            public static readonly AccessTools.FieldRef<Turbofan, JetNozzle[]> Nozzles = AccessTools.FieldRefAccess<Turbofan, JetNozzle[]>(Game.Need(typeof(Turbofan), "nozzles"));
            public static readonly AccessTools.FieldRef<Turbofan, bool> Works = AccessTools.FieldRefAccess<Turbofan, bool>(Game.Need(typeof(Turbofan), "operable"));
            public static readonly AccessTools.FieldRef<Turbofan, float> Condition = AccessTools.FieldRefAccess<Turbofan, float>(Game.Need(typeof(Turbofan), "condition"));
            public static readonly AccessTools.FieldRef<Turbofan, Vector2> Remap = AccessTools.FieldRefAccess<Turbofan, Vector2>(Game.Need(typeof(Turbofan), "throttleRemap"));
            public static readonly AccessTools.FieldRef<Turbofan, AnimationCurve> ByHeight = AccessTools.FieldRefAccess<Turbofan, AnimationCurve>(Game.Need(typeof(Turbofan), "altitudeThrust"));
            public static readonly AccessTools.FieldRef<Turbofan, float> FuelMin = AccessTools.FieldRefAccess<Turbofan, float>(Game.Need(typeof(Turbofan), "fuelConsumptionMin")),
                FuelMax = AccessTools.FieldRefAccess<Turbofan, float>(Game.Need(typeof(Turbofan), "fuelConsumptionMax")), VectorUntil = AccessTools.FieldRefAccess<Turbofan, float>(Game.Need(typeof(Turbofan), "thrustVectoringMaxAirspeed"));
            public static readonly AccessTools.FieldRef<Turbofan, Vector3> Vector = AccessTools.FieldRefAccess<Turbofan, Vector3>(Game.Need(typeof(Turbofan), "thrustVectoring")),
                VectorGain = AccessTools.FieldRefAccess<Turbofan, Vector3>(Game.Need(typeof(Turbofan), "thrustVectoringGain")), Angles = AccessTools.FieldRefAccess<Turbofan, Vector3>(Game.Need(typeof(Turbofan), "nozzleAngles"));
            public static readonly AccessTools.FieldRef<Turbofan, Transform[]> Turned = AccessTools.FieldRefAccess<Turbofan, Transform[]>(Game.Need(typeof(Turbofan), "vectoringTransforms"));
            public static readonly AccessTools.FieldRef<JetNozzle, float> IrMin = AccessTools.FieldRefAccess<JetNozzle, float>(Game.Need(typeof(JetNozzle), "IRMin")), IrMax = AccessTools.FieldRefAccess<JetNozzle, float>(Game.Need(typeof(JetNozzle), "IRMax"));
            public static readonly AccessTools.FieldRef<JetNozzle, Transform> Push = AccessTools.FieldRefAccess<JetNozzle, Transform>(Game.Need(typeof(JetNozzle), "thrustTransform"));

            // the burner: a private class inside JetNozzle, so its list can only be handled as an Array
            public static readonly Type Fire = AccessTools.Inner(typeof(JetNozzle), "Afterburner") ?? throw new MissingMemberException("JetNozzle", "Afterburner");
            public static readonly FieldInfo Fires = Game.Need(typeof(JetNozzle), "afterburners");
            public static readonly AccessTools.FieldRef<object, float> Amount = Number("afterburnerAmount"), Thrust = Number("thrust"), Fuel = Number("fuelConsumption"), Ir = Number("IRIntensity"),
                From = Number("throttleStart"), To = Number("throttleEnd"), Smoothing = Number("smoothing");
            public static readonly AccessTools.FieldRef<object, Renderer> Flame = Of<Renderer>("flameRenderer"), Glow = Of<Renderer>("nozzleGlowRenderer");
            public static readonly AccessTools.FieldRef<object, AudioSource> Near = Of<AudioSource>("source"), Far = Of<AudioSource>("distantSource");

            private static AccessTools.FieldRef<object, float> Number(string name) => Of<float>(name);
            private static AccessTools.FieldRef<object, F> Of<F>(string name) => AccessTools.FieldRefAccess<F>(Fire, name);
        }

        public readonly Turbofan Jet;
        public readonly TurbineEngine Motor;
        private readonly bool right;
        private readonly ControlInputs own = new ControlInputs();
        private readonly float motorVolume;
        public float Limit = 1f;
        /// <summary>0..1: what of the thrust gets out while the wings of a launched aircraft open.</summary>
        public float Gate = 1f;

        /// <summary>The curve the aircraft was built with, that of 1.4.1. What it gives above <see cref="BySpeed"/> is the burner's share.</summary>
        private AnimationCurve fighter;
        private AnimationCurve calm;
        private EngineTuning engine = EngineTuning.Standard;
        private bool fitted;
        private object fire;                                       // the game's burner; made once, in use only with an engine that has one
        private Array lit;

        public JetUnit(Turbofan jet, TurbineEngine motor, bool right)
        {
            Jet = jet; Motor = motor; this.right = right;
            motorVolume = motor != null ? Game.MotorVolume(motor) : 0f;
            Game.JetInputs(jet) = own;
            if (jet != null) Guard.Run("jet_curve", () => { fighter = Game.JetBySpeed(jet); calm = new AnimationCurve(BySpeed); Game.JetBySpeed(jet) = calm; });
        }

        /// <summary>km/h, for the encyclopedia: level flight ends near it at every height, clean a little above, with full pylons a little below (v18/speed18.py). With the standard engine; the encyclopedia knows one number for a type.</summary>
        public const float TopSpeed = 650f;
        /// <summary>
        /// Share of the static thrust over m/s, in place of the bundle's curve. Up to 125 m/s nearly the same, so take-off, climb and the change to the jet stay as they were; above that it fades until it only just
        /// carries the drag at 180 m/s. Two fans that share their nacelles with stopped rotors are no fighter's engines.
        /// </summary>
        private static readonly Keyframe[] BySpeed =
        {
            new Keyframe(0f, 1f, 0f, 0f), new Keyframe(40f, 1f, 0f, 0f), new Keyframe(64.8642f, 0.9394f, -0.0013f, -0.0013f), new Keyframe(125f, 0.875f, -0.0008f, -0.0012f),
            new Keyframe(150f, 0.71f, -0.0127f, -0.0127f), new Keyframe(180f, 0.262f, -0.0095f, -0.0095f), new Keyframe(215f, 0.09f, -0.002f, -0.002f), new Keyframe(400f, 0.05f, 0f, 0f),
        };
        /// <summary>N: what the burner gives at least, where the two curves are still one, so that it can be felt from the first moment.</summary>
        private const float BurnerLeast = 12000f;

        /// <summary>
        /// N, dry thrust and burner, as they push on the aircraft. The game's own sum leaves out that it weakens the burner by the density of the air; as Write puts just that on top beforehand, the sum would be too high in thin air, at 8,000 m twice the truth.
        /// </summary>
        public float Thrust => Jet == null ? 0f : engine.Burner ? Jet.GetThrust() - NozzleOf(Jet).GetTotalThrust() * (1f - thin) : Jet.GetThrust();
        /// <summary>What the game takes the burner's thrust times, as in JetNozzle.Thrust.</summary>
        private float thin = 1f;
        /// <summary>Shot away, burnt out or drowned. An engine without fuel is not dead, it only runs down.</summary>
        public bool Dead => Jet == null || fitted && !Stock.Works(Jet);
        /// <summary>The game lights a burner above 85 % of the revolutions. A jet with this much damage does not reach them any more, and the other burner alone would throw the aircraft around.</summary>
        public bool Sound => Jet != null && fitted && Stock.Condition(Jet) > 0.6f;
        /// <summary>For a copy first seen in the air, as the game does it for an aircraft that comes into being there. From here it goes to where the lever wants it.</summary>
        public void AtSpeed() { if (!Dead) Game.JetRpm(Jet) = Jet.GetMaxRPM(); }
        /// <summary>Fast enough for the burner now.</summary>
        public bool Turning => Jet != null && Jet.GetRPMRatio() > 0.85f;

        // ---- which engine --------------------------------------------------------------------------------------------

        /// <summary>
        /// Puts the numbers of an engine into this jet, on every machine. As often as one likes; the same engine twice changes nothing. Throws when the game has changed: Conversion.Fit then goes back to Standard on both sides,
        /// because a burner on one side only would turn the aircraft over.
        /// </summary>
        public void Fit(EngineTuning e)
        {
            if (Jet == null || fitted && ReferenceEquals(e, engine)) return;
            fitted = false;                                         // until the last line: one that broke off in the middle must be put right by the next call, also with the engine from before
            JetNozzle nozzle = NozzleOf(Jet);
            if (e.Burner && fighter == null) throw new InvalidOperationException("no thrust curve for the burner");
            if (e.Burner) Prepare(nozzle, e);
            Stock.Fires.SetValue(nozzle, e.Burner ? lit : Array.CreateInstance(Stock.Fire, 0));
            Stock.Remap(Jet) = new Vector2(0f, e.Burner ? EngineTuning.DryEnd : 1f);
            Stock.FuelMin(Jet) = e.FuelMin; Stock.FuelMax(Jet) = e.FuelMax;
            Stock.IrMin(nozzle) = e.IrMin; Stock.IrMax(nozzle) = e.IrMax;
            // The game turns the nozzle by itself, on every machine. It adds the angle for pitch and the one for roll; ours may not turn further than the metal allows, so both are added up here (Write), and it gets one number for both.
            Stock.Vector(Jet) = new Vector3(e.Vector, 0f, 0f); Stock.VectorGain(Jet) = Vector3.one;
            Stock.VectorUntil(Jet) = e.Vector > 0f ? 1000f : 0f;       // m/s; above it the game sets the nozzle straight
            Stock.Turned(Jet) = e.Vector > 0f ? new[] { Swivel(nozzle) } : new Transform[0];
            if (e.Vector <= 0f) Straighten(nozzle);
            engine = e; fitted = true;
        }

        /// <summary>
        /// The burner writes to a flame, a glow and two sounds in every step and stops with an error if one is missing. It gets some that show and play nothing: renderers without a mesh and sources without a clip.
        /// Their materials are copies of a stock burner's, because only those are sure to have the properties it writes.
        /// </summary>
        private void Prepare(JetNozzle nozzle, EngineTuning e)
        {
            if (fire == null)
            {
                if (!Paint(out Material flame, out Material glow)) throw new InvalidOperationException("no burner of the game found to copy from");
                object made = Activator.CreateInstance(Stock.Fire, true);
                Transform holder = new GameObject("burner_unseen").transform;
                holder.SetParent(nozzle.transform, false);
                List<Material> paint = holder.gameObject.AddComponent<OwnPaint>().Made;
                Renderer Blank(string name, Material m)
                {
                    var g = new GameObject(name);
                    g.transform.SetParent(holder, false);
                    var r = g.AddComponent<MeshRenderer>();
                    r.sharedMaterial = m; r.enabled = false; r.forceRenderingOff = true;
                    paint.Add(r.material);                          // makes the copy now; the game goes on writing to this one
                    return r;
                }
                AudioSource Silent()
                {
                    var s = holder.gameObject.AddComponent<AudioSource>();
                    s.playOnAwake = false; s.volume = 0f; s.enabled = false;
                    return s;
                }
                Stock.Flame(made) = Blank("flame", flame); Stock.Glow(made) = Blank("glow", glow);
                Stock.Near(made) = Silent(); Stock.Far(made) = Silent();
                Stock.From(made) = EngineTuning.BurnerFrom; Stock.To(made) = 1f; Stock.Smoothing(made) = EngineTuning.Smoothing;
                lit = Array.CreateInstance(Stock.Fire, 1);
                lit.SetValue(made, 0);
                fire = made;
            }
            Stock.Amount(fire) = 0f;
            Stock.Thrust(fire) = BurnerLeast; Stock.Fuel(fire) = e.FuelBurn; Stock.Ir(fire) = e.IrBurn;
        }

        /// <summary>The game colours a burner through Renderer.material, which gives each renderer a copy of its own, and Unity does not clear such a copy away with the renderer. This does: every Vandal with a burner would leave four of them behind.</summary>
        private sealed class OwnPaint : MonoBehaviour
        {
            public readonly List<Material> Made = new List<Material>();
            private void OnDestroy() { foreach (Material m in Made) if (m != null) Destroy(m); }
        }

        private static Material stockFlame, stockGlow;

        private static bool Paint(out Material flame, out Material glow)
        {
            if (stockFlame == null || stockGlow == null)
                foreach (JetNozzle n in Resources.FindObjectsOfTypeAll<JetNozzle>())
                {
                    if (!(Stock.Fires.GetValue(n) is Array fires)) continue;
                    foreach (object f in fires)
                    {
                        Renderer a = f != null ? Stock.Flame(f) : null, b = f != null ? Stock.Glow(f) : null;
                        if (a == null || b == null || a.sharedMaterial == null || b.sharedMaterial == null) continue;
                        if (!a.sharedMaterial.HasProperty("_Brightness") || !a.sharedMaterial.HasProperty("_Temperature") || !b.sharedMaterial.HasProperty("_EmissionColor")) continue;
                        stockFlame = a.sharedMaterial; stockGlow = b.sharedMaterial;
                        break;
                    }
                    if (stockFlame != null) break;
                }
            flame = stockFlame; glow = stockGlow;
            return flame != null && glow != null;
        }

        // ---- nozzle --------------------------------------------------------------------------------------------------

        public static JetNozzle NozzleOf(Turbofan jet) => Stock.Nozzles(jet)[0];

        /// <summary>m, in the axes of the node nozzle_L / nozzle_R: the middle of the ball in which the nozzle of the Economizer turns. It lies on the axis of the nozzle, 3.5 cm beside that of the thrust.</summary>
        public static readonly Vector3 Gimbal = NozzleSize.Ball;
        private const string SwivelName = "engine_swivel_";            // and the side: L or R

        /// <summary>
        /// The node the Turbofan turns. It writes the whole local rotation, so the node must be at rest at zero, which the thrust node is not (it lies on its side, the nacelle is modelled upright). So between nacelle and thrust come a
        /// node at rest, forward = nose and up = aircraft up in jet flight, and in it the one that turns. The thrust and the heat haze below it keep their place. Made once, also in the hangar preview.
        /// </summary>
        public static Transform Swivel(JetNozzle nozzle)
        {
            Transform push = Stock.Push(nozzle);
            if (Swivels(push.parent)) return push.parent;
            string side = nozzle.name.Substring(nozzle.name.Length - 1);
            Transform rest = new GameObject("engine_gimbal_" + side).transform, swivel = new GameObject(SwivelName + side).transform;
            rest.SetParent(push.parent, false);
            rest.localRotation = push.localRotation;
            rest.position = nozzle.transform.TransformPoint(Gimbal);
            swivel.SetParent(rest, false);
            push.SetParent(swivel, true);
            return swivel;
        }

        /// <summary>For an engine whose nozzle does not turn, in place of one that did.</summary>
        public static void Straighten(JetNozzle nozzle)
        {
            Transform push = Stock.Push(nozzle);
            if (Swivels(push.parent)) push.parent.localRotation = Quaternion.identity;
        }
        private static bool Swivels(Transform t) => t != null && t.name.StartsWith(SwivelName, StringComparison.Ordinal);

        // ---- in flight ----------------------------------------------------------------------------------------------

        /// <param name="burner">it may be lit now (Conversion.Step)</param>
        /// <param name="both">both jets live; with one the nozzle stays straight, turned for the nose it would also roll the aircraft</param>
        public void Write(ConvertSequencer q, float lever, ControlInputs pilot, Aircraft craft, bool burner, bool both)
        {
            if (Jet == null) return;
            float open = q.JetOpen * Gate;
            own.throttle = q.JetsRun ? Mathf.Min(lever, burner ? 1f : q.Cfg.JetLeverMax) * Limit : 0f;
            // Stick back: the jet leaves upwards and pushes the tail down. Stick to the right: left engine up, right engine down. The surfaces' own commands, after the flight computer, which the game sends to the other machines as well.
            own.pitch = engine.Vector > 0f && both ? Mathf.Clamp(PitchGain * pilot.pitch + (right ? -RollGain : RollGain) * pilot.roll, -1f, 1f) * q.JetOpen : 0f;
            Jet.SetParasiticLoss(1.1f * Jet.staticThrust * (1f - open));
            if (engine.Burner)
            {
                // The game weakens a burner in thin air by the density (JetNozzle.Thrust) and knows no speed or height for it; both curves together already say what this engine gives.
                thin = Mathf.Clamp(craft.airDensity, 0.4f, 1f);
                float more = open <= 0f ? 0f : Mathf.Max(BurnerLeast, Jet.staticThrust * (fighter.Evaluate(craft.speed) - calm.Evaluate(craft.speed))) * Stock.ByHeight(Jet).Evaluate(craft.GlobalPosition().y);
                Stock.Thrust(fire) = open * more / thin;
            }
            if (Motor != null) Game.MotorVolume(Motor) = motorVolume * (1f - q.Progress);
        }
        private const float PitchGain = 2f, RollGain = 4f;         // as the game's own vectoring: full turn at half the stick, at a quarter for roll

        /// <summary>Nobody flies it any more. The jet goes on as it did, but the burner goes out and the nozzle straight.</summary>
        public void Abandon()
        {
            own.throttle = Mathf.Min(own.throttle, engine.Burner ? EngineTuning.DryEnd : 1f);
            own.pitch = 0f;
        }

        /// <summary>For the picture and the sound.</summary>
        public void Tell(EngineState s)
        {
            s.Dead = Dead;
            if (Jet == null) { s.Burner = s.Dry = s.Spool = 0f; s.Vectored = Vector2.zero; return; }
            float amount = engine.Burner && !s.Dead ? Stock.Amount(fire) : 0f;
            s.Burner = amount < 0.01f ? 0f : amount;               // the game's own flame ends there too
            s.Dry = s.Dead ? 0f : Mathf.Clamp01(Jet.GetSpoolPercentage());        // what the game hands its own nozzles as thrust ratio; the thrust itself fades with speed, which is not seen on a nozzle
            s.Spool = Mathf.Clamp01(Jet.GetRPMRatio());
            s.Vectored = Vector2.zero;
            if (engine.Vector <= 0f) return;
            Vector3 turned = Stock.Angles(Jet);
            s.Vectored = new Vector2(Mathf.Clamp(turned.x + turned.z, -20f, 20f), turned.y);
        }

        /// <summary>kg/s now, for the tests: by the same rule as Turbofan.FixedUpdate.</summary>
        public float FuelFlow => Jet == null || Dead || Jet.GetSpoolPercentage() <= 0f ? 0f : Mathf.Lerp(engine.FuelMin, engine.FuelMax, Jet.GetSpoolPercentage()) + (fitted ? NozzleOf(Jet).GetFuelConsumption() : 0f);
        public float Lever => own.throttle;
    }
}
