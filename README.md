# Local Traffic Only (Anliegerzone)

Local Traffic Only adds a new road upgrade to Cities: Skylines 2 that lets you mark streets as
resident-access-only. Connected marked streets automatically form a zone — vehicles may only enter
if their trip's origin or destination lies within that zone. Emergency services, public transit,
garbage trucks, police, and all other city-owned vehicles are always exempt. Zones are defined
freely by the player and persist across saves.

> **German:** the upgrade is called *"Anliegerzone"* in the German locale.

---

## How it works

### Persistence (saved)
Exactly one thing is saved per road segment: a tag component
[`ResidentOnlyRoad`](Components/ResidentOnlyComponents.cs). It implements
`Colossal.Serialization.Entities.IEmptySerializable`, which is the mechanism CS2 uses to include a
tag component in the savegame automatically — no custom save system. Everything else is rebuilt at
runtime and is deliberately **not** serializable.

### Runtime (rebuilt on every load)
On load (and after any edit) [`ResidentOnlyZoneSystem`](Systems/ResidentOnlyZoneSystem.cs) runs a
flood-fill (BFS) over all `ResidentOnlyRoad` segments. Two restricted segments are in the same zone
if they share a road node — the node itself does **not** need to be restricted, so driving straight
through a normal intersection keeps you in the same zone. Each zone gets a sequential `ZoneId` from 1.
Results are written as:
- [`ResidentOnlyZoneMember { ZoneId }`](Components/ResidentOnlyComponents.cs) on each segment,
- one [`ResidentOnlyZone { ZoneId, SegmentCount }`](Components/ResidentOnlyComponents.cs) header
  entity per zone (for the UI),
- [`ResidentOnlyNode { Count }`](Components/ResidentOnlyComponents.cs) on each node touched by a
  restricted segment (`Count == 1` ⇒ on the zone perimeter, `>= 2` ⇒ interior).

### Enforcement
The rule itself lives in [`ResidentOnlyTrafficSystem.IsAllowed`](Systems/ResidentOnlyTrafficSystem.cs):

1. Segment not restricted → allowed.
2. Vehicle is exempt → allowed.
3. Trip origin **or** destination is in the same zone → allowed.
4. Otherwise → blocked (the pathfinder is told the segment costs `float.MaxValue / 2`).

**Exempt** (always allowed, detected purely by component presence, never by name): anything with
`PublicTransport` (bus, tram, subway, train, ferry), plus `PoliceCar`, `Ambulance`, `FireEngine`,
`GarbageTruck`, `Hearse`, `MaintenanceVehicle`, `PostVan`, `ParkMaintenanceVehicle`.
**Not exempt:** private cars, delivery/cargo trucks, and taxis. Pedestrians and cyclists do not use
road pathfinding and are unaffected.

---

## Project structure

```
.
├── Mod.cs                              IMod entry: Harmony init, system registration, localization
├── mod.json                           PDX Mods metadata
├── LocalTrafficOnly.csproj            Build (needs the CS2 modding toolchain)
├── Components/
│   └── ResidentOnlyComponents.cs      ResidentOnlyRoad / ZoneMember / Zone / Node
├── Systems/
│   ├── ResidentOnlyUpgradeSystem.cs   Toggle flag, reject highways, node counters
│   ├── ResidentOnlyZoneSystem.cs      BFS flood-fill → zones
│   └── ResidentOnlyTrafficSystem.cs   Exemption + allow/block decision + lookups
├── Patches/
│   └── PathfindPatch.cs               Harmony patch over the pathfinding cost
├── UI/
│   ├── ResidentOnlyUISystem.cs        Upgrade tool: bindings + raycast selection
│   └── ResidentOnlyInfoView.cs        Overlay (built-in OverlayRenderSystem) + info-view entry
└── Localization/
    ├── LocaleKeys.cs                  Shared key constants
    ├── LocaleEN.cs                    English strings
    └── LocaleDE.cs                    German strings ("Anliegerzone")
```

---

## Building

