using System;
using Colossal.Logging;
using Colossal.Mathematics;
using Game;
using Game.Net;
using Game.Prefabs;
using Game.Rendering;
using Game.Tools;
using LocalTrafficOnly.Components;
using Unity.Collections;
using Unity.Entities;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;

namespace LocalTrafficOnly.UI
{
    /// <summary>
    /// Renders the resident-only overlay using the game's built-in <see cref="OverlayRenderSystem"/>
    /// (no custom shaders or assets) and registers a new entry in the info-view list.
    ///
    /// <para>The overlay draws in two situations:</para>
    /// <list type="bullet">
    /// <item><b>Upgrade tool active</b> — every restricted segment is tinted (orange) so you can see
    /// what is already marked while editing.</item>
    /// <item><b>Info view active</b> — restricted segments are coloured per zone and the zone
    /// perimeter (nodes touched by exactly one restricted segment) is drawn as a thicker ring in a
    /// contrasting colour.</item>
    /// </list>
    ///
    /// <para><b>Info-view registration</b> is attempted via <see cref="PrefabSystem"/> in
    /// <see cref="OnCreate"/>; because the infoview prefab API is version sensitive it is wrapped in a
    /// try/catch and the overlay still works (driven by the tool / a manual toggle) if registration
    /// fails. World-space numeric zone labels are intentionally omitted: CS2 does not expose
    /// world-space text to pure C# mods without a custom UI module, which is out of scope.</para>
    /// </summary>
    public sealed partial class ResidentOnlyInfoViewSystem : GameSystemBase
    {
        // Overlay styling.
        private static readonly Color ToolTint = new Color(1f, 0.55f, 0f, 0.65f);       // orange, edit mode
        private static readonly Color BoundaryColor = new Color(0.9f, 0.05f, 0.05f, 1f); // red zone outline
        private const float SegmentWidth = 6f;
        private const float BoundaryDiameter = 12f;

        /// <summary>
        /// Optional manual override so the info-view styling can be forced on without the prefab
        /// registration (useful for testing and as a fallback).
        /// </summary>
        public static bool InfoViewActiveOverride;

        private ILog _log;
        private OverlayRenderSystem _overlay;
        private ToolSystem _toolSystem;
        private PrefabSystem _prefabSystem;

        private EntityQuery _restrictedQuery;
        private EntityQuery _boundaryNodeQuery;

        private InfoviewPrefab _infoviewPrefab;

        /// <inheritdoc/>
        protected override void OnCreate()
        {
            base.OnCreate();
            _log = Mod.Log;
            _overlay = World.GetOrCreateSystemManaged<OverlayRenderSystem>();
            _toolSystem = World.GetOrCreateSystemManaged<ToolSystem>();
            _prefabSystem = World.GetOrCreateSystemManaged<PrefabSystem>();

            _restrictedQuery = GetEntityQuery(
                ComponentType.ReadOnly<ResidentOnlyRoad>(),
                ComponentType.ReadOnly<ResidentOnlyZoneMember>(),
                ComponentType.ReadOnly<Curve>());

            _boundaryNodeQuery = GetEntityQuery(
                ComponentType.ReadOnly<ResidentOnlyNode>(),
                ComponentType.ReadOnly<Node>());

            TryRegisterInfoview();
        }

        /// <summary>
        /// Best-effort registration of an info-view entry. Logs and continues on failure so a single
        /// API mismatch never breaks the rest of the mod.
        /// </summary>
        private void TryRegisterInfoview()
        {
            try
            {
                _infoviewPrefab = ScriptableObject.CreateInstance<InfoviewPrefab>();
                _infoviewPrefab.name = "LocalTrafficOnlyInfoview";
                // Built-in icon path only (no custom asset). Adjust to a valid in-game icon if needed.
                _infoviewPrefab.m_IconPath = "Media/Game/Icons/Traffic.svg";
                _infoviewPrefab.m_Editor = false;

                _prefabSystem.AddPrefab(_infoviewPrefab);
                _log.Info("[InfoView] registered info-view entry");
            }
            catch (Exception e)
            {
                _infoviewPrefab = null;
                _log.Warn($"[InfoView] could not register info-view entry ({e.Message}); " +
                          "overlay still works via the upgrade tool / InfoViewActiveOverride.");
            }
        }

