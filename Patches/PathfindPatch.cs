using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using Colossal.Logging;
using HarmonyLib;
using LocalTrafficOnly.Systems;
using Unity.Entities;

namespace LocalTrafficOnly.Patches
{
    /// <summary>
    /// Harmony enforcement of the resident-only rule: it raises the per-segment traversal cost of a
    /// restricted segment to <see cref="BlockedCost"/> for any vehicle whose trip neither starts nor
    /// ends in that zone (and that is not exempt), so the car pathfinder routes around it. The actual
    /// yes/no decision is delegated to <see cref="ResidentOnlyTrafficSystem.IsAllowed"/>.
    ///
    /// <para><b>How this hooks CS2.</b> CS2 computes path cost per edge inside the
    /// <c>Game.Pathfind</c> search job. This class resolves that cost method on the loaded game
    /// assembly — first heuristically (a <c>float</c>-returning method whose name contains "cost" on a
    /// <c>*FindPath*</c> job type), then via a fixed candidate list — and post-fixes it. The routing
    /// context (vehicle, current segment, trip origin/destination) is read from the job instance and
    /// the call arguments by reflection, so the patch <b>compiles without the game DLLs</b> and adapts
    /// to field renames across versions. On the very first hit it logs the exact struct/argument shape
    /// and the mapping it chose; if that mapping is wrong, tweak the <c>*Hints</c> arrays below — no
    /// recompilation guesswork needed.</para>
    ///
    /// <para><b>The one real caveat — Burst.</b> That cost method is normally <c>[BurstCompile]</c>d to
    /// native code, and a managed Harmony postfix cannot intercept native code. So:
    /// <list type="bullet">
    /// <item><b>To verify/run enforcement now:</b> launch the game with
    /// <c>--burst-disable-compilation</c>. The method then runs as managed IL, this postfix fires, and
    /// the rule is enforced (at a performance cost — fine for testing/single-feature play).</item>
    /// <item><b>For a release build:</b> port the same <see cref="ResidentOnlyTrafficSystem.IsAllowed"/>
    /// check into the job via a Harmony <i>transpiler</i> (it injects Burst-safe IL — the check only
    /// reads <c>ComponentLookup</c>s, which are Burst-compatible). The data layer is already
    /// Burst-safe, so that is a drop-in upgrade.</item>
    /// </list>
    /// Everything fails <b>open</b> (allow) on any uncertainty, so a wrong mapping or a missing context
    /// never traps an ambulance — the worst case is "no enforcement", never "wrong enforcement".</para>
    /// </summary>
    public static class PathfindPatch
    {
        /// <summary>
        /// Cost returned for a blocked segment. Large enough that the pathfinder never picks it, but
        /// not <see cref="float.MaxValue"/> itself so cost sums along a path can't overflow to
        /// infinity/NaN and destabilise comparisons.
        /// </summary>
        public const float BlockedCost = float.MaxValue / 2f;

        /// <summary>Master switch for enforcement. Exposed so it can be wired to a mod setting later.</summary>
        public static bool EnforcementEnabled = true;

        // --- Field/argument name hints used to map the reflected context. Edit these (no recompile of
        // the logic needed) if the first-hit diagnostic shows a different layout on your game version. ---

        /// <summary>Instance field name fragments that identify the trip's origin segment/owner.</summary>
        public static string[] OriginHints = { "source", "start", "origin", "from", "owner" };

        /// <summary>Instance field name fragments that identify the trip's destination segment.</summary>
        public static string[] DestinationHints = { "target", "dest", "end", "to", "goal" };

        /// <summary>Field name fragments that identify the routed vehicle entity (for exemption checks).</summary>
        public static string[] VehicleHints = { "vehicle", "owner", "source", "creature", "entity" };

        /// <summary>Argument name/value fragments that identify the segment currently being evaluated.</summary>
        public static string[] SegmentHints = { "edge", "lane", "current", "candidate", "segment", "node" };

        // Fixed fallbacks tried only if the heuristic search finds nothing.
        private static readonly (string Type, string Method)[] Candidates =
        {
            ("Game.Pathfind.PathfindCarSystem", "GetCost"),
            ("Game.Pathfind.CarPathfindSystem", "GetCost"),
            ("Game.Pathfind.PathfindSystem", "GetCost"),
            ("Game.Pathfind.PathUtils", "GetCost"),
        };

        private static ILog Log => Mod.Log;
        private static bool _shapeLogged;

        /// <summary>
        /// Resolves and patches the pathfinding cost method. Never throws — on failure it logs and
        /// leaves the game unpatched (the rest of the mod still works; only enforcement is inactive).
        /// </summary>
        /// <param name="harmony">The mod's Harmony instance.</param>
        public static void Apply(Harmony harmony)
        {
            try
            {
                MethodBase target = ResolveTarget();
                if (target == null)
                {
                    Log.Warn("[Patch] no pathfinding cost method resolved — enforcement INACTIVE. " +
                             "Check the candidate names / heuristic in PathfindPatch.cs against this game version.");
                    return;
                }

                MethodInfo postfix = typeof(PathfindPatch)
                    .GetMethod(nameof(CostPostfix), BindingFlags.Static | BindingFlags.NonPublic);

                harmony.Patch(target, postfix: new HarmonyMethod(postfix));
                Log.Info($"[Patch] patched {target.DeclaringType?.FullName}.{target.Name} " +
                         $"(returns {(target as MethodInfo)?.ReturnType.Name})");

                WarnIfBurstEnabled();
            }
            catch (Exception e)
            {
                Log.Warn($"[Patch] failed to apply pathfinding patch: {e}");
            }
        }

