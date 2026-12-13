# Installation

> All paths below are relative to your local clone of this repository.
> Replace `<GAME_ROOT>` with the folder of your Unity game.

## Requirements

- A Unity game with **BepInEx 5/6** or **MelonLoader 0.6+** installed (IL2CPP or Mono)
- **Node.js 20+** (MCP Server)
- **.NET SDK** (building the C# bridge)

UnityExplorer itself is not required at runtime; the bridge ships its own Mono.CSharp (`mcs.dll`).
Prebuilt DLLs are attached to [Releases](https://github.com/OmaruKoma/UnityExplorerMCP/releases)
if you would rather skip the build.

## Prebuilt packages

Download the bridge matching your loader and runtime and the server from [v1.5.0](https://github.com/OmaruKoma/UnityExplorerMCP/releases/tag/v1.5.0). Extract both DLLs together into the destination in Step 2 and restart the game. Extract `unity-explorer-mcp-server-1.5.0.zip` separately and run `npm ci --omit=dev` inside the extracted server folder. In Step 3, replace the entire `<REPO_PATH>/mcp-server` prefix with that folder’s absolute path. The optional Skill is in `skills/unity-explorer/`.

## Step 1: Build from source

```powershell
git clone https://github.com/OmaruKoma/UnityExplorerMCP.git
cd UnityExplorerMCP
.\build.ps1
```

Build backends separately if needed:

```powershell
.\build.ps1 -Backend IL2CPP            # dist/il2cpp/MCPBridge.IL2CPP.dll
.\build.ps1 -Backend Mono              # dist/mono/MCPBridge.Mono.dll (BepInEx 6 Unity Mono)
.\build.ps1 -Backend MonoBepInEx5      # dist/mono-bepinex5/MCPBridge.Mono.dll (BepInEx 5)
.\build.ps1 -Backend MelonLoader       # dist/melonloader/MCPBridge.MelonLoader.dll (ML Mono)
.\build.ps1 -Backend MelonLoaderIL2CPP # dist/melonloader-il2cpp/MCPBridge.MelonLoader.IL2CPP.dll
.\build.ps1 -Backend Server            # mcp-server only
```

Reference assemblies resolve from environment variables (no hardcoded paths):

| Variable | Meaning | Default |
|---|---|---|
| `UNITY_GAME_DIR` | IL2CPP game root with `BepInEx/` | — (required for IL2CPP builds) |
| `MONO_REF_ROOT` | BepInEx Mono refs (`BepInEx/`, `UnityEngine.dll`, `mcs.dll`) | `UnityExplorer/lib/net35` (sibling checkout) |
| `ML_MONO_REF_ROOT` | Mono game's `<Game>_Data/Managed` folder | — (required for ML Mono) |
| `ML_MONO_LOADER_DIR` | Game's `MelonLoader/net35` folder | — (required for ML Mono) |
| `ML_IL2CPP_REF_ROOT` | Game's `MelonLoader/Il2CppAssemblies` folder | — (required for ML IL2CPP) |
| `ML_IL2CPP_LOADER_DIR` | Game's `MelonLoader/net6` folder | — (required for ML IL2CPP) |

Example:

```powershell
$env:UNITY_GAME_DIR = "<GAME_ROOT>"
.\build.ps1 -Backend IL2CPP
```

## Step 2: Install the bridge DLL

Copy **both** files (the C# engine `mcs.dll` is required for `execute_csharp`):

| Game runtime | Copy from | Copy to |
|---|---|---|
| IL2CPP (BepInEx 6) | `dist/il2cpp/` | `<GAME_ROOT>/BepInEx/plugins/` |
| Mono (BepInEx 6 Unity Mono) | `dist/mono/` | `<GAME_ROOT>/BepInEx/plugins/` |
| Mono (BepInEx 5) | `dist/mono-bepinex5/` | `<GAME_ROOT>/BepInEx/plugins/` |
| IL2CPP (MelonLoader) | `dist/melonloader-il2cpp/` | `<GAME_ROOT>/Mods/` |
| Mono (MelonLoader) | `dist/melonloader/` | `<GAME_ROOT>/Mods/` |

```powershell
Copy-Item "dist\mono-bepinex5\MCPBridge.Mono.dll", "dist\mono-bepinex5\mcs.dll" "<GAME_ROOT>\BepInEx\plugins\"
```

Restart the game after copying (BepInEx loads plugins at startup only).
Confirm in `BepInEx/LogOutput.log`:

```text
MCP Bridge plugin loaded (Mono backend)
```

For MelonLoader, check `MelonLoader/Latest.log` for `MCP Bridge started on port`.

## Step 3: Configure an MCP client

Copy the matching example and replace `<REPO_PATH>` / `<GAME_ROOT_WITH_BEPINEX>`:

- OpenCode: `opencode-example.json` → your `opencode.json`
- Claude Desktop: `claude_desktop_config.example.json` → Claude's config file
- Cursor: `cursor-mcp.example.json` → Cursor's MCP config

Environment variables (all optional except where noted):

| Variable | Default | Purpose |
|---|---|---|
| `UNITY_BRIDGE_URL` | — | Pin one bridge; leave unset to discover running games |
| `UNITY_BRIDGE_PID` | — | Prefer a discovered bridge by process id |
| `UNITY_BRIDGE_TIMEOUT` | `120000` | Server → bridge request timeout (ms) |
| `UNITY_MCP_TRANSPORT` | `stdio` | `stdio` or `http` (`--transport http`) |
| `UNITY_MCP_HTTP_PORT` | `8765` | Streamable HTTP port |
| `UNITY_GAME_ROOT` | — | Game root for `unity_tail_log` auto-detection |
| `UNITY_RESULT_BUDGET` | `120000` | Result budget before largest-array trimming |
| `UNITY_BATCH_BUDGET` | `28000` | Budget for `unity_batch` |
| `MCP_RUN_IN_BACKGROUND` | `true` | Keep the game updating when unfocused. Set to `0` in the game environment to preserve its original setting |
| `MCP_BRIDGE_PORT` | `12345` | Preferred bridge port; walks forward when busy |
| `MCP_PERMISSION_PRESET` | `full` | `read-only` disables write/invoke/execute/trace |
| `MCP_ALLOW_WRITE` / `_INVOKE` / `_EXECUTE` / `_TRACE` | `true` | Per-capability gates |
| `MCP_ARRAY_LIMIT` | `500` | Max inlined array items (bridge) |
| `MCP_OUTPUT_LIMIT` | `8192` | Max string chars before truncation (bridge) |
| `MCP_BYTE_LIMIT` | `32768` | Max raw bytes before truncation (bridge) |

In-game permissions can also live in `BepInEx/config/UnityExplorerMCP.cfg`; see the
README configuration table for the full list.

The 1.5 bridge enables Unity background execution by default, including with read-only permissions. Gameplay and CPU/GPU use may continue when switching windows. To opt out, add `run_in_background=false` to `BepInEx/config/UnityExplorerMCP.cfg` or `UserData/UnityExplorerMCP.cfg` for MelonLoader and restart the game. Use `unity_diagnostics` to compare `background_requested` with the player’s actual `run_in_background` setting.

## Step 4: Run

1. Start the Unity game (BepInEx or MelonLoader, with the MCP Bridge loaded)
2. Start your MCP client (it launches `mcp-server/dist/server.js` via stdio)
3. In the agent, start with `unity_capabilities`, then explore

## Optional Agent Skill

For Codex, copy the complete [unity-explorer](skills/unity-explorer/SKILL.md) directory, including `references/`, into the target workspace at `.agents/skills/unity-explorer/`. Start a new session and ask `$unity-explorer` to confirm the running player's PID and backend. Keep the server and game bridge on the same version. Version 1.5.0 exposes 57 tools. Restart the MCP client after updating the server to refresh the tool list.

## Step 5: Verify

```powershell
npm ci --prefix mcp-server      # install dependencies from the server lockfile
npm test                        # build, catalog, local stub and observation tests
npm run test:bridge             # offline bridge checks, requires .NET 10 SDK
node test.js                    # live tests, invokes methods and writes to the game
node test-tools.js              # MCP tool registration (no game needed)
node verify.js                  # repo file integrity
```

Run backend-specific tests with:

```powershell
$env:UNITY_BACKEND = "Mono"     # or "IL2CPP" (default)
node test.js
```

## Troubleshooting

### Bridge DLL not loaded

- The DLL must match the loader: BepInEx 5 games need the `mono-bepinex5` build
  (a BepInEx 6 build is silently skipped by the BepInEx 5 chainloader — check the
  plugin count in the log). MelonLoader games load from `Mods/` and log to
  `MelonLoader/Latest.log`; use `melonloader` (Mono) or `melonloader-il2cpp`.
- `mcs.dll` must sit next to the bridge DLL or `execute_csharp` is unavailable.

### Requests time out while the game loads

Scene loads block Unity's main thread; the bridge answers again once loading
finishes. Short-timeout tests may fail during loads — re-run when idle.

### `execute_csharp` reports CS0584 (mcs internal error)

The Mono.CSharp compiler enumerates referenced assemblies for extension-method
resolution and chokes on stripped UnityEngine interop stubs (UnityExplorer's own
C# Console has the same quirk). Prefer `foreach` loops over LINQ-on-`Type[]`.

### C# evaluator unavailable (SRE stripped)

Follow UnityExplorer's corelibs procedure
(`https://unity.bepinex.dev/corlibs/`) for your Unity version.

## Uninstall

1. Delete `MCPBridge.*.dll` + `mcs.dll` from the game's `BepInEx/plugins/`
2. Remove the `unity` MCP server entry from your client config
