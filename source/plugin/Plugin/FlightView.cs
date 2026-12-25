using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;

namespace QS46Vandal
{
    /// <summary>
    /// The pilot's view shows the airframe, as in the game's own drone: the eye stands on the spine between the wing roots, where the open cover of the interceptor tubes lies in line with the nose instead of in the way.
    /// The bundle still has the old view (eye at the nose tip, whole airframe switched off); this class changes it per aircraft, so the setting [View] ShowAirframe = false gives exactly the old one.
    /// </summary>
    internal sealed class FlightView : MonoBehaviour
    {
        /// <summary>Eye in the frame of the nose part (metres): 1.90 m up and .50 m behind the aircraft's origin, .52 m above the skin.</summary>
        private static readonly Vector3 Eye = new Vector3(0f, 2.1534f, -3.8283f);
        /// <summary>The instrument panel is made for .75 m from the eye. Degrees below the middle: at a field of view of 50 it needs 17.4 to be whole in the picture, wider pictures have room to lay it onto the spine.</summary>
        private const float Reach = .75f, Least = 17.4f, Most = 31f, Slope = .83f;

        private static readonly AccessTools.FieldRef<Aircraft, Renderer[]> exterior = AccessTools.FieldRefAccess<Aircraft, Renderer[]>("exteriorRenderers");
        private static readonly AccessTools.FieldRef<TargetCam, Camera> lens = AccessTools.FieldRefAccess<TargetCam, Camera>("cam");

        private Aircraft craft;
        private Renderer[] hull;
        private Transform panel;
        private Camera target;
        private bool hidden;

        internal static bool On => Plugin.ShowAirframe == null || Plugin.ShowAirframe.Value;

        /// <summary>From AircraftDriver.Awake, while the parts are still children of the aircraft.</summary>
        internal static void Attach(AircraftDriver driver)
        {
            Aircraft a = driver.Aircraft;
            if (!On || a == null || a.cockpitViewPoint == null) return;
            Transform eye = a.cockpitViewPoint, nose = eye.parent, screen = nose != null ? nose.Find("targetScreen") : null;
            if (nose == null || nose.name != "nose" || screen == null) { Log.Warn("flight_view_missing", "parent", nose != null ? nose.name : "none", "screen", screen != null); return; }
            var view = driver.gameObject.AddComponent<FlightView>();
            view.craft = a; view.panel = screen; view.hull = exterior(a) ?? new Renderer[0];
            exterior(a) = new Renderer[0];                // the game switches these off for the pilot
            eye.localPosition = Eye;
            view.Lay();
            PlayerSettings.OnApplyOptions.AddListener(view, view.Relay);         // the field of view changed in the menu while flying
        }

        private void Relay() => Guard.Run("flight_view", Lay);

        /// <summary>By the player's own setting, not the zoomed value: the panel must not slide while zooming.</summary>
        private void Lay()
        {
            if (panel == null) return;
            float down = Mathf.Clamp(Least + Slope * Mathf.Max(0f, PlayerSettings.defaultFoV * .5f - 25f), Least, Most), r = down * Mathf.Deg2Rad;
            panel.localPosition = Eye + new Vector3(0f, -Reach * Mathf.Sin(r), Reach * Mathf.Cos(r));
            panel.localRotation = Quaternion.Euler(down, 0f, 0f);
        }

        /// <summary>The pilot looks out of this aircraft now.</summary>
        internal static bool Inside(Aircraft a) =>
            a != null && CameraStateManager.cameraMode == CameraMode.cockpit && SceneSingleton<CameraStateManager>.i != null && SceneSingleton<CameraStateManager>.i.followingUnit == a;

        [HarmonyPatch(typeof(CameraCockpitState), nameof(CameraCockpitState.EnterState))]
        private static class Enter
        {
            private static void Postfix(CameraStateManager cam) => Guard.Run("flight_view", () =>
            {
                if (cam.followingUnit is Aircraft a && a.TryGetComponent(out FlightView v)) v.Lay();
            });
        }

        // The target camera sits in the nose and looks around freely. It has never seen the airframe in the pilot's view, and it keeps doing so.
        [HarmonyPatch(typeof(TargetCam), nameof(TargetCam.Initialize))]
        private static class Lens
        {
            private static void Postfix(TargetCam __instance, Aircraft ___aircraft) => Guard.Run("flight_view_lens", () =>
            {
                if (___aircraft == null || !___aircraft.TryGetComponent(out FlightView v)) return;
                v.target = lens(__instance);
                if (v.target == null) return;
                RenderPipelineManager.beginCameraRendering -= v.Begin; RenderPipelineManager.endCameraRendering -= v.End;
                RenderPipelineManager.beginCameraRendering += v.Begin; RenderPipelineManager.endCameraRendering += v.End;
            });
        }

        private void Begin(ScriptableRenderContext context, Camera camera) { if (ReferenceEquals(camera, target) && Inside(craft)) Hide(true); }
        private void End(ScriptableRenderContext context, Camera camera) { if (hidden && ReferenceEquals(camera, target)) Hide(false); }

        private void Hide(bool now)
        {
            hidden = now;
            foreach (Renderer r in hull) if (r != null) r.forceRenderingOff = now;
        }

        private void OnDestroy()
        {
            PlayerSettings.OnApplyOptions.RemoveListener(this);
            RenderPipelineManager.beginCameraRendering -= Begin; RenderPipelineManager.endCameraRendering -= End;
        }
    }
}
