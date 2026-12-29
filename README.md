# Unity MCP — AI Assistant Integration for Unity Editor

![Unity 2022.3+](https://img.shields.io/badge/Unity-2022.3%2B-black?logo=unity)
![Unity 6 Compatible](https://img.shields.io/badge/Unity%206-Compatible-brightgreen?logo=unity)
![Release](https://img.shields.io/github/v/tag/iAcolyte/UnityMCP?label=version)
![Platform](https://img.shields.io/badge/platform-Windows%20%7C%20Linux-blue)

Unity-native [Model Context Protocol](https://modelcontextprotocol.io/) (MCP) server for AI-powered game development. Connect Claude, Codex, Cursor, and other AI assistants directly to the Unity Editor — no Node.js, Python, or external runtimes required. Install the package and start building.

---

### Release platforms

This fork publishes Windows x64 and Linux x64 plugins. On macOS, build the plugin from source with `Proxy~/build_macos.sh` and install the local package.

### New in v3.0

Releases now ship on a dedicated `latest` branch, and every native plugin in them is built by CI. **If you installed with a `?path=/Package` URL, update it**; see [Upgrading from 2.x](#upgrading-from-2x).

---

## Performance investigation

Agents can request the complete workflow with `get_unity_guide` and `{"topic":"profiling"}`. Use a repeatable scenario. Check `profiler://state` before recording and keep MCP traffic low during capture. UnityMCP preserves an active Profiler recording.

| Tool | Example arguments | What to check |
|---|---|---|
| `memory_snapshot` | `{}` | Save the Editor counter snapshot ID. |
| `run_profiler` | `{"action":"start","warmup_seconds":1,"duration_seconds":3}` | Save the job ID and reproduce the operation after warmup. |
| `run_profiler` | `{"action":"get_job","job_id":"…"}` | Wait for completion. Verify the source, captured frame count and unavailable frames. |
| `frame_analysis` | `{"job_id":"…","target_fps":72}` | Mean FPS, P50/P95/P99 timings in ms, slowest frames and counts above 13.89 ms. |
| `profile_markers` | `{"job_id":"…","filter":"Physics","sort":"self"}` | Rank main-thread marker costs by self time, inclusive time, peak call or call count. |
| `gc_allocations` | `{"job_id":"…","limit":10}` | Per-frame allocation spikes and direct parents of recorded main-thread GC.Alloc samples. |
| `memory_snapshot` | `{"baseline_id":"…"}` | Compare signed deltas for allocated, reserved, managed used and managed heap bytes. |

Analysis covers up to 500 recent frames retained by Unity. Detailed marker analysis is limited to the newest complete frames within one million main-thread samples. Check `detailed_frames` before interpreting attribution. The frame counter includes allocations outside that scope. Missing timings are null. Percentiles use nearest rank. Over-budget frames do not establish dropped headset frames. Editor counter deltas include profiling overhead and cannot establish a leak by themselves.

Results are retained for five jobs and 16 memory snapshots. Domain reload discards detailed analysis and snapshots. Each poll requires a fresh JSON-RPC ID.

## Scene queries and runtime inspection

These tools read loaded scene components in the Editor. They do not execute supplied C# or require the snippet window. Use them with trusted clients because private fields may contain sensitive data.

1. Call `query_scene` with a component type. Use a fully qualified name if the short name is ambiguous.

   ```json
   {
     "component": "Rigidbody",
     "fields": ["name", "mass", "isKinematic"],
     "where": ["mass < 0.01", "isKinematic == false", "name ~= wire"],
     "include_inactive": true,
     "limit": 20
   }
   ```

   All conditions must match. Use `==`, `!=`, `<`, `<=`, `>`, `>=`, or case-insensitive substring matching with `~=`. Write text without additional quotes. Use `== null` for missing references. Pass `next_offset` as `offset` for the next page. Queries scan matching components again on each call.

2. Use a returned component `id` as `target_id` in `inspect_runtime`. A GameObject ID plus `component` also works if exactly one component matches. Omit `fields` to discover names, then select up to 12.

   ```json
   {"target_id": 1234, "fields": ["mass", "position", "position.y"]}
   ```

   Script fields, including inherited private fields, and auto-properties are available. Native properties use a fixed list. Custom getters are never called. Arrays, lists and dictionaries have bounded previews (`item_limit`, default 8). Unity references return names and IDs.

3. In unpaused Play Mode, start `watch_variables` with the current component ID.

   ```json
   {"action":"start","target_id":1234,"fields":["position.y","isKinematic"],"sample":"FixedUpdate","duration":5}
   ```

   Poll with `{"action":"get_job","job_id":"<returned id>","offset":0,"limit":50}`. Use a new JSON-RPC request ID each time. Use `stop` with the same job ID to finish early. Rows contain game seconds since the first sample, frame number and values in field order. Booleans map to 0 or 1. Statistics cover all samples so far, including the largest absolute jump between consecutive values and its destination index.

   Sampling runs at the end of `FixedUpdate` or `Update`. Pausing suspends sampling. Only one recording is kept, with up to 8 channels and 4096 samples. A new recording or domain reload discards previous results. Retrieve the history before leaving Play Mode.

## Physics, references and prefab comparison

These read-only tools use the same scene IDs as `query_scene`.

| Tool | Example arguments | Result |
|---|---|---|
| `inspect_physics` | `{"target_id":1234,"include_children":true}` | Up to 100 3D bodies, joints and colliders. Vectors are XYZ arrays. Rigidbody forces are accumulated for the next simulation step. Joint reactions are available in Play Mode. |
| `inspect_physics` | `{"target_id":1234,"other_id":5678}` | Geometric penetration, separation vector for the first collider, and collision filter diagnostics. Use collider IDs when a GameObject has multiple colliders. |
| `inspect_physics` | `{}` | The 32-layer collision matrix. |
| `find_references` | `{"target_id":1234}` | Exact references in loaded scenes, including inactive objects, with owner IDs and serialized paths. |
| `find_references` | `{"asset_path":"Assets/Scripts/Runner.cs","scope":"project","folder":"Assets/Prefabs"}` | Direct asset dependencies and serialized fields where available. Asset paths include sub-assets. |
| `find_references` | `{"missing":true}` | Missing scripts and dangling references. Empty optional fields are ignored. |
| `compare_prefabs` | `{"source_path":"Assets/A.prefab","other_path":"Assets/B.prefab"}` | Added, removed and changed objects, components and properties. |
| `compare_prefabs` | `{"instance_id":1234}` | Compare an instance against its nearest prefab, including property overrides. |

Penetration is independent of callbacks and layer policy. A null overlap means the pair has no supported primitive or convex shape. Layer overrides, triggers and kinematic bodies can affect actual simulation results.

For comparison and reference results, pass `next_offset` as `offset` to continue a page. Project searches process 100 asset paths per batch. Pass `next_cursor` as `cursor` and reset the offset to zero to continue, even after an empty batch. Narrow the folder for large projects. Field-level project scans cover prefabs, materials and serialized `.asset` files. Unopened scenes and other formats report file dependencies only for asset path searches. Runtime assignments without serialized backing fields are outside this search.

Across separate prefab assets, children match by name and occurrence and components by type and occurrence. Renaming a child can therefore appear as removal and addition. Scene instances use prefab source identity. Internal object references are compared relative to each root.

## Local C# snippets

The `csharp-exec` tool uses the Unity Editor's bundled Roslyn compiler. Tested with Unity 6000.3.16f1 on Windows. The tool requires a loopback listener and explicit approval for each snippet.

1. Start Unity MCP with Remote Access off. In **Status**, open **Review C# snippets…** and leave it open.
2. Send `csharp-exec` a method body such as `{"code":"await Task.Yield(); return Selection.activeGameObject;"}` or an expression such as `{"code":"Selection.gameObjects.Length","expression":true}`.
3. Read the entire snippet in Unity and click **Run once** or **Cancel**. Closing the window cancels pending work.
4. Poll the same tool with `{"job_id":"<returned id>"}` and a fresh JSON-RPC request ID each time. The server keeps only the latest job until domain reload.

Optional `target_id` resolves a Unity object as `target`. The async method body supports `return`, `await`, LINQ, UnityEngine and UnityEditor. Supply fully qualified names for other namespaces. Output is capped at 32,768 characters. Unity objects return their name and ID.

**Only approve trusted code.** Snippets run with the Editor's privileges and can change files and scenes. The deadline (`timeout_seconds`, default 15, range 1–60) stops compilation and requests cooperative cancellation. Pass `token` to async calls and use `token.ThrowIfCancellationRequested()` in loops. Blocking code can freeze Unity. Each run loads an assembly until the next domain reload.

## Features

- **100% Unity-native** — Runs entirely inside the Unity Editor as a single package. No sidecar processes to install or maintain.
- **Zero telemetry** — Completely private. No data leaves your machine.
- **51 built-in tools** — Create GameObjects, run tests, build projects, manage scenes, build Canvas UIs, manage input actions, and more.
- **23 resources + 6 resource templates** — Read-only access to project settings, scene state, console output, and more via URI patterns.
- **4 workflow prompts** — Pre-built prompt templates for common Unity tasks.
- **4 built-in recipes** — One-call scene setup templates (FPS prototype, UI canvas, 3D template, physics playground).
- **Checkpoint system** — Save and restore scene state before destructive operations, with diff support.
- **Vision capture** — Send Game/Scene View screenshots directly to AI assistants for visual analysis.
- **Scene diagnostics** — Narrative scene summaries and structured issue scanning in one call.
- **Remote access** — Connect from other devices on your network with TLS encryption and API key authentication.
- **Activity log** — Monitor MCP requests and responses in real time from the editor window.
- **Per-action annotations** — Safety hints (`readOnlyHint`, `destructiveHint`) resolved per action, so AI assistants get accurate signals even for multi-action tools.
- **Simple extension API** — Add custom tools, resources, prompts, and recipes with a single C# attribute.

## Requirements

- Unity 2022.3 or later (including Unity 6)
- Any MCP-compatible AI client: Claude Code, Claude Desktop, Codex, Cursor, or others

## Installation

1. Open Unity Package Manager (**Window > Package Manager**)
2. Click **+** > **Add package from git URL**
3. Enter the URL for the version you want

### Latest version (recommended)

```
https://github.com/iAcolyte/UnityMCP.git#latest
```

### Specific version

Append a `#version` tag to pin to a release:

```
https://github.com/iAcolyte/UnityMCP.git#3.0.0
```

See [Releases](https://github.com/iAcolyte/UnityMCP/releases) for available versions.

Versions before 3.0 use https://github.com/emeryporter/UnityMCP.git?path=/Package#2.2.x.

### Upgrading from 2.x

Starting with 3.0, the `main` branch no longer contains the native plugin, so a `?path=/Package` URL without a version stops working. To upgrade:

1. Open your project's `Packages/manifest.json`.
2. Change the `com.emeryporter.unitymcp` entry to `https://github.com/iAcolyte/UnityMCP.git#latest` (or a pinned version such as `#3.0.0`).
3. Restart Unity. Native plugins load once per editor session.

URLs pinned to a 2.x version (`?path=/Package#2.2.x`) keep working, but won't receive updates.

## Setup

### Claude Code

```bash
claude mcp add unity-mcp --transport http http://localhost:8080/
```

### Claude Desktop

Add this to your Claude Desktop configuration file:

**macOS**: `~/Library/Application Support/Claude/claude_desktop_config.json`

**Windows**: `%APPDATA%\Claude\claude_desktop_config.json`

```json
{
  "mcpServers": {
    "unity-mcp": {
      "command": "npx",
      "args": ["-y", "mcp-remote", "http://localhost:8080/"]
    }
  }
}
```

Restart Claude Desktop after saving.

### Other MCP clients (Codex, Cursor, etc.)

Unity MCP exposes a built-in HTTP server at `http://localhost:8080/`. Any MCP-compatible client with HTTP transport support can connect directly. For stdio-only clients, use the `mcp-remote` bridge as shown above.

*Note: Configurations for clients other than Claude Code have not been tested. Open a PR!*

## Configuration

### Editor window

Open the Unity MCP control panel from **Window > Unity MCP**:

<img src=".github/editor-window.png" alt="Unity MCP editor window showing the Status, Activity, Registry, and Checkpoints tabs" width="400">

The editor window has four tabs:

- **Status** — Start/stop the server, view the endpoint URL (with copy button), see tool/resource/prompt/recipe counts, configure the port, and manage remote access settings.
- **Activity** — Live feed of MCP requests with timestamps, status indicators, and expandable detail panels showing arguments and response metadata.
- **Registry** — Searchable catalog of all registered tools, resources, prompts, and recipes. Organized by category with annotation badges and expandable parameter details.
- **Checkpoints** — Browse saved checkpoints, restore or diff scene state, view tracked assets, and check bucket status.

### Port

The default port is `8080`. To change it:

1. Stop the server.
2. Enter a new port number in the **Status** tab.
3. Click **Apply**.
4. Start the server.

### Verbose logging

Toggle **Verbose Logging** in the editor window to enable detailed debug output in the Unity Console. Useful for troubleshooting connection or tool execution issues.

### Remote access

Enable remote access to allow AI assistants to connect from other devices on your network:

- **Toggle remote access** in the **Status** tab to bind to all network interfaces (`0.0.0.0`).
- **TLS required** — Unity MCP auto-generates a self-signed certificate for secure connections.
- **API key authentication** — A key with the prefix `umcp_` is auto-generated on first enable and required for all remote requests.
- **Copy or regenerate** the API key directly from the editor window.
- **Endpoint** changes to `https://<LAN_IP>:<port>/` when remote access is enabled.
- **Certificate storage** — Stored in `LocalApplicationData/UnityMCP/`. Auto-regenerates if your LAN IP changes.
- **Firewall** — You may need to allow incoming connections on the configured port. This is your responsibility.

#### Claude Code remote setup

```bash
claude mcp add unity-mcp --transport http --header "Authorization: Bearer <API_KEY>" https://<LAN_IP>:8080/
```

Replace `<API_KEY>` with your generated key and `<LAN_IP>` with your Unity machine's IP address.

## Available MCP Tools

51 built-in tools organized by category:

> [!Tip]
> Use `search_tools` with no arguments for a category overview, or pass a `query` or `category` to narrow results. Use `get_unity_guide` for workflow guidance and tool-chaining recipes.

<details>
<summary>View all 51 built-in tools</summary>

### Scene (8)

| Tool | Description |
|---|---|
| `create_scene` | Creates a new empty scene at the specified path |
| `load_scene` | Loads a scene by path or build index |
| `save_scene` | Saves the current scene, optionally to a new path |
| `get_active_scene` | Gets information about the currently active scene |
| `get_scene_hierarchy` | Gets the hierarchy of GameObjects in the current scene |
| `describe_scene` | Returns a narrative summary of the active scene including camera, lighting, key objects, and issue detection |
| `manage_checkpoint` | Save, restore, list, or compare scene checkpoints (`action`: `save`, `list`, `restore`, `diff`) |
| `vision_capture` | Capture Game/Scene View as base64 or save to disk, with optional target framing, camera angles, and format control |

### GameObject (2)

| Tool | Description |
|---|---|
| `manage_gameobject` | Manages GameObjects (`action`: `create`, `modify`, `delete`, `duplicate`, `move_relative`) |
| `find_gameobject` | Finds GameObjects by name, tag, layer, component, path, or instance ID |

### Component (1)

| Tool | Description |
|---|---|
| `manage_component` | Manages components (`action`: `add`, `remove`, `set_property`, `inspect`) |

### Asset (6)

| Tool | Description |
|---|---|
| `manage_asset` | Manages assets (`action`: `create`, `delete`, `move`, `rename`, `duplicate`, `import`, `search`, `get_info`, `create_folder`) |
| `manage_prefab` | Manages prefab operations (`action`: `open_stage`, `close_stage`, `save_open_stage`, `create_from_gameobject`) |
| `manage_material` | Manages materials (`action`: `create`, `get_info`, `set_property`, `set_color`, `assign_to_renderer`, `set_renderer_color`) |
| `manage_texture` | Manages textures: get info, list, find, modify import settings |
| `manage_shader` | Manages shaders: get info, list, find, manage keywords |
| `manage_scriptable_object` | Manages ScriptableObjects: create, modify, get, list |

### VFX (1)

| Tool | Description |
|---|---|
| `manage_vfx` | Manages VFX: particles, lines, trails |

### Build & Testing (2)

| Tool | Description |
|---|---|
| `run_build` | Manages player builds (`action`: `start`, `get_job`) |
| `run_tests` | Runs Unity Test Runner (`action`: `run`, `get_job`) |

### Editor (7)

| Tool | Description |
|---|---|
| `manage_playmode` | Manages play mode state (`action`: `enter`, `exit`, `pause`, `step`) |
| `manage_selection` | Manages editor selection (`action`: `get`, `set`) |
| `execute_menu_item` | Executes a Unity Editor menu item by path |
| `manage_editor` | Manages editor state, tags, layers, and tools |
| `refresh_unity` | Refreshes the Unity asset database and optionally requests script compilation |
| `focus_editor` | Frames and selects a GameObject in the Scene View |
| `manage_settings` | Manages Project Settings and Editor Preferences: discover settings files, inspect/set properties, and read/write EditorPrefs |

### Console & Profiling (2)

| Tool | Description |
|---|---|
| `read_console` | Reads Unity Console log entries with filtering and pagination |
| `run_profiler` | Controls profiler recording (`action`: `start`, `stop`, `get_job`) |

### UI Toolkit (6)

| Tool | Description |
|---|---|
| `uitoolkit_query` | Queries VisualElements in EditorWindows |
| `uitoolkit_get_styles` | Gets computed USS styles for a VisualElement |
| `uitoolkit_click` | Clicks a button, toggle, or clickable element |
| `uitoolkit_get_value` | Gets the current value from an input field |
| `uitoolkit_set_value` | Sets the value of an input field |
| `uitoolkit_navigate` | Expands/collapses foldouts or selects tabs |

### Guide & Diagnostics (2)

| Tool | Description |
|---|---|
| `get_unity_guide` | Returns markdown guidance on Unity tools, conventions, and workflow recipes by topic |
| `diagnose_scene` | Scans for missing references, shader issues, console errors, and build readiness |

### Export (1)

| Tool | Description |
|---|---|
| `export_scene` | Exports the active scene as a unitypackage, screenshot gallery, or markdown report |

### Recipes (2)

| Tool | Description |
|---|---|
| `list_recipes` | Lists all available scene recipes with descriptions and parameters |
| `execute_recipe` | Executes a scene recipe by name |

### Canvas UI (4)

| Tool | Description |
|---|---|
| `manage_canvas` | Manages Canvas objects: create, configure, list, or delete Canvas UIs with CanvasScaler and EventSystem |
| `manage_ui_element` | Manages individual uGUI elements: create, modify, delete, duplicate, reorder, or add effects |
| `inspect_ui` | Inspects Canvas UI hierarchies: view element trees, deep-inspect elements, find by type/name, or get summaries |
| `build_ui` | Batch-builds complete Canvas UIs from JSON tree descriptions, applies templates, or configures anchors in bulk |

### Input (1)

| Tool | Description |
|---|---|
| `manage_input_actions` | Manages Input Action Assets: full CRUD on assets, maps, actions, bindings, and composites |

### Search (1)

| Tool | Description |
|---|---|
| `search_tools` | Searches available tools by name, description, or category |

### Utility (1)

| Tool | Description |
|---|---|
| `batch_execute` | Execute a tool multiple times with different arguments in one call, with auto-checkpointing and safety guardrails |

### Debug (4)

| Tool | Description |
|---|---|
| `test_echo` | Echoes back input message (connectivity test) |
| `test_add` | Adds two numbers (parameter handling test) |
| `test_unity_info` | Gets basic Unity editor information |
| `test_list_scenes` | Lists all scenes in build settings |

</details>

## Available MCP Resources

23 built-in resources and 6 resource templates provide read-only access to Unity Editor state via URI patterns:

<details>
<summary>View all 29 built-in resources</summary>

### Scene

- **`scene://loaded`** — All currently loaded scenes and their status

### Editor

- **`editor://state`** — Current editor state (play mode, compiling, focus, etc.)
- **`editor://selection`** — Currently selected objects in the editor
- **`editor://windows`** — Open editor windows and their states
- **`editor://prefab_stage`** — Current prefab editing stage information
- **`editor://active_tool`** — Currently active editor tool (Move, Rotate, Scale, etc.)

### Project

- **`project://info`** — Project path, name, and Unity version
- **`project://tags`** — Project tags
- **`project://layers`** — Project layers and their indices
- **`project://player_settings`** — Player settings including icons, resolution, and platform settings
- **`project://quality`** — Quality settings and all quality levels
- **`project://physics`** — Physics settings including gravity, solver iterations, and layer collision matrix
- **`project://audio`** — Audio settings including speaker mode, DSP buffer, and sample rate
- **`project://input`** — Input system actions and bindings, or legacy input axes
- **`project://rendering`** — Rendering settings including render pipeline, ambient lighting, and fog

### Build & Packages

- **`build://settings`** — Build target, scenes, and configuration
- **`packages://installed`** — Installed packages and their versions

### Console & Tests

- **`console://summary`** — Error/warning/info counts from the console
- **`console://errors`** — Detailed compilation/runtime errors with file paths and line numbers
- **`tests://list`** — Available unit tests
- **`profiler://state`** — Profiler recording status and configuration

### Menu

- **`menu://items`** — Available Unity Editor menu items

### UI

- **`ui://unitymcp/scene-preview.html`** — Scene preview widget HTML for inline display

### Resource Templates

These use URI parameters to query specific objects:

- **`scene://gameobject/{id}`** — GameObject details by instance ID
- **`scene://gameobject/{id}/components`** — List of components on a GameObject
- **`scene://gameobject/{id}/component/{type}`** — Specific component details on a GameObject
- **`tests://list/{mode}`** — Tests filtered by mode (`EditMode` or `PlayMode`)
- **`animation://controller/{path}`** — AnimatorController details including layers, parameters, and state machines
- **`assets://dependencies/{path}`** — Asset dependencies — what an asset uses and what uses it

</details>

## Available MCP Prompts

4 built-in prompt templates for common Unity workflows:

<details>
<summary>View all 4 built-in prompts</summary>

- **`read_gameobject`** — Inspect a GameObject's transform, components, and optionally its children
  - `name` (required) — Name of the GameObject to inspect
  - `include_children` — Whether to include the children hierarchy (`true`/`false`)

- **`inspect_prefab`** — Examine a prefab asset by path
  - `path` (required) — Path to the prefab asset (e.g., `Assets/Prefabs/Player.prefab`)

- **`modify_component`** — Step-by-step guide to safely change a component property
  - `target` (required) — Name or path of the target GameObject
  - `component` (required) — Component type to modify (e.g., `Rigidbody`, `BoxCollider`)
  - `property` (required) — Property to modify (e.g., `mass`, `isTrigger`)

- **`setup_scene`** — Set up a new scene with appropriate defaults for 3D, 2D, or UI
  - `scene_type` — Type of scene: `3d`, `2d`, or `ui` (default: `3d`)

</details>

## Available Recipes

4 built-in scene setup recipes:

<details>
<summary>View all 4 built-in recipes</summary>

- **`fps_prototype`** — Creates a basic FPS prototype scene with player capsule, ground plane, directional light, and camera at eye height
  - `ground_size` — Ground plane size (10–1000, default: `100`)

- **`ui_canvas`** — Creates a Canvas with EventSystem and a 3-panel layout (header, content, footer)

- **`3d_scene_template`** — Creates a basic 3D scene with directional light, ground plane, and camera positioned at (0, 5, -10)

- **`physics_playground`** — Creates a physics playground with a ground plane, three ramps (15°/30°/45°), five spheres, and three cubes — all with Rigidbodies

</details>

## Architecture

Unity MCP is entirely self-contained within the Unity Editor. A native C plugin runs the HTTP server on a background thread and persists across Unity domain reloads, so the AI assistant connection stays active even while Unity recompiles scripts. No external processes, runtimes, or sidecar applications are needed.

```
┌─────────────────┐
│  MCP Client     │
│  (Claude, etc.) │
└────────┬────────┘
         │ HTTP(S) POST (JSON-RPC)
         ▼
┌─────────────────────────────────────┐
│  Proxy Plugin (C)                   │
│  - HTTP server on background thread │
│  - Persists across domain reloads   │
│  - Buffers request, waits for       │
│    response from C#                 │
└────────┬────────────────────────────┘
         │ Polling (EditorApplication.update)
         ▼
┌─────────────────────────────────────┐
│  Unity C# (main thread)             │
│  - Compilation gate: defers         │
│    requests while isCompiling       │
│  - Routes to MCPServer handlers     │
│  - Executes tools, reads resources  │
│                                     │
│  Services:                          │
│  - CheckpointManager (scene state)  │
│  - RecipeRegistry (scene templates) │
│  - UISchema (Canvas UI definitions) │
│  - Response dedup cache (defense)   │
└─────────────────────────────────────┘
```

**During script recompilation**, the C# compilation gate defers request consumption until the domain reload completes. The AI assistant sees a brief delay rather than a disconnection.

## Extending Unity MCP

<details>
<summary>Adding custom tools</summary>

There are two ways to define tools: an **action-based tool** for grouping related operations under one tool name, and a **single-method tool** for standalone operations.

### Action-based tools (recommended for related operations)

Place `[MCPTool]` on a static class and `[MCPAction]` on each action method. The framework generates a unified JSON schema with a required `action` enum parameter.

```csharp
using UnityEditor;
using UnityMCP.Editor;
using UnityEngine;

[MCPTool("enemy_manager", "Manage enemies in the scene", Category = "Gameplay")]
public static class EnemyManagerTool
{
    [MCPAction("spawn", Description = "Spawn an enemy at a position",
        DestructiveHint = true)]
    public static object Spawn(
        [MCPParam("type", "Enemy type", required: true,
            Enum = new[] { "goblin", "skeleton", "dragon" })] string type,
        [MCPParam("x", "X position", required: true)] float x,
        [MCPParam("y", "Y position", required: true)] float y,
        [MCPParam("z", "Z position", required: true)] float z)
    {
        GameObject enemy = new GameObject($"Enemy_{type}");
        enemy.transform.position = new Vector3(x, y, z);
        return new { instanceID = enemy.GetInstanceID(), type };
    }

    [MCPAction("list", Description = "List all enemies in the scene",
        ReadOnlyHint = true)]
    public static object List()
    {
        var enemies = GameObject.FindGameObjectsWithTag("Enemy");
        return new { count = enemies.Length };
    }

    [MCPAction("despawn", Description = "Remove an enemy from the scene",
        DestructiveHint = true)]
    public static object Despawn(
        [MCPParam("instance_id", "Instance ID of the enemy to remove",
            required: true)] int instanceId)
    {
        var target = EditorUtility.InstanceIDToObject(instanceId) as GameObject;
        if (target == null) return new { success = false, error = "Enemy not found." };
        Object.DestroyImmediate(target);
        return new { success = true };
    }
}
```

**Annotation resolution for action-based tools:**
- `destructiveHint = true` if **any** action has `DestructiveHint = true`
- `readOnlyHint = true` only if **all** actions have `ReadOnlyHint = true`

The server uses per-action metadata to tell AI assistants which specific actions warrant a checkpoint before proceeding, rather than flagging the entire tool.

### Single-method tools (for standalone operations)

Place `[MCPTool]` directly on a static method:

```csharp
using UnityMCP.Editor;
using UnityEngine;

public static class MyCustomTools
{
    [MCPTool("hello_world", "Says hello to the specified name")]
    public static string SayHello(
        [MCPParam("name", "Name to greet", required: true)] string name)
    {
        return $"Hello, {name}!";
    }

    [MCPTool("spawn_enemy", "Spawn an enemy at a position with difficulty scaling",
        Category = "Gameplay", DestructiveHint = true)]
    public static object SpawnEnemy(
        [MCPParam("enemy_type", "Type of enemy to spawn", required: true,
            Enum = new[] { "goblin", "skeleton", "dragon" })] string enemyType,
        [MCPParam("x", "X position", required: true)] float x,
        [MCPParam("y", "Y position", required: true)] float y,
        [MCPParam("z", "Z position", required: true)] float z,
        [MCPParam("difficulty", "Difficulty multiplier (1–10)",
            Minimum = 1, Maximum = 10)] float difficulty = 5)
    {
        GameObject enemy = new GameObject($"Enemy_{enemyType}");
        enemy.transform.position = new Vector3(x, y, z);

        return new
        {
            instanceID = enemy.GetInstanceID(),
            type = enemyType,
            difficulty
        };
    }
}
```

Tools are automatically discovered on domain reload. No registration needed.

### Tool annotations

Set annotations on `[MCPTool]` for single-method tools, or on `[MCPAction]` for per-action accuracy on action-based tools.

| Property | Type | Default | Description |
|---|---|---|---|
| `Category` | `string` | `"Uncategorized"` | Groups related tools in `search_tools` results (set on `[MCPTool]`) |
| `ReadOnlyHint` | `bool` | `false` | Operation does not modify any state |
| `DestructiveHint` | `bool` | `false` | Operation may perform irreversible changes |
| `IdempotentHint` | `bool` | `false` | Same arguments always yield the same result |
| `OpenWorldHint` | `bool` | `false` | Operation interacts with systems outside Unity |
| `Title` | `string` | `null` | Human-readable display title (set on `[MCPTool]`) |

### Parameter constraints

Constraints are included in the JSON Schema sent to AI assistants:

| Property | Type | Description |
|---|---|---|
| `Enum` | `string[]` | Valid values for string parameters |
| `Minimum` | `double` | Minimum value for numeric parameters |
| `Maximum` | `double` | Maximum value for numeric parameters |

</details>

<details>
<summary>Adding custom resources</summary>

Resources expose read-only data to AI assistants via URI patterns. Use `[MCPResource]`:

```csharp
using UnityMCP.Editor;
using UnityEngine;

public static class MyCustomResources
{
    [MCPResource("unity://player/stats", "Current player statistics")]
    public static object GetPlayerStats()
    {
        var player = GameObject.Find("Player");
        if (player == null)
            return new { error = "Player not found" };

        return new
        {
            position = player.transform.position,
            health = player.GetComponent<Health>()?.CurrentHealth ?? 0,
            isGrounded = player.GetComponent<CharacterController>()?.isGrounded ?? false
        };
    }
}
```

Resources are read via `resources/read` using their URI (e.g., `unity://player/stats`). They are automatically discovered on domain reload.

</details>

<details>
<summary>Adding custom prompts</summary>

Prompts provide reusable workflow templates for AI assistants. Use `[MCPPrompt]`:

```csharp
using System.Collections.Generic;
using UnityMCP.Editor;
using UnityMCP.Editor.Core;

public static class MyCustomPrompts
{
    [MCPPrompt("debug_gameobject", "Debug a GameObject by inspecting its state")]
    public static PromptResult DebugGameObject(
        [MCPParam("name", "Name of the GameObject to debug", required: true)] string name,
        [MCPParam("verbose", "Include full component details (true/false)")] string verbose = "false")
    {
        bool isVerbose = verbose?.ToLower() == "true";

        string instructions = $@"Debug the GameObject ""{name}"" using these steps:

1. Use `find_gameobject` with search_term=""{name}"" to locate it
2. Use `manage_component` with action=""inspect"" to check each component";

        if (isVerbose)
        {
            instructions += $@"
3. Use `read_console` with filter=""{name}"" to check for related log messages";
        }

        return new PromptResult
        {
            description = $"Debug instructions for '{name}'",
            messages = new List<PromptMessage>
            {
                new PromptMessage
                {
                    role = "user",
                    content = new PromptMessageContent
                    {
                        type = "text",
                        text = instructions
                    }
                }
            }
        };
    }
}
```

</details>

<details>
<summary>Adding custom recipes</summary>

Recipes are reusable scene setup templates invoked via `execute_recipe`. Use `[MCPRecipe]` on a static method:

```csharp
using UnityMCP.Editor;

public static class MyRecipes
{
    [MCPRecipe("my_scene_setup", "Creates a custom scene layout")]
    public static object MySceneSetup(
        [MCPParam("size", "World size", Minimum = 10, Maximum = 500)] float size = 50)
    {
        // Create your scene objects here...
        return new { success = true, summary = "Scene created" };
    }
}
```

Recipes are automatically discovered on domain reload and appear in `list_recipes` output.

</details>

## Contributing

Contributions are welcome. See [CONTRIBUTING.md](CONTRIBUTING.md) for setting up a local checkout, building the native plugin, and how pull requests are checked. In short: run `bash Proxy~/fetch_plugins.sh` before opening a checkout in Unity, and don't commit native binaries, because CI builds them.

## License

GPLv3 — see the LICENSE file for details.
