# 09. Unity tooling

## 1. Compile check (no Unity window needed)
```
powershell -ExecutionPolicy Bypass -File Tools\check-scripts.ps1
```
- Compiles every file in `Assets/Scripts` with Unity's own compiler (`Data\DotNetSdkRoslyn\csc.dll`, run by `Data\NetCoreRuntime\dotnet.exe`).
- Prints `OK: N scripts compiled with no errors.` or the list of `error CS` lines and `FAILED`.
- Tested: passes on the current project, and fails on a deliberately broken file.
- Limits: it does not check `Assets/Editor/`, and it cannot see scene data or runtime behaviour. A pass means "it compiles", nothing more.
- It needs Unity 6000.0.58f2 installed at `C:\Program Files\Unity\Hub\Editor\6000.0.58f2\`. Pass `-UnityRoot` if it is somewhere else.
- It uses the project's `Library\ScriptAssemblies` for package types (Input System, Inference Engine). Open the project in Unity once after a package change so that folder is up to date.

## 2. Batch-mode Unity (only when no Unity window has the project open)
- Unity refuses to run a second instance on the same project ("another Unity instance is running"). Close the editor first.
- Command: `Unity.exe -batchmode -nographics -quit -projectPath <project> -logFile <file>` (the path is under `Hub\Editor\6000.0.58f2\Editor\`).
- Read the log for `error CS` and for compile failures.

## 3. Unity MCP bridge (live control of the editor)
- The project includes `com.coplaydev.unity-mcp` pinned to tag **v10.3.0** (`Packages/manifest.json`). It is the Unity side of the bridge.
- The Python server is started from the command line. Unity connects to it on **127.0.0.1:8080**.
- Start the server (hidden window):
  `uvx --from mcpforunityserver mcp-for-unity --transport http --http-url http://127.0.0.1:8080`
- Check the connection: `uvx --from mcpforunityserver unity-mcp status`. Wait for "Connected Unity".
- Use the **CLI** (`uvx --from mcpforunityserver unity-mcp <command>`) through the Bash tool. In an earlier session the built-in `mcp__unity__*` tools did not see the editor. In this session the configured `unity` server failed to connect (timed out). Treat that as a connection problem, not a missing tool.
- Useful commands (from earlier sessions):
  - `editor console -n 20`: last console lines (cut at about 80 characters per line).
  - `raw execute_menu_item '{"menu_path": "Delivery/Stage 1 - Build Roads (seed 2026)"}'`
  - `raw manage_editor '{"action": "play"}'` and `'{"action": "stop"}'`
  - `raw manage_camera '{"action": "screenshot", "capture_source": "game_view"}'`
  - `raw refresh_unity '{"scope": "scripts", "compile": "request", "mode": "force", "wait_for_ready": true}'`: recompile. Wait about 40 to 75 seconds, then poll `status`.
- Export a screenshot and read the file with the Read tool. Screenshots go to `Assets\Screenshots\`.

## 4. Rules for Unity control
- **Stop Play** before running a menu item. Menu items fail silently in Play mode, and also when the editor script has not compiled.
- **Do not send `manage_editor undo`** by accident. There is no git to recover from.
- Unity disconnects briefly during domain reload and when Play starts. That is normal. Retry `status`.
- Play mode and the physics only run at full speed while the **Unity window is in front**. When it is in the background the editor ran at about 0.3 frames per second in an earlier test, so a van looked stuck. Bring the window to the front for playtests.
- `NoSubscription` errors in the console are noise.
- `NullReferenceException`: read the stack trace in `%LOCALAPPDATA%\Unity\Editor\Editor.log`, not the console summary.
- Clear the console before a test, so old lines are not mistaken for new ones.

## 5. What a test must record
- Command or click used.
- Console lines that matter (first 80 characters are enough).
- Screenshot path.
- What was seen, and what was not checked.

## 6. Who runs the Play test
- The assistant can run Play through the CLI when the bridge is connected.
- Some checks need the user at the Unity window (for example, judging how something looks). Say so when asking.
