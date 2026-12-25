using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using QS46Vandal.Runtime;

namespace QS46Vandal
{
    /// <summary>
    /// One per aircraft of this mod. Plugin.OnBundleReady adds it to the prefab in the loaded bundle, so Unity also keeps a copy on
    /// that asset: the scene check in Awake skips it. Put per-aircraft behaviour here or in components it creates.
    /// At spawn the game un-parents every jointed part (AeroPart.CreateRB), so after Initialize use <see cref="All{T}"/>, not
    /// GetComponentsInChildren.
    /// </summary>
    public sealed class AircraftDriver : MonoBehaviour
    {
        private static readonly List<AircraftDriver> LiveList = new List<AircraftDriver>();
        public static IReadOnlyList<AircraftDriver> Live => LiveList;

        public Aircraft Aircraft { get; private set; }
        public AirframeSettings Settings { get; private set; }
        /// <summary>Hangar preview or encyclopedia: show it, but no sound, weapons or game logic.</summary>
        public bool IsDisplayCopy => Aircraft == null || !Aircraft.networked || GameManager.gameState == GameState.Encyclopedia;
        public bool IsLocalPlayer => GameManager.GetLocalAircraft(out Aircraft local) && local == Aircraft;

        /// <summary>
        /// Dropped in flight out of a C-75, flown by the game: no player, no hangar, no name from a mission, fast. These four are sent with the aircraft, so every machine finds the same answer, also one that joins later.
        /// Known from Aircraft.SetLocalSim on, before anything of ours is attached.
        /// </summary>
        public bool Launched { get; private set; }
        /// <summary>Nobody has reported a state of its wings yet: this machine sees it from its first moment. False on a machine that joins later.</summary>
        public bool JustLaunched { get; private set; }

        internal void LookAtSpawn()
        {
            Aircraft a = Aircraft;
            Launched = a != null && a.networked && !a.playerRef.Valid() && a.startingVelocity.magnitude > Conversion.AirStart && string.IsNullOrEmpty(a.UniqueName) && a.NetworkspawningHangar == null;
            if (!Launched) return;
            ConvertNet net = a.GetComponent<ConvertNet>();
            JustLaunched = net == null || (net.Now.Flags & (byte)ConvertNet.Bits.Valid) == 0 || net.Now.Wing > 125;
        }

        private Dictionary<string, Transform> sockets;

        private void Awake()
        {
            if (!gameObject.scene.IsValid()) return;
            Aircraft = GetComponent<Aircraft>();
            Settings = GetComponent<AirframeSettings>();
            if (Settings == null) Settings = gameObject.AddComponent<AirframeSettings>();
            // found while the parts are still children of the aircraft
            sockets = GetComponentsInChildren<Socket>(true).GroupBy(s => string.IsNullOrEmpty(s.id) ? s.name : s.id).ToDictionary(g => g.Key, g => g.First().transform);
            LiveList.Add(this);
            Guard.Run("lamps_attach", () => LampBars.Attach(this));
            Guard.Run("flight_view_attach", () => FlightView.Attach(this));
            if (Aircraft != null) Aircraft.onInitialize += OnInitialize;
            // Aircraft.OnStartClient returns before onInitialize in the encyclopedia
            if (GameManager.gameState == GameState.Encyclopedia) StartCoroutine(Airframe.DisplayCopy(this));
        }

        private void OnInitialize() => Guard.Run("initialize", () =>
        {
            if (IsDisplayCopy) return;
            Unmanned.WatchRoot(this);
            Guard.Run("conversion_attach", () => Conversion.Attach(this));
            Guard.Run("conversion_sounds_attach", () => ConversionSounds.Attach(this));
            Log.Event("spawn", "unit", Aircraft.persistentID.Id, "key", Aircraft.definition.jsonKey, "player", Aircraft.Player != null);
        });

        private void OnDestroy()
        {
            LiveList.Remove(this);
            if (Aircraft != null) Aircraft.onInitialize -= OnInitialize;
        }

        /// <summary>A Socket's transform by id, or null.</summary>
        public Transform Socket(string id) => sockets != null && sockets.TryGetValue(id, out Transform t) ? t : null;

        /// <summary>Components on the aircraft and on all its parts, attached or not.</summary>
        public List<T> All<T>()
        {
            var found = new HashSet<T>(GetComponentsInChildren<T>(true));
            if (Aircraft != null && Aircraft.partLookup != null)
                foreach (UnitPart p in Aircraft.partLookup)
                    if (p != null) found.UnionWith(p.GetComponentsInChildren<T>(true));
            return found.ToList();
        }
    }
}
