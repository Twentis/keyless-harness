---
name: connect
title: Blender & Roblox Studio
icon: 🔌
description: Connect to a running Blender or Roblox Studio on the user's PC and control it with code (Python in Blender, Luau in Roblox Studio)
triggers: blender, блендер, bpy, roblox, роблокс, roblox studio, luau, place в роблокс
files: *.blend, *.rbxl, *.rbxlx, *.luau
---

# Connecting to Blender and Roblox Studio

Goal: run your code inside the program the user has open, see the result, and repeat until the task is done.

How it works: a small bridge runs on this PC. Blender (through an add-on) and Roblox Studio (through a plugin) ask the bridge for code, run it and send back what was printed. You send code with one command.

The files are in this skill's folder (its path is shown below the instructions): `blender_addon.py` and `roblox_plugin.lua`. Use them from there; you cannot change them. Below, `SKILL` means that folder's path. Put paths in quotes when they contain spaces.

The bridge is built into keyless itself. Below, `PROGRAM` means the "Program file" path shown below the instructions. For example: `"PROGRAM" bridge status`.

## 1. Start the bridge (once per session)

1. Check it first: `"PROGRAM" bridge status`. If it prints the two apps, the bridge is already running.
2. If it says the bridge is not running, start it with run_command and `background: true`: `"PROGRAM" bridge serve`. Keep that job running; do not start a second one.
3. `status` shows `blender: connected` or `roblox: connected` when the app is ready.

The bridge listens only on this PC (port 8791). Do not expose it to the network or the internet.

## 2. Blender

**Connect.** Ask the user which they prefer, or choose the first when Blender is not open:

- Start Blender yourself with the add-on (run_command, `background: true`): `blender --python "SKILL/blender_addon.py"`. To open a file: `blender "scene.blend" --python "SKILL/blender_addon.py"`. If `blender` is not found, look for it in the usual places (Windows: `C:\Program Files\Blender Foundation\`, macOS: `/Applications/Blender.app/Contents/MacOS/Blender`) or ask the user for the path.
- Or the user installs it once in an open Blender: Edit → Preferences → Add-ons → Install from Disk → choose `blender_addon.py` → enable "keyless bridge". After that every Blender start connects by itself.

**Run code.** Write a Python file in the project (for example `tmp_blender.py`) and send it:

`"PROGRAM" bridge run blender tmp_blender.py`

For one line: `"PROGRAM" bridge run blender --code "print(bpy.app.version_string)"`.

- `bpy` is already imported. Everything you `print` comes back to you; an error comes back with its traceback and exit code 1.
- Look before you change: first print what is in the scene (`[o.name for o in bpy.data.objects]`, the active object, the frame range).
- Prefer the data API (`bpy.data`, `obj.location`, `mesh.from_pydata`) over `bpy.ops`; it does not depend on what the user has selected. Viewport operators run in the 3D viewport of the open window.
- Blender's window is frozen while your code runs. Keep each run short. For a long render do not wait inside the bridge: save the file and render in a separate process with `blender --background file.blend --render-anim` as a background job.
- To show the user a result, render a still to a file (`bpy.ops.render.render(write_still=True)` with `scene.render.filepath` set) and give them the path.
- Before a large change tell the user to save, or save a copy yourself with `bpy.ops.wm.save_as_mainfile(filepath=..., copy=True)`. The user can undo with Ctrl+Z only partly.

## 3. Roblox Studio

Roblox Studio runs on Windows and macOS only.

**Connect (once).**

1. Copy `roblox_plugin.lua` into Studio's plugins folder (create the folder if it is missing):
   - Windows: `%LOCALAPPDATA%\Roblox\Plugins`
   - macOS: `~/Documents/Roblox/Plugins`
2. Ask the user to restart Roblox Studio and open their place. Studio loads plugins only when it starts.
3. A "keyless" button appears in the Plugins tab; it is on by default. The first time, Studio may ask the user to allow the plugin to make HTTP requests to `localhost`: they must allow it.
4. Check with `status`. If it stays "not connected", ask the user to look at Studio's Output window for a "keyless bridge" message, and to check Plugins → Manage Plugins for the HTTP permission.

**Run code.** Write a Luau file in the project (for example `tmp_roblox.luau`) and send it:

`"PROGRAM" bridge run roblox tmp_roblox.luau`

- The code runs in the place being edited, with plugin rights: it can create and change instances and read and write script sources (`script.Source`).
- Everything you `print` or `warn` comes back, and so do the values you `return`. An error comes back with its traceback and exit code 1.
- Look before you change: print the children of `workspace`, `ServerScriptService`, `ReplicatedStorage` and the like first.
- Each run is one undo step in Studio (Ctrl+Z).
- Create scripts with `Instance.new("Script")` (or `LocalScript`, `ModuleScript`), set `.Source` and `.Parent`. Game scripts do not run in edit mode; the user tests them with Play. The connection works only while Studio is in edit mode, not during a play test.
- Nothing is saved or published by your code. Tell the user to save (Ctrl+S) or publish when the work is right. Never publish for them.

## 4. Rules

- Send small steps and read the output of each one before the next.
- The default wait is 60 s; add `--timeout 85` for slower code. A command cannot take more than about 95 s, so split longer work into steps.
- "No answer" usually means a dialog is open in the app or the code is still running. Ask the user to look at the app; do not send the same code again blindly.
- Do not delete the user's objects, files or scripts unless they asked for exactly that. When in doubt, add a new object or make a copy.
- Remove your temporary script files when the task is done. Leave the bridge running if the user may continue; stop it with job_kill when they are finished.

Answer format: what you changed in the scene or place, how the user can see it, and what they should do next (save, press Play, render).
