using UnityEngine;

// Component classes used on prefabs. Once a bundle was built with one, its class name, namespace and field names are part of the
// bundle: renaming them loses the values. One file per component is not needed, unlike in a Unity project's own scripts.
// Fields: numbers, strings, enums, vectors, colours, curves, references to Unity objects, and arrays or lists of these. A field of a
// [Serializable] class or struct defined here works in the editor and stays empty in game (build_plugin.ps1 refuses it): use parallel
// arrays or a JSON TextAsset.
namespace QS46Vandal.Runtime
{
    /// <summary>On the kit's probe prefab: shows that scripts of this DLL bind in game.</summary>
    public class ProbeMarker : MonoBehaviour
    {
        public int magic;
        public string note;
    }

    /// <summary>A named place on the model (muzzle, light, nozzle exit). It is a child of a part, so it leaves with that part.</summary>
    public class Socket : MonoBehaviour
    {
        public string id;
    }

    /// <summary>
    /// On the aircraft prefab's root: liveries that bring their own metal and smoothness map or their own normal map (visuals.liveries, "metallic" and "normal"). One entry per such livery. Names and not
    /// references, because a referenced texture would be loaded with the prefab, whether anybody wears the livery or not. Plugin\SkinMemory.cs loads them.
    /// </summary>
    public class LiverySurfaces : MonoBehaviour
    {
        [Tooltip("Asset name of the LiveryData.")]
        public string[] livery;
        [Tooltip("File names without extension in the bundle; empty = the aircraft's own map.")]
        public string[] metallic, normal;
    }

    /// <summary>
    /// On the aircraft prefab's root: fixes for problems that many-part aircraft have in this game (Plugin\Airframe.cs explains
    /// each). An aircraft of the mod without this component gets the defaults below.
    /// </summary>
    public class AirframeSettings : MonoBehaviour
    {
        [Tooltip("Physics solver iterations of every part body. The game's 6 let long joint chains stretch; a part more than 0.5 m from its place is torn off whatever its joint strength.")]
        public int solverIterations = 32;
        public int solverVelocityIterations = 8;
        [Tooltip("Removes the one-step g spike when the floating origin shifts.")]
        public bool smoothOriginShift = true;
        [Tooltip("Parts of this aircraft never collide with each other. Needed when neighbouring convex colliders overlap.")]
        public bool ignoreOwnCollisions = true;
        [Tooltip("Holds the encyclopedia's display copy still and undamaged.")]
        public bool protectDisplayCopy = true;
        [Tooltip("Nobody on board: no g damage, no blackout, no hurt flash, and 'eject' recovers or destroys the aircraft (Unmanned.cs).")]
        public bool unmanned;
        [Tooltip("Unmanned only: a root part at 0 hit points ends the aircraft like a hit on its flight computer, and whoever shot it down gets the kill. The game alone lets such a root leak and fly on: it has no joint that could break.")]
        public bool endWithRoot = true;
        [Tooltip("Prefab of the game with a Shockwave, used when an unmanned aircraft destroys itself.")]
        public string selfDestructEffect = "explosion_1000kg";
        public float selfDestructYield = 0.0008f;
    }

    /// <summary>
    /// Beside a component of the game that this mod's plugin swaps for a class of its own when the prefab is loaded (flight.autopilot, flight.filter of the aircraft JSON).
    /// The prefab itself must stay loadable without the plugin, so it holds the game's class with all values.
    /// </summary>
    public class PluginClass : MonoBehaviour
    {
        [Tooltip("The game's component whose values the new one takes over. References to it on this prefab must follow.")]
        public Component component;
        [Tooltip("Class of the plugin, as written in the aircraft JSON.")]
        public string className;
    }

    /// <summary>
    /// On the root of an aircraft whose rotor blades fold in flight (block "convert" of the aircraft JSON): what moves, how far, and which colliders belong to which state. It moves nothing, the plugin reads it.
    /// Angles are degrees from the modelled (helicopter) pose about the node's own axis, in the sense of the game: new localRotation = modelled localRotation * turn. Arrays that belong together have the same length.
    /// </summary>
    public class ConvertSettings : MonoBehaviour
    {
        [Tooltip("RotorShaft components, one per rotor. Switch them off before anything folds.")]
        public Component[] rotors;
        [Tooltip("Turning hub of each rotor in the order of 'rotors', and the azimuth it is parked at (about y).")]
        public Transform[] spin;
        public float[] parkAzimuth;
        [Tooltip("Pivots of the fold (about their own y) and of the pitch of the folded blade (about their own z).")]
        public Transform[] fold;
        public float[] foldAngle;
        public Transform[] pitch;
        public float[] pitchAngle;
        [Tooltip("Pieces that move only during the conversion.")]
        public Transform[] nodes;
        [Tooltip("Three numbers per node, one node after the other: metres, and Euler degrees, both in the node's own modelled frame (x right, y up, z forward).")]
        public float[] nodeMove, nodeTurn;
        [Tooltip("Two numbers per node: the share of the whole conversion in which it starts and ends.")]
        public float[] nodeWindow;
        [Tooltip("AeroPart of every blade wing and its wingArea in the jet pose. The prefab holds 0, the helicopter pose.")]
        public Component[] bladeWings;
        public float[] bladeWingArea;
        [Tooltip("On only while folded: hulls and far models of the blade wings. On only while spread: the boxes of the blades.")]
        public Collider[] foldedColliders;
        public Renderer[] foldedRenderers;
        public Collider[] spreadColliders;
        [Tooltip("s: until the rotor stands, until it is turned to the park azimuth, until the blades are folded.")]
        public float stopSeconds, indexSeconds, foldSeconds;
    }

    /// <summary>
    /// On the root of an aircraft with parts on hinges that the plugin turns (controls.swing with "driver": "plugin" of the aircraft JSON): tilting nacelles, folding fins. Data only; Plugin\TiltDriver.cs turns them.
    /// One entry per hinge in parts ... iterations; the other lists name their hinge by its number in ...Of. Angles are degrees from the modelled pose about the anchor's own z, in the sense of the game.
    /// </summary>
    public class TiltSettings : MonoBehaviour
    {
        [Tooltip("AeroPart on the hinge. It has no welds: until somebody calls AeroPart.SetHingeJoint for it, it falls off.")]
        public Component[] parts;
        [Tooltip("Node on the hinge line, z = axis. The game sets its rotation to (0, 0, angle).")]
        public Transform[] anchors;
        public float[] angle, speed;
        [Tooltip("Two numbers per hinge: the share of the way in which it starts and ends.")]
        public float[] window;
        public float[] spring, damp, breakStrength;
        public int[] iterations;
        [Tooltip("AeroParts that hold a hinge, and the hinge each belongs to.")]
        public Component[] connected;
        public int[] connectedOf;
        [Tooltip("Nodes turned back about their own z, so that they keep their direction.")]
        public Transform[] counter;
        public int[] counterOf;
        [Tooltip("AeroParts whose wingArea and dragArea change by these m2 over the whole way of a hinge.")]
        public Component[] areaParts;
        public int[] areaOf;
        public float[] areaChange, dragChange;
    }
}
