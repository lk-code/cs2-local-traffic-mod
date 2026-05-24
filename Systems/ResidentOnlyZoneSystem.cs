using System.Collections.Generic;
using Colossal.Logging;
using Colossal.Serialization.Entities;
using Game;
using Game.Net;
using LocalTrafficOnly.Components;
using Unity.Collections;
using Unity.Entities;

namespace LocalTrafficOnly.Systems
{
    /// <summary>
    /// Rebuilds the in-memory zone layout from the persisted <see cref="ResidentOnlyRoad"/> tags.
    /// <para>
    /// A "zone" is a maximal set of restricted segments connected through shared road nodes — two
    /// restricted segments belong to the same zone if they meet at a node, regardless of whether
    /// that node itself is restricted (driving straight through a normal intersection keeps you in
    /// the same zone). Each zone gets a sequential id starting at 1.
    /// </para>
    /// <para>
    /// Runs a flood-fill (BFS) whenever <see cref="IsDirty"/> is set, and always once after a save
    /// is loaded. The results — <see cref="ResidentOnlyZoneMember"/> per segment and one
    /// <see cref="ResidentOnlyZone"/> header entity per zone — are runtime-only and never saved.
    /// </para>
    /// </summary>
    public sealed partial class ResidentOnlyZoneSystem : GameSystemBase
    {
        /// <summary>
        /// When true, the zone layout is recomputed on the next update and the flag is cleared.
        /// Set by <see cref="ResidentOnlyUpgradeSystem"/> after a toggle and on game load.
        /// </summary>
        public bool IsDirty;

        private ILog _log;
        private EntityQuery _restrictedQuery;
        private EntityQuery _memberQuery;
        private EntityQuery _zoneHeaderQuery;

        /// <inheritdoc/>
        protected override void OnCreate()
        {
            base.OnCreate();
            _log = Mod.Log;

            // All restricted segments (must be Edges to have endpoints).
            _restrictedQuery = GetEntityQuery(
                ComponentType.ReadOnly<ResidentOnlyRoad>(),
                ComponentType.ReadOnly<Edge>());

            // Existing zone-member tags, used to wipe stale results before each recompute.
            _memberQuery = GetEntityQuery(ComponentType.ReadOnly<ResidentOnlyZoneMember>());

            // Existing per-zone header entities, destroyed and re-created on each recompute.
            _zoneHeaderQuery = GetEntityQuery(ComponentType.ReadOnly<ResidentOnlyZone>());
        }

        /// <summary>
        /// Forces a recalculation after a savegame finishes loading, so the runtime zone layout is
        /// reconstructed from the persisted tags.
        /// </summary>
        protected override void OnGameLoadingComplete(Purpose purpose, GameMode mode)
        {
            base.OnGameLoadingComplete(purpose, mode);
            if (mode == GameMode.Game)
            {
                IsDirty = true;
                _log.Info("[Zone] scheduled rebuild after load");
            }
        }

        /// <inheritdoc/>
        protected override void OnUpdate()
        {
            if (!IsDirty)
            {
                return;
            }

            Recalculate();
            IsDirty = false;
        }

        /// <summary>
        /// Performs the full flood-fill: clears stale results, groups restricted segments into
        /// connected zones, writes <see cref="ResidentOnlyZoneMember"/> onto each segment and creates
        /// one <see cref="ResidentOnlyZone"/> header entity per zone.
        /// </summary>
        private void Recalculate()
        {
            // 1) Wipe previous runtime results.
            if (!_memberQuery.IsEmptyIgnoreFilter)
            {
                EntityManager.RemoveComponent<ResidentOnlyZoneMember>(_memberQuery);
            }
            if (!_zoneHeaderQuery.IsEmptyIgnoreFilter)
            {
                EntityManager.DestroyEntity(_zoneHeaderQuery);
            }

            NativeArray<Entity> segments = _restrictedQuery.ToEntityArray(Allocator.Temp);
            try
            {
                int count = segments.Length;
                if (count == 0)
                {
                    _log.Info("[Zone] rebuild: no restricted segments, 0 zones");
                    return;
                }

                // 2) Snapshot each segment's endpoints and index segments by node.
                var endpoints = new Edge[count];
                var nodeToSegments = new Dictionary<Entity, List<int>>(count * 2);
                for (int i = 0; i < count; i++)
                {
                    Edge edge = EntityManager.GetComponentData<Edge>(segments[i]);
                    endpoints[i] = edge;
                    AddToNodeIndex(nodeToSegments, edge.m_Start, i);
                    AddToNodeIndex(nodeToSegments, edge.m_End, i);
                }

                // 3) Flood-fill (BFS) to assign zone ids.
                var zoneOf = new int[count]; // 0 = unassigned
                var zoneSizes = new List<int> { 0 }; // index 0 unused so zone ids line up with list index
                var queue = new Queue<int>();
                int currentZone = 0;

                for (int seed = 0; seed < count; seed++)
                {
                    if (zoneOf[seed] != 0)
                    {
                        continue;
                    }

                    currentZone++;
                    zoneSizes.Add(0);
                    zoneOf[seed] = currentZone;
                    queue.Enqueue(seed);

                    while (queue.Count > 0)
                    {
                        int current = queue.Dequeue();
                        zoneSizes[currentZone]++;

                        Edge edge = endpoints[current];
                        VisitNeighbours(nodeToSegments, edge.m_Start, currentZone, zoneOf, queue);
                        VisitNeighbours(nodeToSegments, edge.m_End, currentZone, zoneOf, queue);
                    }
                }

                // 4) Write membership onto each segment.
                for (int i = 0; i < count; i++)
                {
                    EntityManager.AddComponentData(segments[i], new ResidentOnlyZoneMember { ZoneId = zoneOf[i] });
                }

                // 5) Create one header entity per zone.
                for (int zone = 1; zone <= currentZone; zone++)
                {
                    Entity header = EntityManager.CreateEntity();
                    EntityManager.AddComponentData(header, new ResidentOnlyZone
                    {
                        ZoneId = zone,
                        SegmentCount = zoneSizes[zone],
                    });
                }

                _log.Info($"[Zone] rebuild complete: {count} restricted segment(s) across {currentZone} zone(s)");
            }
            finally
            {
                segments.Dispose();
            }
        }

        /// <summary>Adds a segment index to the per-node bucket, creating the bucket on first use.</summary>
        private static void AddToNodeIndex(Dictionary<Entity, List<int>> index, Entity node, int segmentIndex)
        {
            if (node == Entity.Null)
            {
                return;
            }

            if (!index.TryGetValue(node, out List<int> list))
            {
                list = new List<int>(2);
                index[node] = list;
            }

            list.Add(segmentIndex);
        }

        /// <summary>
        /// Enqueues every not-yet-assigned restricted segment sharing <paramref name="node"/>,
        /// labelling each with <paramref name="zone"/>.
        /// </summary>
        private static void VisitNeighbours(
            Dictionary<Entity, List<int>> index,
            Entity node,
            int zone,
            int[] zoneOf,
            Queue<int> queue)
        {
            if (node == Entity.Null || !index.TryGetValue(node, out List<int> neighbours))
            {
                return;
            }

            for (int i = 0; i < neighbours.Count; i++)
            {
                int neighbour = neighbours[i];
                if (zoneOf[neighbour] == 0)
                {
                    zoneOf[neighbour] = zone;
                    queue.Enqueue(neighbour);
                }
            }
        }
    }
}
