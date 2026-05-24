using Colossal.Serialization.Entities;
using Unity.Entities;

namespace LocalTrafficOnly.Components
{
    /// <summary>
    /// Persisted tag component. Marks a road <c>Edge</c> (segment) as resident-access-only
    /// ("Anliegerzone"). This is the ONLY piece of mod state written to the savegame.
    /// <para>
    /// Implementing <see cref="IEmptySerializable"/> is what makes the game's serialization
    /// system pick the tag up automatically when it saves the entity it is attached to —
    /// no custom save logic and no separate registration is required. Everything else
    /// (zones, node markers) is rebuilt at runtime on every load and therefore deliberately
    /// does NOT implement a serialization interface.
    /// </para>
    /// </summary>
    public struct ResidentOnlyRoad : IComponentData, IQueryTypeParameter, IEmptySerializable
    {
    }

    /// <summary>
    /// Runtime-only component written onto each restricted segment by
    /// <c>ResidentOnlyZoneSystem</c>. Records which connected zone the segment belongs to.
    /// Rebuilt from scratch on every load; never serialized.
    /// </summary>
    public struct ResidentOnlyZoneMember : IComponentData, IQueryTypeParameter
    {
        /// <summary>Sequential zone id, starting at 1. 0 is treated as "no zone".</summary>
        public int ZoneId;
    }

    /// <summary>
    /// Runtime-only component placed on road <c>Node</c> entities that are touched by at least
    /// one restricted segment. <see cref="Count"/> tracks how many restricted segments meet at
    /// the node; the component is removed when the count returns to zero.
    /// <para>
    /// A node with <see cref="Count"/> &gt;= 2 is interior to a zone; a node with
    /// <see cref="Count"/> == 1 is on the zone perimeter (used by the info view to draw
    /// the outer boundary). Rebuilt on every load; never serialized.
    /// </para>
    /// </summary>
    public struct ResidentOnlyNode : IComponentData, IQueryTypeParameter
    {
        /// <summary>Number of restricted segments currently meeting at this node.</summary>
        public int Count;
    }

    /// <summary>
    /// Runtime-only "header" entity created once per zone by <c>ResidentOnlyZoneSystem</c>.
    /// Exists purely so the UI/info view can enumerate zones cheaply. Rebuilt on every load;
    /// never serialized.
    /// </summary>
    public struct ResidentOnlyZone : IComponentData, IQueryTypeParameter
    {
        /// <summary>Sequential zone id, starting at 1. Matches <see cref="ResidentOnlyZoneMember.ZoneId"/>.</summary>
        public int ZoneId;

        /// <summary>How many restricted segments belong to this zone.</summary>
        public int SegmentCount;
    }
}
