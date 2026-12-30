# RevSculta

**Turn a 3D mesh into editable [Sculta](https://github.com/wrong-nebula/sculta) code with Codex or Claude Code.** RevSculta extends Sculta with a native desktop editor for **macOS, Linux and Windows** and a local [Model Context Protocol](https://modelcontextprotocol.io/) (MCP) server for reverse engineering.

> Open the camera. Make the flash 20% bigger. Keep the viewfinder unchanged.

The sample camera has 27 parts and no part names. RevSculta lets your agent inspect the model from four angles, pick the pale rectangle on the front, and measure the pieces behind it. The agent identifies the flash, groups its frame and diffuser, and writes a single parameter you can change again later.

https://github.com/user-attachments/assets/bfda413c-7b6d-4e87-9f82-9c52804016be

**[Download the 1080p demo](https://raw.githubusercontent.com/vu-dang-huy-tran/rev-sculta/main/docs/media/RevSculta.mp4)** · [Transcript](docs/Walkthrough.md) · [English captions](docs/media/RevSculta.en.vtt) · [User guide and MCP reference](docs/Guide.md)

## How to install with Codex or Claude Code

Open the folder that contains your models in **Codex** or **Claude Code**. Give the agent this prompt in a local session with terminal access.

~~~text
Install https://github.com/vu-dang-huy-tran/rev-sculta for me.
Use the latest release for my OS and CPU. Verify the download against
SHA256SUMS.txt and extract it to a permanent location. Set up RevSculta
as a local MCP server for this project. Preserve my existing MCP servers.
Check that the server starts and lists open_model and views.
~~~

Let the agent finish setup, then **reopen the same project in a new session**. Review the project and approve the `revsculta` server if prompted. You can also [install it yourself](#manual-installation).

## Which one do I use for a GLB?

**Use RevSculta for an existing mesh.** Once MCP is connected, just tell your agent what to change.

~~~text
Open camera.glb with RevSculta. Find the flash, make it 20% larger
and save the result in Camera_V2. Leave the original untouched.
~~~

Your agent starts RevSculta automatically. RevSculta reads the GLB locally and sends back views and measurements. For the static camera, the agent identifies the parts and edits their Sculta code. RevSculta runs the bundled **Sculta** engine to check the design and export it. You only need one MCP connection.

Open `Camera_V2/Modell.glb` to see the result. Keep `Camera_V2/Modell.sculta` and its project folder for future edits. If you already have a `.sculta` script, you can edit it directly in RevSculta or run it with Sculta.

## Edit animations, rigs and textures

**Use Edit GLB when you want to keep the original scene.** RevSculta 1.1 can edit a GLB or glTF directly. Try the [animated camera](examples/Camera-Motion.glb) with its two-joint flash mechanism and textured diffuser.

~~~text
Use RevSculta to inspect Camera-Motion.glb. Make the flash rise
9 mm instead of 6 mm and play the animation twice as fast.
Keep the rig and UVs, double the horizontal texture tiling on the
diffuser, and check the new keyframes. Save as Camera-Fast.glb.
~~~

| What you can change | What RevSculta edits |
| --- | --- |
| Animation | Clip name, speed, time offset and existing keyframe values, including morph weights |
| Rigging | Local joint poses, joint names and up to four skin influences per vertex |
| Textures | Extract images, replace PNG or JPEG maps, adjust UV scale, offset and rotation |
| Scene and materials | Node transforms, base color, roughness, metallic and emissive values |

In the desktop app, open the file, choose **Edit GLB**, inspect the source IDs and select an edit. Choose **Add edit** for each change, then **Save GLB copy**. In Codex or Claude Code, the same workflow uses `inspect_gltf`, `edit_gltf` and `extract_texture`. [See the exact operations and limits](docs/Guide.md#edit-a-gltf-scene).

The desktop viewport shows static geometry and base colors. Check motion and texture appearance in a glTF viewer. Rebuilding geometry as Sculta creates a static model and does not transfer the original rig, keyframes or texture mapping to new surfaces.

## Manual installation

Get the matching package from [GitHub Releases](https://github.com/vu-dang-huy-tran/rev-sculta/releases). Each package includes Sculta and the .NET runtime. [Build from source](#build-from-source) if you prefer.

| Platform | Package | Start |
| --- | --- | --- |
| macOS, Apple Silicon | `RevSculta-osx-arm64.zip` | Extract, move `RevSculta.app` to Applications and open it. |
| macOS, Intel | `RevSculta-osx-x64.zip` | Use the same steps as for Apple Silicon. |
| Linux, x86-64 | `RevSculta-linux-x64.tar.gz` | Extract with `tar -xzf`, then run `./RevSculta/RevSculta`. |
| Linux, ARM64 | `RevSculta-linux-arm64.tar.gz` | Use the same steps as for x86-64. |
| Windows, x64 | `RevSculta-Windows-x64.zip` | Extract the whole ZIP and start `RevSculta.exe`. |

Linux targets glibc distributions with X11 or XWayland for the editor. The MCP and conversion commands also run without a display. macOS builds are not notarized. See the [installation notes](docs/Guide.md) before first use.

### Connect the MCP server

In RevSculta, choose **Set up Codex / Claude** and select the existing project folder that contains your models. You can close the editor after setup.

For terminal setup, run the command for your platform. Replace the sample folder with your project path. On Windows and Linux, run the command from the extracted `RevSculta` directory.

~~~powershell
# Windows (PowerShell)
.\RevSculta.exe --setup "D:\Models\Camera" | Out-Host
~~~

~~~sh
# macOS
/Applications/RevSculta.app/Contents/MacOS/RevSculta --setup "$HOME/Models/Camera"

# Linux
./RevSculta --setup "$HOME/Models/Camera"
~~~

Setup registers the local command `RevSculta --mcp --root <project-folder>` using absolute paths in two project files.

| Client | Configuration file | Server entry |
| --- | --- | --- |
| Codex | `.codex/config.toml` | `[mcp_servers.revsculta]` |
| Claude Code | `.mcp.json` | `mcpServers.revsculta` |

If a file already exists, setup leaves it unchanged and prints the entry to merge. Keep these machine-specific files out of version control. Reopen the project in a new session and ask the agent to list the RevSculta tools. You should see `open_model` and `views`.

## Try the camera

1. Copy [Camera-Unnamed.glb](examples/Camera-Unnamed.glb) from `examples` into a new project folder.
2. [Connect the MCP server](#connect-the-mcp-server) for that folder if you haven't already.
3. Open the folder in a fresh Codex or Claude Code session. Approve the project and the `revsculta` server if prompted. Use a model that can inspect images.
4. Give your agent this prompt.

~~~text
Use RevSculta to open Camera-Unnamed.glb. Inspect the views and
identify the flash. Make the frame and diffuser 20% larger together.
Keep the viewfinder and the rest of the camera unchanged.
Check the result and save it in Camera_V2.
~~~

Open `Camera_V2/Modell.sculta` in RevSculta. Press **F5** to preview a change. Use **Export** to write a new 3D file. The source GLB stays intact.

**Want to try it without an agent?** Open [Camera-Flash.sculta](examples/Camera-Flash.sculta) in RevSculta. Change `flash_scale = 1.2` to `flash_scale = 1.0` and press **F5**. The frame returns from 27.6 mm to 23 mm wide. The diffuser follows it.

## What can you change next?

> Add a brown leather neck strap with brass fittings, stitching, and a padded neck section. Keep the larger flash.

![The sample camera before editing, with an enlarged flash, and with a stitched leather strap](docs/media/camera-edits.png)

| Stage | What to inspect | Files |
| --- | --- | --- |
| Input | The GLB has material colors but no names for the parts. | [GLB](examples/Camera-Unnamed.glb) · [Four views](docs/media/views.png) |
| Larger flash | A shared `flash_scale` moves and sizes both pieces around the same point. | [Sculta](examples/Camera-Flash.sculta) · [GLB](examples/Camera-Flash.glb) |
| Leather strap | Change `strap_width`, `strap_rise` or `pad_width` to adjust the fit. | [Sculta](examples/Camera-Strap.sculta) · [GLB](examples/Camera-Strap.glb) |

These are worked examples. The desktop converter suggests shapes. Your agent decides what the pieces do, names them, writes the parameters and checks the result. A new agent session may choose a different reconstruction.

## How a large mesh fits into a conversation

The mesh stays on disk while RevSculta works through it locally. Your agent asks for a parts list, images, measurements, cross-sections or a small piece of code. It can stage separate assemblies and check them together. RevSculta has no built-in language model and needs no separate AI key.

In the [300 MB test](tests/large.py), a binary STL contained **6,000,000 triangles** forming two densely subdivided boxes. The first `open_model` summary was **344 characters on Windows** and **342 on Ubuntu**. Asking for the smaller box returned 179 and 175 characters of Sculta code respectively. Those counts cover the text of the individual responses. Images, protocol data and later requests are separate. A complex scan with thousands of parts will behave differently.

RevSculta reads and processes files locally. **Your agent may send requested previews, measurements and code to its model provider.** Check the agent's data settings before working on confidential designs.

## What the importer can recover

- **Inputs** include static GLB/glTF 2.0, OBJ, STL, PLY, ASCII OFF, Medit text meshes and supported OGRE XML or binary meshes. Several unrelated formats use `.mesh`.
- **Editable shapes** include boxes, cylinders, tubes, revolved profiles and extrusions with holes. For geometry that does not fit, RevSculta can embed triangles or reference OBJ files. Keep any `meshes/` folder with the script.
- **Editor exports** include GLB, STL, OBJ, 3MF and STEP.

A mesh can lose the original design history and part boundaries. A fused scan may need manual work. If the choice of part is ambiguous, ask the agent to show its selection before saving.

<details>
<summary>Desktop screenshots</summary>

**Linux and macOS interface** (captured on Ubuntu)

![RevSculta desktop on Ubuntu](docs/media/linux.png)

![Sculta code and 3D preview on Ubuntu](docs/media/editor.png)

**Windows interface**

![Windows editor with conversion controls and parts list](docs/media/desktop.png)

</details>

## Build from source

Install the **.NET 8 SDK**. Use **Python 3.11+** for macOS and Linux packaging and for the optional test suite. Run commands from the repository root. The first build downloads runtime packages.

### macOS and Linux

~~~sh
python3 packaging/build.py linux-x64
~~~

Replace `linux-x64` with `linux-arm64`, `osx-arm64` or `osx-x64`. The script verifies the official engine archive's SHA-256, bundles it with the editor and creates the archive in `dist/`. Build Mac packages on macOS with the Xcode command line tools for ad-hoc signing and signature verification.

After extracting a Linux package, test it with

~~~sh
python3 tests/portable.py ./RevSculta/RevSculta
python3 tests/mcp.py ./RevSculta/RevSculta
~~~

For macOS, use `RevSculta.app/Contents/MacOS/RevSculta` as the executable. The portable tests exercise MCP, setup, command-line conversion, mesh formats and the Sculta engine without a display. To test the actual editor, run the executable with `--check-desktop .build` in a graphical session.

### Windows

In PowerShell, run

~~~powershell
.\build.ps1
.\dist\RevSculta\RevSculta.exe
~~~

The build creates `dist/RevSculta-Windows-x64.zip`. The first restore may download .NET runtime packs. The optional checks use Python 3, with NumPy required only for the large-file test.

~~~powershell
.\build.ps1 -Tests
python tests/camera_demo.py .\dist\RevSculta\RevSculta.exe
python tests/large.py .\dist\RevSculta\RevSculta.exe
~~~

The camera replay uses known part IDs to test the MCP editing path. It creates a new `Camera_Demo` folder. The load test generates its own temporary STL.

## Project notes

RevSculta is an independent companion to Sculta. It adds mesh analysis and selective reconstruction, then calls the unmodified [Sculta 0.6.0 CLI](https://github.com/wrong-nebula/sculta/releases/tag/v0.6.0) to evaluate code and export geometry. One RevSculta MCP connection is enough for the workflow above.

The [Sculta MIT license](engine/LICENSE-sculta.txt) covers the bundled engine. Windows builds are unsigned. The macOS and Linux editor uses [Avalonia](https://github.com/AvaloniaUI/Avalonia). Third-party notices ship with the packages.

[Command-line usage, troubleshooting and limits](docs/Guide.md) · [Codex MCP setup](https://developers.openai.com/codex/mcp/) · [Claude Code MCP setup](https://code.claude.com/docs/en/mcp)
