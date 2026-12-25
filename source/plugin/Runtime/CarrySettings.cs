using UnityEngine;

// Data of the QS-46 as cargo of the C-75 (1.4). CarryBuilder.cs writes it from art/c75/packages.json, Plugin\CarriedVandal.cs reads it. The same rules as in Components.cs hold: once a bundle was built with
// this, class and field names are part of it.
namespace QS46Vandal.Runtime
{
    /// <summary>
    /// On the root of each strike package's mount. The root carries no weapon of the game: the plugin adds its own. A child called "cradle" is the pallet that leaves with the aircraft; everything else that is
    /// drawn under the root belongs to the hold and stays there.
    /// </summary>
    public class CarrySettings : MonoBehaviour
    {
        [Tooltip("jsonKey of the mount, for the log.")]
        public string package;
        [Tooltip("Share of a full tank in the aircraft that is dropped.")]
        public float fuel = 1f;
        [Tooltip("One jsonKey per weapon set of the QS-46, in the order of its weapon manager. Empty = nothing. One entry too few, and the game would hang its default load on the aircraft.")]
        public string[] mounts;
        [Tooltip("kg of the aircraft with this load and fuel: weighs on the C-75 and sets its lowest speed for the drop.")]
        public float mass;
        [Tooltip("Where every mesh of the folded aircraft sits, counted from its root: {\"nodes\": [{node, lod1, position, rotation}]}.")]
        public TextAsset pose;
        [Tooltip("Colour map per livery of the QS-46, in the order of its liveries: file names without extension. Names and not references, because a referenced texture would be loaded with the prefab.")]
        public string[] skinColour;
        [Tooltip("Metal and smoothness map per livery. Empty = the aircraft's own.")]
        public string[] skinMetallic;
    }
}
