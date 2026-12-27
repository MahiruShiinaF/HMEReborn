# HMEReborn v1.0.15 | Native elevators and performance profiling

For SCP: Secret Laboratory 15 and LabAPI 2.0. Based on MapEditorReborn by Michal78900. Maintained by MahiruShiinaF.

## APO 5.0, map loading and tools

- Automatic optimization can represent eligible static decorations without individual server transforms and combine compatible neighboring cubes. Source JSON stays intact. Plugins that need individual transforms can set PreserveTransforms on SchematicSpawning before automatic conversion.
- Spatial indexing and per-player and global byte budgets help prioritize nearby decorations. Schematic caching and prefab cost estimates help schedule repeated loads. SQL history is optional; set PerformanceSqlInstance to an empty string for memory only. Check SchematicCacheDirectory for a writable local path.
- The ToolGun panel adds a dashboard, scanning and telemetry. Stable riding and audio playback were already available in the first beta.

## Highlights for users upgrading from v0.1.0-beta

- Gate A, Server Room (Cargo) and Nuke now use separate EPO 2.0 cost profiles when AutoOptimization is enabled. Loading a cargo lift no longer contributes to the same generic estimate as loading a Gate A lift. Runtime diagnostics identify the family and individual lift.
- Cargo and Nuke switch directly to the arrival curve at the midpoint. This fixes the brief slowdown and catch-up step seen during travel.
- ReplaceNative recalculates landing door heights when taking over a lift and restores the original doors and cabin on unload.
- Gate A supports paired cabin and waypoint updates for riders and observers. Both landings were checked for entry and exit.

## Downloads

Use HMEReborn-v1.0.15-Server.zip for installation or HMEReborn-v1.0.15-Source.zip to build the plugin. Check SHA256SUMS.txt against the downloaded archive. The separate HMEReborn-v1.0.15-Unity-Prefabs.zip contains 295 .prefab files under 00_基础预制件 (01 through 06, including both 04 folders). Category 07 is excluded. This is not a standalone Unity project. No .meta files, scripts or external dependencies are included. Import into a compatible project and check references before use. See NOTICE.md inside the server and source archives for credits and dependency versions.

## Upgrade

Save your configuration and schematics. Stop the server, replace HMEReborn.dll in LabAPI/plugins/PORT/, keep compatible dependencies installed in LabAPI/dependencies and remove any duplicate ProjectMER.dll and restart. Check the startup log for v1.0.15. Use `mp perf elevator profile 30` during a ride to collect a 30-second sample. Use ReplaceNative or ReuseFreeGroup on live servers. Independent is for isolated testing.

## Validation and limits

The isolated server completed Gate A in both directions and four trips each for Cargo and Nuke. All monitored cabin and waypoint pairs had zero split frames. All three cabins, six landing doors and three ride frames were released. These checks measure server behavior; client rendering and network conditions can still affect perceived smoothness. No percentage speedup is claimed.

SHA-256 (HMEReborn.dll): B04E4350136A3A3F17B6B4B4ACA58B8E2FB0BB2490EA0C68C74B775AD0868529

## Configuration defaults

AutoOptimization and UseClientSideStaticToys default to true. Decoration budgets default to 32768 bytes per frame globally and 16384 per player. Change SchematicCacheDirectory from F:\SCPSL\HMER15\Cache\Schematics to a writable directory on your host. PerformanceSqlInstance defaults to (localdb)\HMER15. For optional SQL Server history, use Database/Performance.sql from the source archive with your chosen instance. Check status with mp perf auto and mp perf network.
