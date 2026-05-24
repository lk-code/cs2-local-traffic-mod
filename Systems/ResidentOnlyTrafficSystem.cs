using Colossal.Logging;
using Game;
using Game.Vehicles;
using LocalTrafficOnly.Components;
using Unity.Entities;

namespace LocalTrafficOnly.Systems
{
    /// <summary>
    /// Holds the authoritative "may this vehicle use this segment?" decision and the component
    /// lookups it needs. The Harmony pathfinding patch (<c>PathfindPatch</c>) calls into the
    /// singleton <see cref="Instance"/> so the actual rule lives in one well-tested place rather
    /// than inside the patch.
    /// <para>
    /// Lookups are refreshed every simulation update so the patch always reads current data.
    /// </para>
    /// </summary>
    public sealed partial class ResidentOnlyTrafficSystem : GameSystemBase
    {
        /// <summary>Singleton access for the pathfinding patch. Set in <see cref="OnCreate"/>.</summary>
        public static ResidentOnlyTrafficSystem Instance { get; private set; }

        private ILog _log;

        private ComponentLookup<ResidentOnlyZoneMember> _zoneMember;

        // Vehicle-type lookups used to decide exemption purely by component presence.
        private ComponentLookup<PublicTransport> _publicTransport;
        private ComponentLookup<PoliceCar> _policeCar;
        private ComponentLookup<Ambulance> _ambulance;
        private ComponentLookup<FireEngine> _fireEngine;
        private ComponentLookup<GarbageTruck> _garbageTruck;
        private ComponentLookup<Hearse> _hearse;
        private ComponentLookup<MaintenanceVehicle> _maintenance;
        private ComponentLookup<PostVan> _postVan;
        private ComponentLookup<ParkMaintenanceVehicle> _parkMaintenance;

        /// <inheritdoc/>
        protected override void OnCreate()
        {
            base.OnCreate();
            _log = Mod.Log;
            Instance = this;

            _zoneMember = GetComponentLookup<ResidentOnlyZoneMember>(isReadOnly: true);

            _publicTransport = GetComponentLookup<PublicTransport>(isReadOnly: true);
            _policeCar = GetComponentLookup<PoliceCar>(isReadOnly: true);
            _ambulance = GetComponentLookup<Ambulance>(isReadOnly: true);
            _fireEngine = GetComponentLookup<FireEngine>(isReadOnly: true);
            _garbageTruck = GetComponentLookup<GarbageTruck>(isReadOnly: true);
            _hearse = GetComponentLookup<Hearse>(isReadOnly: true);
            _maintenance = GetComponentLookup<MaintenanceVehicle>(isReadOnly: true);
            _postVan = GetComponentLookup<PostVan>(isReadOnly: true);
            _parkMaintenance = GetComponentLookup<ParkMaintenanceVehicle>(isReadOnly: true);
        }

        /// <inheritdoc/>
        protected override void OnDestroy()
        {
            if (Instance == this)
            {
                Instance = null;
            }
            base.OnDestroy();
        }

        /// <inheritdoc/>
        protected override void OnUpdate()
        {
            // Keep every lookup current for the patch, which runs from the pathfinding code path.
            _zoneMember.Update(ref CheckedStateRef);
            _publicTransport.Update(ref CheckedStateRef);
            _policeCar.Update(ref CheckedStateRef);
            _ambulance.Update(ref CheckedStateRef);
            _fireEngine.Update(ref CheckedStateRef);
            _garbageTruck.Update(ref CheckedStateRef);
            _hearse.Update(ref CheckedStateRef);
            _maintenance.Update(ref CheckedStateRef);
            _postVan.Update(ref CheckedStateRef);
            _parkMaintenance.Update(ref CheckedStateRef);
        }

        /// <summary>
        /// Returns the zone id a segment belongs to, or 0 when the segment is unrestricted, missing
        /// the membership component, or no longer exists.
        /// </summary>
        /// <param name="segment">A road segment entity.</param>
        public int GetZone(Entity segment)
        {
            if (segment == Entity.Null)
            {
                return 0;
            }

            return _zoneMember.TryGetComponent(segment, out ResidentOnlyZoneMember member) ? member.ZoneId : 0;
        }

        /// <summary>
        /// Returns true for vehicles that are always allowed regardless of zoning: all public
        /// transit plus city-owned/service/emergency vehicles. Detection is purely by component
        /// presence, never by name. Private cars, delivery/cargo trucks and taxis are NOT exempt.
        /// </summary>
        /// <param name="vehicle">The vehicle entity being routed.</param>
        public bool IsExempt(Entity vehicle)
        {
            if (vehicle == Entity.Null)
            {
                return false;
            }

            return _publicTransport.HasComponent(vehicle)   // bus, tram, subway, train, ferry…
                || _policeCar.HasComponent(vehicle)
                || _ambulance.HasComponent(vehicle)
                || _fireEngine.HasComponent(vehicle)
                || _garbageTruck.HasComponent(vehicle)
                || _hearse.HasComponent(vehicle)
                || _maintenance.HasComponent(vehicle)
                || _postVan.HasComponent(vehicle)
                || _parkMaintenance.HasComponent(vehicle);
        }

        /// <summary>
        /// Core rule. Returns true when <paramref name="vehicle"/> is allowed to traverse
        /// <paramref name="segment"/> given its trip endpoints.
        /// <list type="bullet">
        /// <item>Unrestricted segment → allowed.</item>
        /// <item>Exempt vehicle → allowed.</item>
        /// <item>Trip origin OR destination is in the same zone → allowed.</item>
        /// <item>Otherwise → blocked.</item>
        /// </list>
        /// </summary>
        /// <param name="vehicle">The vehicle being routed.</param>
        /// <param name="segment">The candidate segment being evaluated by the pathfinder.</param>
        /// <param name="originSegment">The segment the trip starts on.</param>
        /// <param name="destinationSegment">The segment the trip ends on.</param>
        /// <returns>True to use normal cost; false to make the segment effectively impassable.</returns>
        public bool IsAllowed(Entity vehicle, Entity segment, Entity originSegment, Entity destinationSegment)
        {
            int zone = GetZone(segment);
            if (zone == 0)
            {
                return true; // not a restricted segment
            }

            if (IsExempt(vehicle))
            {
                return true;
            }

            if (GetZone(originSegment) == zone || GetZone(destinationSegment) == zone)
            {
                return true; // trip starts or ends inside this zone
            }

            return false;
        }
    }
}
