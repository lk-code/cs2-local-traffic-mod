using Colossal.Logging;
using Colossal.UI.Binding;
using Game.Common;
using Game.Input;
using Game.Net;
using Game.Tools;
using Game.UI;
using LocalTrafficOnly.Components;
using LocalTrafficOnly.Systems;
using Unity.Entities;

namespace LocalTrafficOnly.UI
{
    /// <summary>
    /// Drives the "Local Traffic Only" upgrade button/tool. Exposes UI bindings (so a toolbar entry
    /// can show its active state and toggle it) and, while active, raycasts the hovered road segment
    /// and forwards clicks to <see cref="ResidentOnlyUpgradeSystem"/> as a toggle request.
    ///
    /// <para><b>Surfacing the button.</b> CS2 renders toolbar items from its JavaScript UI layer, so
    /// a button that visually sits in the road-upgrade row (next to street lights, trees, …) needs a
    /// small companion UI module that binds to the C# bindings registered here
    /// (<c>localTrafficOnly.toolActive</c> / <c>localTrafficOnly.toggleTool</c>). All selection,
    /// toggling and validation logic lives here in C#; the JS side is purely the button. The native
    /// apply-action path below also works without any JS while the tool flag is on.</para>
    /// </summary>
    public sealed partial class ResidentOnlyUISystem : UISystemBase
    {
        private const string Group = "localTrafficOnly";

        /// <summary>True while the upgrade tool is active. Read by the overlay to tint segments.</summary>
        public static bool ToolActive { get; private set; }

        private ILog _log;
        private ResidentOnlyUpgradeSystem _upgradeSystem;
        private ResidentOnlyTrafficSystem _trafficSystem;
        private ToolRaycastSystem _raycastSystem;

        private ValueBinding<bool> _toolActiveBinding;
        private ValueBinding<int> _hoveredZoneBinding;
        private ProxyAction _applyAction;

        private Entity _hoveredSegment = Entity.Null;

        /// <inheritdoc/>
        protected override void OnCreate()
        {
            base.OnCreate();
            _log = Mod.Log;
            _upgradeSystem = World.GetOrCreateSystemManaged<ResidentOnlyUpgradeSystem>();
            _trafficSystem = World.GetOrCreateSystemManaged<ResidentOnlyTrafficSystem>();
            _raycastSystem = World.GetOrCreateSystemManaged<ToolRaycastSystem>();

            // State the JS button reflects, and a trigger it calls to toggle the tool on/off.
            _toolActiveBinding = new ValueBinding<bool>(Group, "toolActive", false);
            _hoveredZoneBinding = new ValueBinding<int>(Group, "hoveredZone", 0);
            AddBinding(_toolActiveBinding);
            AddBinding(_hoveredZoneBinding);
            AddBinding(new TriggerBinding(Group, "toggleTool", () => SetToolActive(!ToolActive)));
            // Optional explicit apply hook for a JS cursor; native apply also works (see OnUpdate).
            AddBinding(new TriggerBinding(Group, "applyHovered", ApplyToHovered));

            // CS2's standard "apply" input (left click in tool mode). Guarded — name may vary by version.
            _applyAction = InputManager.instance?.FindAction("Tool", "Apply");
        }

        /// <summary>Activates or deactivates the upgrade tool and updates the UI binding.</summary>
        /// <param name="active">Desired active state.</param>
        public void SetToolActive(bool active)
        {
            ToolActive = active;
            _toolActiveBinding?.Update(active);
            if (!active)
            {
                _hoveredSegment = Entity.Null;
                _hoveredZoneBinding?.Update(0);
            }
            _log.Info($"[UI] tool {(active ? "activated" : "deactivated")}");
        }

        /// <inheritdoc/>
        protected override void OnUpdate()
        {
            base.OnUpdate();

            if (!ToolActive)
            {
                return;
            }

            UpdateHoveredSegment();

            // Native apply (left click) while the tool is active.
            if (_applyAction != null && _applyAction.WasPressedThisFrame())
            {
                ApplyToHovered();
            }
        }

        /// <summary>Raycasts the road under the cursor and caches it as the hover target.</summary>
        private void UpdateHoveredSegment()
        {
            // Restrict the raycast to road network edges.
            _raycastSystem.typeMask = TypeMask.Net;
            _raycastSystem.netLayerMask = Layer.Road;
            _raycastSystem.collisionMask = CollisionMask.OnGround | CollisionMask.Overground;

            if (_raycastSystem.GetRaycastResult(out RaycastResult result) &&
                result.m_Owner != Entity.Null &&
                EntityManager.Exists(result.m_Owner) &&
                EntityManager.HasComponent<Edge>(result.m_Owner))
            {
                _hoveredSegment = result.m_Owner;
                _hoveredZoneBinding?.Update(_trafficSystem.GetZone(_hoveredSegment));
            }
            else
            {
                _hoveredSegment = Entity.Null;
                _hoveredZoneBinding?.Update(0);
            }
        }

        /// <summary>
        /// Forwards the currently hovered segment to the upgrade system as a toggle request.
        /// No-op when nothing valid is hovered.
        /// </summary>
        private void ApplyToHovered()
        {
            if (_hoveredSegment == Entity.Null || !EntityManager.Exists(_hoveredSegment))
            {
                return;
            }

            _upgradeSystem.PendingToggleEntity = _hoveredSegment;
            _log.Debug($"[UI] requested toggle on segment {_hoveredSegment.Index}");
        }
    }
}
