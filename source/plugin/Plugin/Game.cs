using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace QS46Vandal
{
    /// <summary>
    /// Every private member of the game that the conversion touches, in one place. A member renamed by a game update throws in the first use of this class,
    /// with its name; Conversion then switches itself off and the aircraft stays a plain tiltrotor. Harmony prefixes and postfixes on methods that every aircraft runs must not name this class
    /// outside Guard.Run: they take private fields as ___parameters instead, so that a renamed member can never stop an aircraft of the game.
    /// </summary>
    internal static class Game
    {
        // ConstantSpeedProp
        public static readonly AccessTools.FieldRef<ConstantSpeedProp, ControlInputs> PropInputs = Ref<ConstantSpeedProp, ControlInputs>("controlInputs");
        public static readonly AccessTools.FieldRef<ConstantSpeedProp, float> PropPower = Ref<ConstantSpeedProp, float>("nominalPower"), PropFriction = Ref<ConstantSpeedProp, float>("hubFriction"),
            PropTorque = Ref<ConstantSpeedProp, float>("propTorqueLimit"), PitchMin = Ref<ConstantSpeedProp, float>("bladeMinPitch"), PitchMax = Ref<ConstantSpeedProp, float>("bladeMaxPitch"),
            PropSpin = Ref<ConstantSpeedProp, float>("angularVelocity"), PropRatio = Ref<ConstantSpeedProp, float>("rpmRatio"), PropRpmLimit = Ref<ConstantSpeedProp, float>("rpmLimit"),
            PropThrust = Ref<ConstantSpeedProp, float>("currentThrust"), PropBite = Ref<ConstantSpeedProp, float>("bladeEfficiency"), PropDrag = Ref<ConstantSpeedProp, float>("bladeDrag");
        public static readonly AccessTools.FieldRef<ConstantSpeedProp, ForceAndTorque> PropForce = Ref<ConstantSpeedProp, ForceAndTorque>("forceAndTorque");
        public static readonly AccessTools.FieldRef<ConstantSpeedProp, Collider> PropDisc = Ref<ConstantSpeedProp, Collider>("propDiscCollider");
        public static readonly AccessTools.FieldRef<MountedMissile, float> RailDelay = Ref<MountedMissile, float>("railDelay");
        public static readonly AccessTools.FieldRef<Hardpoint, BayDoor[]> HardpointDoors = Ref<Hardpoint, BayDoor[]>("bayDoors");
        public static readonly AccessTools.FieldRef<ConstantSpeedProp, AudioSource> PropAudio = Ref<ConstantSpeedProp, AudioSource>("propAudio");
        public static readonly AccessTools.FieldRef<ConstantSpeedProp, GameObject> PropHub = Ref<ConstantSpeedProp, GameObject>("hubVisible");
        public static readonly AccessTools.FieldRef<ConstantSpeedProp, UnitPart> PropPart = Ref<ConstantSpeedProp, UnitPart>("unitPart");
        public static readonly AccessTools.FieldRef<ConstantSpeedProp, List<ConstantSpeedProp.PropBlade>> PropBlades = Ref<ConstantSpeedProp, List<ConstantSpeedProp.PropBlade>>("blades");
        public static readonly AccessTools.FieldRef<ConstantSpeedProp, MeshFilter> PropDiscMesh = Ref<ConstantSpeedProp, MeshFilter>("propDisc");
        public static readonly AccessTools.FieldRef<ConstantSpeedProp, List<Mesh>> PropDiscMeshes = Ref<ConstantSpeedProp, List<Mesh>>("propDiscMeshes");
        public static readonly FieldInfo PropTurn = Need(typeof(ConstantSpeedProp), "turnDirection"), PropPitchSide = Need(typeof(ConstantSpeedProp), "pitchDirection");
        public static readonly AccessTools.FieldRef<ConstantSpeedProp.PropBlade, Transform> BladeRoot = Ref<ConstantSpeedProp.PropBlade, Transform>("transform"),
            BladeLift = Ref<ConstantSpeedProp.PropBlade, Transform>("liftTransform");
        // Turbofan, TurbineEngine
        public static readonly AccessTools.FieldRef<Turbofan, ControlInputs> JetInputs = Ref<Turbofan, ControlInputs>("controlInputs");
        public static readonly AccessTools.FieldRef<Turbofan, float> JetRpm = Ref<Turbofan, float>("currentRPM");
        public static readonly AccessTools.FieldRef<Turbofan, AnimationCurve> JetBySpeed = Ref<Turbofan, AnimationCurve>("speedThrust");
        public static readonly AccessTools.FieldRef<TurbineEngine, float> MotorVolume = Ref<TurbineEngine, float>("volume"), MotorHealth = Ref<TurbineEngine, float>("condition");
        // instruments
        public static readonly AccessTools.FieldRef<SpeedGauge, float> SpeedLimit = Ref<SpeedGauge, float>("overspeedThreshold");
        public static readonly AccessTools.FieldRef<ThrottleGauge, bool> BrakeSign = Ref<ThrottleGauge, bool>("airbrake");
        public static readonly AccessTools.FieldRef<NuclearOption.PhysicalHUD.PhysicalThrottleGauge, bool> BrakeSign3D = Ref<NuclearOption.PhysicalHUD.PhysicalThrottleGauge, bool>("airbrake");
        public static readonly AccessTools.FieldRef<WingAngleGauge, Transform> TiltIcon = Ref<WingAngleGauge, Transform>("wingIcon");
        public static readonly AccessTools.FieldRef<NuclearOption.PhysicalHUD.PhysicalWingAngleGauge, Transform> TiltIcon3D = Ref<NuclearOption.PhysicalHUD.PhysicalWingAngleGauge, Transform>("wingIcon");
        public static readonly AccessTools.FieldRef<WingAngleGauge, ControlInputs> TiltWish = Ref<WingAngleGauge, ControlInputs>("inputs");
        public static readonly AccessTools.FieldRef<NuclearOption.PhysicalHUD.PhysicalWingAngleGauge, ControlInputs> TiltWish3D = Ref<NuclearOption.PhysicalHUD.PhysicalWingAngleGauge, ControlInputs>("inputs");
        // player and control law
        public static readonly AccessTools.FieldRef<PilotBaseState, Pilot> PilotOf = Ref<PilotBaseState, Pilot>("pilot");

        public static readonly FieldInfo AutoHover = Need(typeof(ControlsFilter), "autoHover");
        public static readonly MethodInfo HoverMethod = AccessTools.Method(AutoHover.FieldType, "Hover", new[] { typeof(ControlInputs), typeof(Aircraft) }) ?? throw new MissingMethodException("ControlsFilter.AutoHover", "Hover");
        public static readonly AccessTools.FieldRef<ControlsFilter.FlyByWire, float> LimitFactor = Ref<ControlsFilter.FlyByWire, float>("limitFactorSmoothed"), PitchAdjuster = Ref<ControlsFilter.FlyByWire, float>("pitchAdjuster"),
            RollTrim = Ref<ControlsFilter.FlyByWire, float>("rollTrim"), AlphaLimit = Ref<ControlsFilter.FlyByWire, float>("alphaLimiter");

        private static AccessTools.FieldRef<T, F> Ref<T, F>(string name) => AccessTools.FieldRefAccess<T, F>(Need(typeof(T), name));
        public static FieldInfo Need(Type type, string name) => AccessTools.Field(type, name) ?? throw new MissingFieldException(type.FullName, name);
    }
}
