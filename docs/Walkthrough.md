# RevSculta walkthrough

[Watch the video](media/RevSculta.mp4) · [Download the English captions](media/RevSculta.en.vtt) · [Follow along in the guide](Guide.md)

This 94-second walkthrough uses the camera supplied in the [examples folder](../examples). The 3D animation illustrates the edits. The Windows setup screen and four-view image come from RevSculta. The narration uses synthetic English voices.

## 00:00 · A camera with no part names

This camera has 27 parts. None of them have names. So how do you tell an AI agent to make the flash bigger?

With RevSculta, you can ask Codex or Claude Code to inspect the model and turn the parts into editable code.

*On screen, the camera separates into its components. A wireframe reveals the triangles behind the surfaces.*

## 00:18 · Connect your project

First, connect RevSculta to the folder that holds your model. Reopen that folder in your agent, and ask for a 20% larger flash.

*Select **Set up Codex / Claude** in the bottom right corner of the [Windows app](media/desktop.png). The prompt asks the agent to open `Camera-Unnamed.glb` and keep the viewfinder unchanged.*

## 00:29 · Identify the right part

Through MCP, the agent can request four views, then pick a point to find the part underneath.

See that pale rectangle on the left? That's the diffuser. The dark window on the right is the viewfinder. We want to leave that alone.

*The point at (144, 150) in the [full preview](media/views.png) identifies part 8. The gray frame is part 5.*

## 00:48 · Change one parameter

The agent groups the diffuser with its frame, and gives them one shared scale factor in Sculta. Change that value from one to one point two, and watch both pieces grow together.

*In [Camera-Flash.sculta](../examples/Camera-Flash.sculta), changing `flash_scale` from `1.0` to `1.2` increases the width of the frame from 23 mm to 27.6 mm.*

## 01:02 · Check the edit and add a strap

RevSculta checks the result and saves a new model alongside the script. Now ask for a leather strap. The agent can build on the same design.

*The flash edit keeps all 27 camera parts. The [strap version](../examples/Camera-Strap.sculta) has 52 parts, including brass fittings, stitching and a padded neck section.*

## 01:14 · A separate large-file test

What if the file is 300 megabytes? In a separate test, we used two boxes made of six million triangles. The mesh stayed on the computer.

*The animation simplifies the grid for readability. In the [load test](../tests/large.py), the first response contained 344 characters of English summary text. Images and follow-up requests are separate.*

## 01:30 · Try it

Try it with the sample camera, and make it yours.

[Open the sample GLB](../examples/Camera-Unnamed.glb) · [Return to the README](../README.md)
