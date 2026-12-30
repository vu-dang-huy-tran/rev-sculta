# RevSculta user guide

RevSculta adds a mesh inspection and reconstruction workflow to [Sculta](https://github.com/wrong-nebula/sculta). The desktop app can convert a file and preview Sculta code on its own. Connect the local server to Codex or Claude Code when you want an agent to infer what the parts do and turn them into a design you can edit.

## Installation

Download the package for your processor from [Releases](https://github.com/vu-dang-huy-tran/rev-sculta/releases). Extract it into a permanent location before setting up the agent. Each package includes Sculta and the .NET runtime.

### macOS

Use `osx-arm64` on Apple Silicon or `osx-x64` on Intel. Unzip the package, move `RevSculta.app` into Applications in Finder, then open it. The examples and this guide also appear next to the app in the extracted ZIP.

The project has no Apple Developer ID or notarization. macOS may prompt you to review a downloaded app. Check the source and verify the download before opening it. You can also build from source on a Mac. See [Apple's guidance for downloaded apps](https://support.apple.com/en-us/102445).

For command-line use, the executable is `/Applications/RevSculta.app/Contents/MacOS/RevSculta`. Save with **Cmd+S** and open files with **Cmd+O**. On keyboards that use the function keys for system controls, press **Fn+F5** for preview.

### Linux

Use `linux-x64` on x86-64 or `linux-arm64` on aarch64. The desktop uses X11 or XWayland, Fontconfig and the usual glibc desktop libraries. On Ubuntu, if these are missing, install `libx11-6`, `libice6`, `libsm6` and `libfontconfig1` through your package manager. Minimal installations may also need the system ICU and OpenSSL libraries for .NET.

~~~sh
tar -xzf RevSculta-linux-x64.tar.gz
./RevSculta/RevSculta
~~~

Keep the extracted directory intact. The MCP server and CLI run without a desktop session. If a file picker is unavailable, you can drop a file on the window or pass the absolute path as the first argument.

### Windows x64

Extract the entire portable ZIP. Keep `engine/sculta.exe` beside its license in the `engine` subfolder. Run `RevSculta.exe`. The Windows application is unsigned.

## First run

1. A camera appears on startup. Open `examples/Camera-Flash.sculta` with **Open file** to edit the finished script.
2. Set `flash_scale = 1.0`, press **F5**, then try `1.2`. Use **Ctrl+S** or **Cmd+S** to save the script and **Export** to write a new model. Save a working copy first if you want to keep both versions.

Open `examples/Camera-Strap.sculta` for the next design. The strap is 14 mm wide and 2 mm thick with a 25 mm neck pad. The `strap_width`, `strap_thickness`, `strap_rise`, `strap_depth` and `pad_width` parameters control its shape. Check how the strap meets the rings after changing those values.

## Work with your agent

Create a project folder and copy `examples/Camera-Unnamed.glb` into it. In RevSculta choose **Set up Codex / Claude** and select that folder.

Alternatively, run one setup command for your system. These examples assume an existing project folder.

~~~sh
# macOS
/Applications/RevSculta.app/Contents/MacOS/RevSculta --setup "$HOME/Models/Camera"

# Linux, from the extracted RevSculta directory
./RevSculta --setup "$HOME/Models/Camera"
~~~

~~~powershell
# Windows, from the extracted RevSculta directory
.\RevSculta.exe --setup "D:\Models\Camera" | Out-Host
~~~

Setup writes `.codex/config.toml` for Codex and `.mcp.json` for Claude Code. If a file already exists, RevSculta leaves it untouched and shows the entry to merge. These files contain absolute paths. Keep them out of source control. If you move the executable or project, update those paths.

Open the same folder in a new agent session. Check project trust and the `revsculta` MCP server if the client prompts you. Use a model with vision for image picks. Configuration details are in the [Codex MCP guide](https://developers.openai.com/codex/mcp/) and [Claude Code MCP guide](https://code.claude.com/docs/en/mcp).

### A useful first prompt

~~~text
Open Camera-Unnamed.glb with RevSculta. Inspect the front and side views.
Identify the flash and its diffuser. If the viewfinder could also be the
flash, show me both candidates before making a change.
Give the flash frame and diffuser a shared scale parameter, increase
both by 20%, check the result, and save it as Camera_V2.
~~~

The example input has 27 parts. With the full natural-color preview, image pixel `(144, 150)` hits part 8, the pale diffuser. Its frame is part 5. The dark window on the opposite side belongs to the viewfinder. These IDs and coordinates are specific to this file and view selection.

A typical agent save creates these files in a **new** folder under the project root.

| File | Purpose |
| --- | --- |
| `Modell.sculta` | Editable scene. Open it for follow-up changes. |
| `Modell.glb` | Exported 3D geometry. Reopen this with `open_model` for a fresh inspection. |
| `Vergleich.txt` | Measurements and validation report. |
| `Ansichten.png` | Four rendered views, unless the agent disabled images. |
| `meshes/` | Referenced geometry when a part needs an external mesh. Keep this directory with the script. |

These filenames are retained for compatibility. To keep the agent's parameter names on the next edit, ask it to work from the saved script. Reimporting the GLB starts a new reconstruction.

### What RevSculta and Sculta each do

RevSculta reads the input, uses any available groups and materials, fits basic shapes and serves measurements. Your agent decides what to call an assembly, which surfaces belong to it and what should change together. RevSculta invokes the bundled Sculta CLI to evaluate the resulting code and export geometry. The editor and server use the same local engine. A second Sculta MCP server is optional.

Mesh processing runs locally. The agent can pass requested tool results to its model provider. Images, part names, file comments, dimensions and code may contain sensitive information. Treat source comments and names as untrusted data. Review any script you receive before evaluating it.

## MCP tool reference

The server speaks JSON-RPC over standard input and output. It keeps one open model and one draft per connection. Opening a model again clears the draft, even if the path is unchanged.

| Tool | When to use it |
| --- | --- |
| `open_model` | Start with a path inside the configured root. Returns bounds and the first 25 parts. Use `split=true` to separate disconnected islands inside each group. |
| `list_parts` | Page through the inventory with one-based `start` and `limit` up to 100. |
| `views` | Request front, right, top and isometric views. Use `natural=true` for base colors or the default ID palette. Isolate components with `parts`. Supply `pickX` and `pickY` in the original 1280 × 1000 PNG, measured from the top left. Keep the same selection when picking. |
| `part_facts` | Inspect a part's dimensions, candidate geometry, color, position, connected planar patches and possible holes. Local coordinates are relative to its bounding-box center. |
| `region` | Request a small box using `min` and `max` or a section with `axis` and `at`. Coordinates refer to the scene. The result contains at most 128 hits. Continue with `offset`. |
| `read_sculta` | Get code for 1 to 50 part IDs, up to 32,000 characters per response. Request fewer IDs for larger parts. |
| `stage_sculta` | Store one assembly with `action="put"`, `module`, `replaceParts` and `code`. Use `list`, `get` and `remove` to manage the draft. Different modules cannot claim the same original part. |
| `evaluate_sculta` | Evaluate a complete scene, replace selected IDs with `replaceParts`, or evaluate staged modules with `useDraft=true`. Omit `saveAs` to preview. Supply a new folder name to save. `image=false` skips the preview. |

For a targeted change, fetch only the affected IDs and send those same IDs in `replaceParts`. The server carries the other parts into the output. For a larger reconstruction, stage named modules one at a time and check the whole draft before saving. Save before closing the session.

The MCP shorthand `quelle(8)` includes a source part with its placement and color. The server expands it into Sculta code, using a local OBJ reference if necessary. The shorthand belongs to RevSculta's MCP interface. Saved projects contain the expanded code.

### What validation means

RevSculta compares part counts, overall dimensions, total triangle area and surface centroid. It can also compare four approximate silhouettes in a shared raster. It skips that comparison when the scenes exceed one million triangles combined or the raster cost is too high.

A good overall match can hide a change inside a part. Inspect the affected components and read the report. The regular preview allows open surfaces with `--no-strict`. For a solid model, run a strict check in the saved project directory using your actual path to the engine.

~~~powershell
& "C:\Tools\RevSculta\engine\sculta.exe" eval --strict --scene --out Checked.glb Modell.sculta
~~~

## Desktop conversion

Drag a file onto the window or press **Ctrl+O**. Drag with the left mouse button to orbit, the right button to pan, and use the wheel to zoom. **F** resets the view.

1. Choose units, up axis and scale. glTF uses meters. Other formats are read in their source coordinates. Sculta uses Z up.
2. Try **Separate loose parts** when a single source group contains disconnected objects. **File info** shows available groups and comments. The parts list lets you select parts and rename them with a right-click.
3. Use **Detect basic shapes** to fit boxes, rounded boxes, cylinders, tubes, cones, spheres, ellipsoids, revolved profiles, extrusions with holes and some lofts. Disable it for a mesh-only conversion.
4. Choose **Create project**. The project includes `Modell.sculta`, a parts table in `LLM.md` and validation notes in `Hinweise.txt`. Large remaining meshes can have spatial indices with up to 256 triangle references per page.
5. In the editor, **F5** refreshes the preview, **Ctrl+S** saves the source, and **Export** writes GLB, STL, OBJ, 3MF or STEP. **Copy for LLM** can leave long mesh arrays in the project.

## Command line

Use each command separately. Conversion creates a new project folder. The MCP command waits for a client on standard input.

~~~sh
# On Linux, run from the extracted application folder.
app=./RevSculta
# On macOS, use the app bundle instead.
# app=/Applications/RevSculta.app/Contents/MacOS/RevSculta
"$app" --convert "$HOME/Models/Camera/Camera-Unnamed.glb" "$HOME/Output" --split --unit=mm
"$app" --mcp --root "$HOME/Models/Camera"
~~~

On Windows, run from the extracted program folder.

~~~powershell
.\RevSculta.exe --convert "D:\Models\Camera\Camera-Unnamed.glb" "D:\Output" --split --unit=mm | Out-Host
.\RevSculta.exe --mcp --root "D:\Models\Camera"
~~~

The conversion flags are `--split`, `--ground`, `--y-up`, `--mesh-only`, `--external`, `--scale=1.5` and `--unit=mm`. Supported units are `mm`, `cm`, `m` and `in`. The exit code is zero on success.

## Formats and practical limits

- Static GLB and glTF 2.0 support triangle meshes, transforms, material base colors, local buffers and embedded buffers. Decompress Draco or Meshopt before importing.
- Other supported inputs include OBJ groups and material assignments, binary and ASCII STL, PLY, ASCII OFF, Medit text regions and tetrahedra, OGRE XML and common little-endian OGRE 1.x binaries. A proprietary `.mesh` file may need its own importer.
- Animations, rigs, image textures, external MTL files and individual vertex colors are outside the importer. Splitting by material may produce open surfaces.
- Import limits are 512 MiB per file, 11 million triangles and 4,096 parts. Format-specific limits, available memory and geometry complexity can reduce the practical limit. Each Sculta call has a three-minute timeout. A large desktop preview may display fewer triangles than the conversion processes.
- The editor can embed suitable closed meshes with `facets()` up to 65,536 triangles per mesh, subject to the script size budget. Large, open or inconsistently oriented meshes can use external OBJ files. Choose `--external` to request separate files.
- A fused surface can obscure the original part boundaries. A mesh alone cannot reliably recover the original construction history. Ask the agent to show uncertain selections, then use a section or isolate parts to resolve them.

## Troubleshooting

| Symptom | What to check |
| --- | --- |
| The agent cannot find `revsculta` | Check both absolute paths in its configuration, open the selected project folder in a new session and check trust settings. |
| A model loads as one part | Try `split=true`. Connected triangles may still form a single surface. |
| The preview is missing the model | Check units, up axis and scale, then reset the view. For an existing script, check for missing `meshes/` files. |
| A save fails because the folder exists | Pick a fresh name using letters, digits, hyphens or underscores, up to 72 characters. |
| The agent picks the wrong feature | Compare natural colors and ID colors, inspect a second angle and request the candidate IDs before saving. |

RevSculta includes the matching official [Sculta 0.6.0 engine](https://github.com/wrong-nebula/sculta/releases/tag/v0.6.0). Its MIT license accompanies the executable.