        /// <summary>
        /// Finds the cost method: first a heuristic scan of the game assembly (float-returning method
        /// named like a cost function on a <c>*FindPath*</c> job type), then the fixed candidate list.
        /// </summary>
        private static MethodBase ResolveTarget()
        {
            Assembly gameAsm = AccessTools.TypeByName("Game.Pathfind.PathfindSystem")?.Assembly
                               ?? AccessTools.TypeByName("Game.GameSystemBase")?.Assembly;

            if (gameAsm != null)
            {
                IEnumerable<Type> types;
                try
                {
                    types = gameAsm.GetTypes();
                }
                catch (ReflectionTypeLoadException ex)
                {
                    types = ex.Types.Where(t => t != null);
                }

                foreach (Type t in types.Where(t =>
                             t.Namespace == "Game.Pathfind" &&
                             t.Name.IndexOf("FindPath", StringComparison.OrdinalIgnoreCase) >= 0))
                {
                    MethodInfo m = t
                        .GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
                        .FirstOrDefault(x => x.ReturnType == typeof(float) &&
                                             x.Name.IndexOf("cost", StringComparison.OrdinalIgnoreCase) >= 0);
                    if (m != null)
                    {
                        Log.Info($"[Patch] heuristic match: {t.FullName}.{m.Name}");
                        return m;
                    }
                }
            }

            foreach ((string typeName, string methodName) in Candidates)
            {
                Type type = AccessTools.TypeByName(typeName);
                MethodInfo method = type == null
                    ? null
                    : AccessTools.GetDeclaredMethods(type)
                        .FirstOrDefault(m => m.Name == methodName && m.ReturnType == typeof(float));
                if (method != null)
                {
                    return method;
                }
            }

            return null;
        }

        /// <summary>
        /// Postfix on the resolved cost method. Raises the cost to <see cref="BlockedCost"/> when the
        /// routed vehicle is not allowed on the evaluated segment. Fails open on any uncertainty.
        /// </summary>
        /// <param name="__result">Cost computed by the original method (modified in place).</param>
        /// <param name="__instance">The job/system instance the method ran on (carries trip endpoints).</param>
        /// <param name="__args">All arguments passed to the original method (carry the current segment).</param>
        /// <param name="__originalMethod">The patched method (used for the one-time diagnostic).</param>
        private static void CostPostfix(ref float __result, object __instance, object[] __args, MethodBase __originalMethod)
        {
            if (!EnforcementEnabled || __result >= BlockedCost)
            {
                return;
            }

            ResidentOnlyTrafficSystem traffic = ResidentOnlyTrafficSystem.Instance;
            if (traffic == null)
            {
                return;
            }

            if (!_shapeLogged)
            {
                LogShapeOnce(__instance, __args, __originalMethod);
            }

            if (!TryExtractContext(__instance, __args, out Entity vehicle, out Entity segment, out Entity origin, out Entity destination))
            {
                return; // not enough context — fail open
            }

            // Cheap early-out: only restricted segments can ever be blocked.
            if (traffic.GetZone(segment) == 0)
            {
                return;
            }

            // Without a confirmed vehicle entity we cannot verify exemption, so fail open rather than
            // risk blocking an emergency/service vehicle.
            if (vehicle == Entity.Null)
            {
                return;
            }

            if (!traffic.IsAllowed(vehicle, segment, origin, destination))
            {
                __result = BlockedCost;
            }
        }

        /// <summary>
        /// Reads the routing context out of the job instance and arguments by reflection. The current
        /// segment is taken from the arguments (the edge being evaluated is normally a parameter); the
        /// trip endpoints and vehicle from the instance fields, matched via the <c>*Hints</c> arrays.
        /// Returns true only when a segment and at least one trip endpoint were found.
        /// </summary>
        private static bool TryExtractContext(object instance, object[] args,
            out Entity vehicle, out Entity segment, out Entity origin, out Entity destination)
        {
            vehicle = segment = origin = destination = Entity.Null;

            List<KeyValuePair<string, Entity>> instanceFields = CollectEntities(instance, "");
            List<KeyValuePair<string, Entity>> argFields = new List<KeyValuePair<string, Entity>>();
            if (args != null)
            {
                for (int i = 0; i < args.Length; i++)
                {
                    if (args[i] is Entity direct)
                    {
                        argFields.Add(new KeyValuePair<string, Entity>($"arg{i}", direct));
                    }
                    argFields.AddRange(CollectEntities(args[i], $"arg{i}."));
                }
            }

            segment = Pick(argFields, SegmentHints);
            if (segment == Entity.Null)
            {
                segment = argFields.Select(k => k.Value).FirstOrDefault(v => v != Entity.Null);
            }

            origin = Pick(instanceFields, OriginHints);
            destination = Pick(instanceFields, DestinationHints);
            vehicle = Pick(instanceFields, VehicleHints);
            if (vehicle == Entity.Null)
            {
                vehicle = origin; // the path owner is frequently the trip source
            }

            return segment != Entity.Null && (origin != Entity.Null || destination != Entity.Null);
        }

