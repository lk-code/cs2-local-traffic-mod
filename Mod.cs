using System.Linq;
using Colossal.IO.AssetDatabase;
using Colossal.Logging;
using Game;
using Game.Modding;
using Game.SceneFlow;
using HarmonyLib;
using LocalTrafficOnly.Localization;
using LocalTrafficOnly.Patches;
using LocalTrafficOnly.Systems;
using LocalTrafficOnly.UI;

namespace LocalTrafficOnly
{
    /// <summary>
    /// Entry point for the "Local Traffic Only" (German: "Anliegerzone") mod.
    /// Implements <see cref="IMod"/> and is discovered/loaded by the Colossal Order modding API.
    /// Responsible for: applying Harmony patches, registering ECS systems in the correct update
    /// phases and adding localization sources.
    /// </summary>
    public sealed class Mod : IMod
    {
        /// <summary>Unique Harmony identifier used when patching and un-patching the game.</summary>
        public const string HarmonyId = "com.lkcode.localtrafficonly";

        /// <summary>Shared logger for the whole mod. Prefixed log lines make in-game debugging easier.</summary>
        public static readonly ILog Log = LogManager
            .GetLogger("LocalTrafficOnly")
            .SetShowsErrorsInUI(false);

        private Harmony _harmony;

        /// <summary>
        /// Called by the game when the mod is loaded. Wires up patches, systems and localization.
        /// </summary>
        /// <param name="updateSystem">Game-provided helper used to schedule systems into update phases.</param>
        public void OnLoad(UpdateSystem updateSystem)
        {
            Log.Info($"[{nameof(Mod)}] {nameof(OnLoad)} starting");

            if (GameManager.instance.modManager.TryGetExecutableAsset(this, out ExecutableAsset asset))
            {
                Log.Info($"[{nameof(Mod)}] loaded from \"{asset.path}\"");
            }

            // --- Localization (English + German "Anliegerzone") ---
            GameManager.instance.localizationManager.AddSource("en-US", new LocaleEN());
            GameManager.instance.localizationManager.AddSource("de-DE", new LocaleDE());

            // --- Harmony patches ---
            // The pathfinding patch is applied manually (rather than via PatchAll) so it can fail
            // gracefully if the targeted internal method cannot be resolved on this game version.
            _harmony = new Harmony(HarmonyId);
            PathfindPatch.Apply(_harmony);
            Log.Info($"[{nameof(Mod)}] Harmony reports {_harmony.GetPatchedMethods().Count()} patched method(s)");

            // --- ECS systems ---
            // Upgrade tool reacts to clicks during the tool phase.
            updateSystem.UpdateAt<ResidentOnlyUpgradeSystem>(SystemUpdatePhase.ToolUpdate);
            // Zone recalculation runs in the simulation phase (only does work when marked dirty).
            updateSystem.UpdateAt<ResidentOnlyZoneSystem>(SystemUpdatePhase.GameSimulation);
            // Traffic system refreshes the component lookups the pathfinding patch reads from.
            updateSystem.UpdateAt<ResidentOnlyTrafficSystem>(SystemUpdatePhase.GameSimulation);
            // UI bindings + raycast selection during the UI phase.
            updateSystem.UpdateAt<ResidentOnlyUISystem>(SystemUpdatePhase.UIUpdate);
            // Overlay drawing during rendering.
            updateSystem.UpdateAt<ResidentOnlyInfoViewSystem>(SystemUpdatePhase.Rendering);

            Log.Info($"[{nameof(Mod)}] {nameof(OnLoad)} complete");
        }

        /// <summary>
        /// Called by the game when the mod is unloaded. Removes all Harmony patches owned by this mod.
        /// </summary>
        public void OnDispose()
        {
            Log.Info($"[{nameof(Mod)}] {nameof(OnDispose)}");
            _harmony?.UnpatchAll(HarmonyId);
            _harmony = null;
        }
    }
}