This is a code mod for Cities: Skylines 2 and needs the official **Colossal Order Modding
Toolchain**, which installs with the game on Windows and exposes two MSBuild variables:

- `CSII_TOOLPATH` — toolchain dir (provides `Mod.props` / `Mod.targets`, references, deploy)
- `CSII_GAMEPATH` — game install dir (`…/Cities Skylines II`)

With the toolchain installed:

```powershell
dotnet build LocalTrafficOnly.csproj -c Release
```

`Mod.targets` deploys the built assembly to your local mods folder. If only `CSII_GAMEPATH` is set,
the `.csproj` falls back to referencing the game assemblies directly from
`Cities2_Data\Managed\` so it still compiles.

---

## ⚠️ Status & verification caveats

This source tree was written against the documented CS2 / Colossal Order modding API and the
conventions used by established code mods. **It has not been compiled or run** in this environment —
the machine it was authored on has no CS2 install, game DLLs, or modding toolchain. Treat the
following as a "wire-up and verify" checklist against your installed game version before release.
Everything is written to fail safe (guards + try/catch + graceful no-ops) rather than crash.

| Area | File | What to confirm |
| --- | --- | --- |
| **Pathfinding hook** | `Patches/PathfindPatch.cs` | **Most important.** Enforcement is fully wired (no stub): the patch resolves CS2's per-edge cost method (heuristic scan + candidate list), reads the routing context by reflection, calls `ResidentOnlyTrafficSystem.IsAllowed`, and raises the cost to `float.MaxValue/2` when disallowed — failing **open** on any uncertainty so it never traps an emergency vehicle. On the first hit it logs the exact instance/argument shape and the mapping it chose; correct it via the `*Hints` arrays if needed. **One real caveat:** that method is normally **Burst-compiled** (native), so a managed postfix won't fire under Burst. To verify/run now, launch with `--burst-disable-compilation`; for release, port the same check into the job via a Harmony **transpiler** (the data layer is already Burst-safe). |
| **Toolbar button** | `UI/ResidentOnlyUISystem.cs` | The C# bindings (`localTrafficOnly.toolActive` / `toggleTool` / `applyHovered`) and all selection logic are here, but CS2 renders toolbar items from its JS UI layer. Surfacing a button in the road-upgrade row needs a small companion JS UI module binding to these. The native apply-action path works without JS once the tool flag is on. Confirm `InputManager.FindAction("Tool", "Apply")`. |
| **Raycast masks** | `UI/ResidentOnlyUISystem.cs` | Confirm `ToolRaycastSystem` + `TypeMask.Net` / `Layer.Road` / `CollisionMask`. A `ToolBaseSystem` subclass is the more robust long-term approach than a UI-driven raycast. |
| **Highway flag** | `Systems/ResidentOnlyUpgradeSystem.cs` | Confirm highways are identified by `RoadData.m_Flags & RoadFlags.UseHighwayRules`. |
| **Vehicle components** | `Systems/ResidentOnlyTrafficSystem.cs` | Confirm the `Game.Vehicles` type names (e.g. `FireEngine` vs `FireTruck`). |
| **Overlay drawing** | `UI/ResidentOnlyInfoView.cs` | Confirm `OverlayRenderSystem.Buffer.DrawCurve(Color, Bezier4x3, float)` / `DrawCircle(Color, float3, float)` overloads. |
| **Info-view entry** | `UI/ResidentOnlyInfoView.cs` | `InfoviewPrefab` registration is best-effort + try/catch. Confirm fields / `PrefabSystem.AddPrefab`. Falls back to overlay-via-tool and `InfoViewActiveOverride`. |
| **Update phases** | `Mod.cs` | Confirm `SystemUpdatePhase` values (`ToolUpdate`, `GameSimulation`, `UIUpdate`, `Rendering`). |

---

## Out of scope (per spec)
Physical road signs/props, custom textures/icons/models, any UI beyond the upgrade button and info
view, multiplayer / scenario editor support.

## License
MIT — see [LICENSE](LICENSE).