        /// <summary>
        /// Collects all <see cref="Entity"/>-typed fields of <paramref name="container"/>, descending
        /// one level into nested value-type fields (e.g. a PathNode wrapping an entity).
        /// </summary>
        private static List<KeyValuePair<string, Entity>> CollectEntities(object container, string prefix)
        {
            var result = new List<KeyValuePair<string, Entity>>();
            if (container == null)
            {
                return result;
            }

            Type type = container.GetType();
            if (type == typeof(Entity))
            {
                result.Add(new KeyValuePair<string, Entity>(prefix.TrimEnd('.'), (Entity)container));
                return result;
            }

            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            foreach (FieldInfo f in type.GetFields(flags))
            {
                object value;
                try
                {
                    value = f.GetValue(container);
                }
                catch
                {
                    continue;
                }

                if (f.FieldType == typeof(Entity))
                {
                    result.Add(new KeyValuePair<string, Entity>(prefix + f.Name, (Entity)value));
                }
                else if (value != null && f.FieldType.IsValueType && !f.FieldType.IsPrimitive && !f.FieldType.IsEnum)
                {
                    foreach (FieldInfo nf in f.FieldType.GetFields(flags))
                    {
                        if (nf.FieldType == typeof(Entity))
                        {
                            try
                            {
                                result.Add(new KeyValuePair<string, Entity>($"{prefix}{f.Name}.{nf.Name}", (Entity)nf.GetValue(value)));
                            }
                            catch
                            {
                                /* ignore unreadable nested field */
                            }
                        }
                    }
                }
            }

            return result;
        }

        /// <summary>Returns the first non-null entity whose field name contains any of the hints.</summary>
        private static Entity Pick(List<KeyValuePair<string, Entity>> fields, string[] hints)
        {
            foreach (string hint in hints)
            {
                foreach (KeyValuePair<string, Entity> kv in fields)
                {
                    if (kv.Value != Entity.Null && kv.Key.IndexOf(hint, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        return kv.Value;
                    }
                }
            }

            return Entity.Null;
        }

        /// <summary>
        /// Logs the exact instance/argument shape and the chosen mapping the first time the patch is
        /// hit, so the mapping can be confirmed/corrected on the actual game version.
        /// </summary>
        private static void LogShapeOnce(object instance, object[] args, MethodBase method)
        {
            _shapeLogged = true;

            var sb = new StringBuilder();
            sb.AppendLine($"[Patch] FIRST HIT on {method?.DeclaringType?.FullName}.{method?.Name}");
            sb.AppendLine($"[Patch]   instance type: {instance?.GetType().FullName ?? "<static>"}");
            sb.AppendLine("[Patch]   instance Entity fields:");
            foreach (KeyValuePair<string, Entity> kv in CollectEntities(instance, ""))
            {
                sb.AppendLine($"[Patch]     {kv.Key} = {kv.Value.Index}:{kv.Value.Version}");
            }

            sb.AppendLine($"[Patch]   argument count: {args?.Length ?? 0}");
            if (args != null)
            {
                for (int i = 0; i < args.Length; i++)
                {
                    sb.AppendLine($"[Patch]     arg{i}: {args[i]?.GetType().FullName ?? "null"}");
                }
            }

            TryExtractContext(instance, args, out Entity v, out Entity s, out Entity o, out Entity d);
            sb.AppendLine($"[Patch]   auto-mapping -> vehicle={v.Index} segment={s.Index} origin={o.Index} destination={d.Index}");
            sb.AppendLine("[Patch]   If this mapping looks wrong, edit the *Hints arrays in PathfindPatch.cs.");
            Log.Info(sb.ToString());
        }

        /// <summary>
        /// Logs a clear warning if Burst compilation is enabled, because the managed postfix will then
        /// almost certainly never run. Best-effort via reflection so it never breaks if the API moves.
        /// </summary>
        private static void WarnIfBurstEnabled()
        {
            try
            {
                Type burst = AccessTools.TypeByName("Unity.Burst.BurstCompiler");
                object options = burst?.GetProperty("Options", BindingFlags.Public | BindingFlags.Static)?.GetValue(null);
                object enabled = options?.GetType().GetProperty("EnableBurstCompilation")?.GetValue(options);
                if (enabled is bool b && b)
                {
                    Log.Warn("[Patch] Burst compilation is ENABLED — the pathfinding cost runs as native code, " +
                             "so this managed postfix will most likely NOT fire. To verify/activate enforcement, " +
                             "launch with '--burst-disable-compilation' (dev) or port the check into the job via a " +
                             "transpiler (release). See PathfindPatch.cs remarks.");
                }
            }
            catch
            {
                /* best effort only */
            }
        }
    }
}