        /// <summary>Returns true when the mod's info view is the active one in the game UI.</summary>
        private bool IsInfoViewActive()
        {
            if (InfoViewActiveOverride)
            {
                return true;
            }

            InfoviewPrefab active = _toolSystem != null ? _toolSystem.activeInfoview : null;
            return active != null && _infoviewPrefab != null && active == _infoviewPrefab;
        }

        /// <inheritdoc/>
        protected override void OnUpdate()
        {
            bool infoView = IsInfoViewActive();
            bool toolActive = ResidentOnlyUISystem.ToolActive;

            if (!infoView && !toolActive)
            {
                return; // nothing to draw
            }

            OverlayRenderSystem.Buffer buffer = _overlay.GetBuffer(out JobHandle dependencies);
            Dependency = JobHandle.CombineDependencies(Dependency, dependencies);

            DrawRestrictedSegments(buffer, infoView);

            if (infoView)
            {
                DrawZoneBoundaries(buffer);
            }
        }

        /// <summary>
        /// Draws every restricted segment. In info-view mode each segment is coloured by its zone;
        /// in tool mode they share the orange edit tint.
        /// </summary>
        private void DrawRestrictedSegments(OverlayRenderSystem.Buffer buffer, bool infoView)
        {
            NativeArray<Entity> segments = _restrictedQuery.ToEntityArray(Allocator.Temp);
            try
            {
                for (int i = 0; i < segments.Length; i++)
                {
                    Entity segment = segments[i];
                    if (!EntityManager.Exists(segment) || !EntityManager.HasComponent<Curve>(segment))
                    {
                        continue; // segment removed since the query snapshot
                    }

                    Curve curve = EntityManager.GetComponentData<Curve>(segment);
                    Color color;
                    if (infoView)
                    {
                        int zoneId = EntityManager.GetComponentData<ResidentOnlyZoneMember>(segment).ZoneId;
                        color = ZoneColor(zoneId);
                    }
                    else
                    {
                        color = ToolTint;
                    }

                    buffer.DrawCurve(color, curve.m_Bezier, SegmentWidth);
                }
            }
            finally
            {
                segments.Dispose();
            }
        }

        /// <summary>
        /// Draws the perimeter of each zone: nodes touched by exactly one restricted segment
        /// (<see cref="ResidentOnlyNode.Count"/> == 1) are the outer boundary and get a thicker ring.
        /// </summary>
        private void DrawZoneBoundaries(OverlayRenderSystem.Buffer buffer)
        {
            NativeArray<Entity> nodes = _boundaryNodeQuery.ToEntityArray(Allocator.Temp);
            try
            {
                for (int i = 0; i < nodes.Length; i++)
                {
                    Entity node = nodes[i];
                    if (!EntityManager.Exists(node) ||
                        !EntityManager.HasComponent<Node>(node) ||
                        !EntityManager.HasComponent<ResidentOnlyNode>(node))
                    {
                        continue;
                    }

                    ResidentOnlyNode marker = EntityManager.GetComponentData<ResidentOnlyNode>(node);
                    if (marker.Count != 1)
                    {
                        continue; // interior node, not on the perimeter
                    }

                    float3 position = EntityManager.GetComponentData<Node>(node).m_Position;
                    buffer.DrawCircle(BoundaryColor, position, BoundaryDiameter);
                }
            }
            finally
            {
                nodes.Dispose();
            }
        }

        /// <summary>
        /// Deterministic, well-separated colour per zone id using the golden-ratio hue trick so
        /// adjacent zone ids look clearly different.
        /// </summary>
        /// <param name="zoneId">The zone id (>= 1).</param>
        private static Color ZoneColor(int zoneId)
        {
            if (zoneId <= 0)
            {
                return Color.gray;
            }

            float hue = math.frac(zoneId * 0.61803398875f);
            Color rgb = Color.HSVToRGB(hue, 0.85f, 1f);
            rgb.a = 0.7f;
            return rgb;
        }
    }
}
