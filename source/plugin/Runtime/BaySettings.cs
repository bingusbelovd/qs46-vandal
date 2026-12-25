using UnityEngine;

// Data of the two loads of the Combined bay (1.1). Numbers and references only, they move nothing: Plugin\GunBay.cs and Plugin\StripLauncher.cs read them. The same rules as in Components.cs hold: once a bundle
// was built with these, class and field names are part of it.
namespace QS46Vandal.Runtime
{
    /// <summary>
    /// On the root of the gun's mount. The closed pose of the model is the stowed one: gun drawn back, arm along the bay. Lengths in metres, times in seconds, angles in degrees; directions are those of Unity
    /// (x right, y up, z towards the nose), so Blender's +100 about Z up is -100 here. A node that is left empty simply does not move.
    /// </summary>
    public class GunBaySettings : MonoBehaviour
    {
        [Tooltip("Turns about its own y (up): the beam that carries the gun out.")]
        public Transform arm;
        [Tooltip("At the end of the arm; turns back by the same angle, so that the gun keeps looking at the nose.")]
        public Transform level;
        [Tooltip("Slides along its own z once the gun is nearly out: gun and barrel run forward.")]
        public Transform sled;
        [Tooltip("Runs forward along its own z while the barrel runs back.")]
        public Transform countermass;
        [Tooltip("Arm from stowed to out. Right side of the aircraft: -100.")]
        public float swingDegrees = -100f;
        public float sledTravel = .3f;
        [Tooltip("Way of the counter-mass for one full stroke of the barrel.")]
        public float countermassTravel = .15f;
        [Tooltip("Nodes of the bay doors this load opens. The weapon set itself has none.")]
        public string[] doors = { "leaf_R", "sill_R" };
        [Tooltip("s: the doors have this start before the arm; the whole swing takes 'swing'.")]
        public float doorLead = .15f, swing = .75f;
        [Tooltip("Share of the swing's time at which the sled starts, and how long it takes.")]
        public float sledStart = .7f, sledTime = .4f;
        [Tooltip("s the gun stays out after the last reason for it.")]
        public float lingering = 3f;
        [Tooltip("On the way in the doors are told to shut when this share of the swing is left.")]
        public float closeShare = .45f;

        [Header("Second gun, the mirror image on the left. All empty = one gun.")]
        public Transform arm2;
        public Transform level2, sled2, countermass2;
        [Tooltip("The game has one turret for one gun. These two follow it: turret2 turns about its y, elevation2 about its x, so that both barrels point at the same spot.")]
        public Transform turret2, elevation2;
        [Tooltip("Barrel of the second gun; runs back along its own z like the one the game's Gun names.")]
        public Transform recoil2;
        [Tooltip("Mouth of the second barrel. The muzzle flash of the first one is copied here.")]
        public Transform muzzle2;
        [Tooltip("The second gun may turn so far to either side: a little more than the first, because it has to look across.")]
        public float traverse2 = 14f;
    }

    /// <summary>
    /// On the root of a mount whose rounds lie on a strip that slides through the body and out of one side while it fires. The rounds are MountedMissile components of the game below the strip; the game fires them in
    /// the order of their 'priority' (round_1 first). Lengths in metres, times in seconds, directions in the frame of this node.
    /// </summary>
    public class StripSettings : MonoBehaviour
    {
        [Tooltip("Nodes that carry the rounds and move as one.")]
        public Transform[] strips;
        [Tooltip("Way out of the bay, length 1: (-1,0,0) = left wing.")]
        public Vector3 slide = Vector3.left;
        [Tooltip("Guide that runs out first and carries the strip outside. It is not a parent of the strip.")]
        public Transform track;
        public float trackTravel = .85f;
        [Tooltip("Nodes of the bay doors this load opens. The weapon set itself has none.")]
        public string[] doors = { "leaf_L", "sill_L" };
        [Tooltip("Way of the strip to the first shot, and from one shot to the next.")]
        public float firstTravel = .43f, stepTravel = .0767f;
        [Tooltip("s: the doors have this start before track and strip; together they need 'outTime' to the first shot.")]
        public float doorLead = .2f, outTime = .6f;
        [Tooltip("m/s and m/s2: the most the strip reaches on the way in and from round to round.")]
        public float speed = 2.45f, accel = 20f;
        [Tooltip("Shortest time between two rounds.")]
        public float interval = .3f;
        [Tooltip("So long the strip stays out after the last round.")]
        public float hold = 2f;
        [Tooltip("On the way in the doors are told to shut when less than this share of 'firstTravel' is left.")]
        public float closeShare = .16f;
    }
}
