using Colossal.Logging;
using Game;
using Game.Common;
using Game.Net;
using Game.Prefabs;
using LocalTrafficOnly.Components;
using Unity.Entities;

namespace LocalTrafficOnly.Systems
{
    /// <summary>
    /// Applies/removes the resident-access-only flag on individual road segments in response to
    /// clicks coming from the UI. The UI sets <see cref="PendingToggleEntity"/>; this system
    /// consumes it on the next tool update.
    /// <para>
    /// On every change it keeps the <see cref="ResidentOnlyNode"/> counters on the segment's two
    /// endpoint nodes in sync and flags <see cref="ResidentOnlyZoneSystem"/> for recalculation.
    /// Highways are rejected — only regular road segments can be marked.
    /// </para>
    /// </summary>
    public sealed partial class ResidentOnlyUpgradeSystem : GameSystemBase
    {
        /// <summary>
        /// Set by the UI to request a toggle of the given road segment. Reset to
        /// <see cref="Entity.Null"/> once handled. <see cref="Entity.Null"/> means "nothing pending".
        /// </summary>
        public Entity PendingToggleEntity = Entity.Null;

        private ILog _log;
        private ResidentOnlyZoneSystem _zoneSystem;

        /// <inheritdoc/>
        protected override void OnCreate()
        {
            base.OnCreate();
            _log = Mod.Log;
            _zoneSystem = World.GetOrCreateSystemManaged<ResidentOnlyZoneSystem>();
        }

        /// <inheritdoc/>
        protected override void OnUpdate()
        {
            if (PendingToggleEntity == Entity.Null)
            {
                return;
            }

            Entity segment = PendingToggleEntity;
            PendingToggleEntity = Entity.Null;
            TryToggle(segment);
        }

        /// <summary>
        /// Validates and toggles the resident-only flag on a single segment. Safe to call with a
        /// stale/deleted entity — it is checked for existence and the correct component shape first.
        /// </summary>
        /// <param name="segment">The clicked road segment entity.</param>
        private void TryToggle(Entity segment)
        {
            // Guard against an entity that was deleted between the click and this update.
            if (segment == Entity.Null || !EntityManager.Exists(segment))
            {
                _log.Debug($"[Upgrade] ignored toggle: entity {segment.Index} no longer exists");
                return;
            }

            // Only road segments (Edge) can be marked, never nodes or other entities.
            if (!EntityManager.HasComponent<Edge>(segment))
            {
                _log.Debug($"[Upgrade] ignored toggle: entity {segment.Index} is not a road Edge");
                return;
            }

            if (IsHighway(segment))
            {
                _log.Info($"[Upgrade] rejected toggle: segment {segment.Index} is a highway");
                return;
            }

            Edge edge = EntityManager.GetComponentData<Edge>(segment);
            bool isRestricted = EntityManager.HasComponent<ResidentOnlyRoad>(segment);

            if (isRestricted)
            {
                EntityManager.RemoveComponent<ResidentOnlyRoad>(segment);
                DecrementNode(edge.m_Start);
                DecrementNode(edge.m_End);
                _log.Info($"[Upgrade] cleared resident-only on segment {segment.Index}");
            }
            else
            {
                EntityManager.AddComponent<ResidentOnlyRoad>(segment);
                IncrementNode(edge.m_Start);
                IncrementNode(edge.m_End);
                _log.Info($"[Upgrade] set resident-only on segment {segment.Index}");
            }

            // Mark the segment so the game also re-renders/re-evaluates it where appropriate.
            EntityManager.AddComponentData(segment, default(Updated));

            // Any change invalidates the cached zone layout.
            _zoneSystem.IsDirty = true;
        }

        /// <summary>
        /// Returns true when the segment's road prefab uses highway rules, which makes it ineligible
        /// for the resident-only upgrade. Defaults to "not a highway" when the prefab data is missing.
        /// </summary>
        /// <param name="segment">The road segment entity.</param>
        private bool IsHighway(Entity segment)
        {
            if (!EntityManager.HasComponent<PrefabRef>(segment))
            {
                return false;
            }

            Entity prefab = EntityManager.GetComponentData<PrefabRef>(segment).m_Prefab;
            if (prefab == Entity.Null || !EntityManager.Exists(prefab) || !EntityManager.HasComponent<RoadData>(prefab))
            {
                return false;
            }

            RoadData roadData = EntityManager.GetComponentData<RoadData>(prefab);
            return (roadData.m_Flags & Game.Prefabs.RoadFlags.UseHighwayRules) != 0;
        }

        /// <summary>
        /// Increments (or creates) the <see cref="ResidentOnlyNode"/> counter on a node. No-op for a
        /// null/deleted node so deleting a segment first never crashes the toggle.
        /// </summary>
        /// <param name="node">A road node entity (segment endpoint).</param>
        private void IncrementNode(Entity node)
        {
            if (node == Entity.Null || !EntityManager.Exists(node))
            {
                return;
            }

            if (EntityManager.HasComponent<ResidentOnlyNode>(node))
            {
                ResidentOnlyNode data = EntityManager.GetComponentData<ResidentOnlyNode>(node);
                data.Count++;
                EntityManager.SetComponentData(node, data);
            }
            else
            {
                EntityManager.AddComponentData(node, new ResidentOnlyNode { Count = 1 });
            }
        }

        /// <summary>
        /// Decrements the <see cref="ResidentOnlyNode"/> counter on a node and removes the component
        /// when it reaches zero. No-op for a null/deleted node or one without the component.
        /// </summary>
        /// <param name="node">A road node entity (segment endpoint).</param>
        private void DecrementNode(Entity node)
        {
            if (node == Entity.Null || !EntityManager.Exists(node) || !EntityManager.HasComponent<ResidentOnlyNode>(node))
            {
                return;
            }

            ResidentOnlyNode data = EntityManager.GetComponentData<ResidentOnlyNode>(node);
            data.Count--;
            if (data.Count <= 0)
            {
                EntityManager.RemoveComponent<ResidentOnlyNode>(node);
            }
            else
            {
                EntityManager.SetComponentData(node, data);
            }
        }
    }
}
