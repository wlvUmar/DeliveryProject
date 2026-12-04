# 11. LLM and modelling tooling plan

Goal: give the assistant the tools to build, check and describe the city without the user doing the fiddly steps by hand. Each tool below is marked with what has been **checked** and what has **not**.

## What we already have
| Tool | Status | Notes |
|---|---|---|
| Unity MCP bridge (`com.coplaydev.unity-mcp` v10.3.0, Python server `mcpforunityserver`) | Installed. CLI works when the server is running and Unity is connected. The configured `unity` MCP server timed out this session. | See `09-unity-tooling.md`. Needs a stable start-up routine. |
| Compile check (`Tools/check-scripts.ps1`) | Working. Tested on the project and on a broken file. | No Unity window needed. |
| Kenney asset packs (CC0) | In `Assets/Art/Kenney/`: suburban, roads, commercial, car, nature. | Search here before making anything. |
| Gemini API (chatbot) | Key present. Not tested. | `DeliveryChatbot.cs` |
| MobileNetV2 via Unity Inference Engine | Model present. Not tested (no sample photo). | `ParcelRecognizer.cs` |

## Candidates to try
### A. Blender MCP (modelling)
- **BlenderMCP** by ahujasid: lets the assistant create, change and delete objects, apply materials, run Blender Python, and check its own work with multi-angle renders. Reported as MIT licence, Python, about 21 tools (third-party listings; not checked against the repository). Source: [github.com/ahujasid/blender-mcp](https://github.com/ahujasid/blender-mcp) and [mcpservers.org listing](https://mcpservers.org/servers/ahujasid/blender-mcp).
- Setup as reported: install the Blender add-on, run it in Blender, then `claude mcp add blender uvx blender-mcp`. Only one MCP server instance at a time.
- Asset sources it can pull from: Poly Haven, Sketchfab, and AI generation through Hyper3D Rodin. **Check the licence of every model before use.** The brief requires freely available assets, and a Sketchfab model may not be free to use.
- Known issue reported: the first command sometimes fails.
- Alternative: `blender-ai-mcp`, which uses a fixed tool API instead of free-form Python. Listed on [mcpservers.org](https://mcpservers.org/tr/servers/patrykiti/blender-ai-mcp). Not checked.
- **Use case here**: a custom delivery van or a shop, if the Kenney set does not have one. Not needed for roads or houses, which Kenney already covers.

### B. Unity MCP (already installed) — make it reliable
- The CoplayDev unity-mcp project is the one in the manifest. Third-party listings disagree on version numbers (v8.1.0, v8.6.0, v10.0.0), and the official README is the source for the current tool list: [github.com/CoplayDev/unity-mcp](https://github.com/CoplayDev/unity-mcp). The project is pinned to v10.3.0, so check the README against that tag before relying on any tool name.
- Goal: a single start script (`Tools/start-unity-mcp.ps1`) that starts the server, checks `status`, and reports the connection. Not built yet.
- Goal: the Claude config for the project (`.mcp.json` in the project) so the tools load the same way every session. Not built yet. Check that the config does not put personal details into the project.

### C. Layout export for text reading (our own tool, to build)
- The assistant cannot read the city from a scene file easily. A menu item that writes `Docs/data/layout-seed2026.json` (roads, houses, spots, lanes, signal tiles) would let any session check the layout without opening Unity.
- Also useful: a text dump of the one-way and lane rules for each tile.
- Not built. Needs the user's approval because it adds a menu item.

### D. Project skills (Claude Code skills in `.claude/skills/`)
- `build-city`: runs the stage menu items in order, with the stop-Play rule and the verify labels.
- `playtest`: starts Play through the Unity MCP, takes a screenshot, reads the van panel and the console, and reports with the verify labels.
- `check-changes`: runs the compile check, then lists the files changed and the docs that need updating.
- Not built. Build after the Unity MCP start-up is reliable.

### E. Other ideas (not checked)
- A Unity "docs" search tool, so the assistant can check the Unity 6 API for the exact version instead of guessing. Not searched yet.
- A traffic or route visualiser for the ACO (the `OnRound` event exists), if the user approves the visual.

## Order
1. Make the Unity MCP connection reliable (B). This unlocks playtests.
2. Layout export (C). Lets the docs and checks stay accurate.
3. Project skills (D).
4. Blender MCP (A), only when a model is actually needed, and after a licence check.

## Rules for any new tool
- Write what it does and what it does not do, in this file, before using it.
- Check its licence and any account or API key it needs. Never put a key or a personal detail in the project or in a request.
- Test it once on this project and record the result (COMPILED, RAN, SEEN, or NOT CHECKED).
