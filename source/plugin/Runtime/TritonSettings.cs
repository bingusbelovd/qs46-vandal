using UnityEngine;

// Data of the Triton, the laser chaingun of the Combined bay. References and the numbers of its motion only, as HelionSettings: Plugin\TritonBay.cs reads it. What the gun can do is in the mount's JSON (speed, pierce, range), in Plugin\TritonPower.cs and in
// Plugin\TritonClock.cs. The same rules as in Components.cs hold: once a bundle was built with this, class and field names are part of it.
namespace QS46Vandal.Runtime
{
    /// <summary>
    /// On the root of the mount, instead of a HelionSettings. The closed pose of the model is the stowed one, every node unrotated. Lengths in metres, times in seconds, angles in degrees; directions are those of Unity (x right, y up, z towards the nose). The first five nodes
    /// are the right head, those with a 2 its mirror image on the left. The places where the bolts leave are found by name below the head: triton_out_1 and so on, on the left triton_out_1_L; without them they leave at the lens.
    /// </summary>
    public class TritonSettings : MonoBehaviour
    {
        [Tooltip("Turns about its own y (up): the beam that carries the head out.")]
        public Transform arm;
        [Tooltip("At the end of the arm; turns back by the same angle, so that the head keeps looking at the nose.")]
        public Transform level;
        [Tooltip("Below the level: turns about its y towards the target.")]
        public Transform yoke;
        [Tooltip("In the yoke: nods about its x.")]
        public Transform head;
        [Tooltip("Empty node before the middle of the window; aim and gate work with its z.")]
        public Transform lens;
        [Tooltip("The same five on the left.")]
        public Transform arm2, level2, yoke2, head2, lens2;
        [Tooltip("Empty node on the root that carries the game's own, invisible turret. It is put to the head that has the target in its field.")]
        public Transform aim;
        [Tooltip("Right arm from stowed to out. The left one turns the other way.")]
        public float swingDegrees = -96.84f;
        [Tooltip("Nodes of the bay doors this load opens. The weapon set itself has none.")]
        public string[] doors = { "leaf_R", "sill_R", "leaf_L", "sill_L" };
        [Tooltip("s: the doors have this start before the arms; the whole swing takes 'swing'.")]
        public float doorLead = .15f, swing = .75f;
        [Tooltip("s the heads stay out after the last reason for it.")]
        public float lingering = 3f;
        [Tooltip("On the way in the doors are told to shut when this share of the swing is left.")]
        public float closeShare = .45f;
        [Tooltip("Field of one head: it may fire from 'inboard' towards the middle of the aircraft to 'outboard' away from it, and so far up and down. 'stop' = how far it can look inboard.")]
        public float inboard = 12f, outboard = 45f, stop = 20f, pitch = 25f;
        [Tooltip("deg/s across, and up and down.")]
        public float yawRate = 60f, pitchRate = 45f;
    }
}
