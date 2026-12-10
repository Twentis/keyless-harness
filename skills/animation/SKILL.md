---
name: animation
title: Animation
icon: 🎞
description: Make a 2D or 3D animation with Python (matplotlib, Manim or Blender) and render it to MP4 or GIF
triggers: анимац, анимир, ролик, видео, гифк, gif, mp4, manim, matplotlib анимац, render video, animation, animate, video
files: *.mp4, *.gif
---

# 2D / 3D animation with Python

Goal: a video or GIF the user can open, plus the script that made it, rendered quickly enough to iterate.

## 1. Pick the tool
- **matplotlib** — charts, moving points and lines, simple 2D shapes, 3D surfaces and orbits. Default: small, pip-installable, renders without a window.
- **Manim** (`pip install manim`) — explainer videos with formulas, text, transformations, camera moves. Needs ffmpeg; `MathTex` also needs LaTeX, so use `Text` when LaTeX is missing.
- **Blender** (`blender --background --python script.py`) — real 3D: meshes, materials, lights, cameras. Only if Blender is installed or the user agrees to install it. (For a Blender window the user has open, see the connect skill.)
- **pygame / Pillow** — pixel or sprite animation drawn frame by frame.

If the request does not say: matplotlib for data and simple scenes, Manim for explanations, Blender for realistic 3D. Ask only when the choice changes the result a lot.

## 2. Prepare
1. Check: `python --version`, `ffmpeg -version`, `python -c "import matplotlib"`.
2. Install missing Python packages into a virtual environment in the project (`python -m venv .venv`), not into the system Python. Ask before installing large programs (Blender, LaTeX, ffmpeg).
3. Without ffmpeg you can still save a GIF with Pillow (`writer="pillow"`); say so instead of failing.

## 3. Write the script
- Start from the templates of this skill: `template_2d.py`, `template_3d.py` (read them with use_skill and the file parameter).
- Never open a window: `matplotlib.use("Agg")` before importing pyplot, no `plt.show()`; Blender always with `--background`.
- Settings at the top: `FPS`, `SECONDS`, `WIDTH`, `HEIGHT`, `OUT`; frames = `FPS * SECONDS`.
- Motion depends on time `t = frame / FPS`, so speed stays the same when FPS changes.
- Easing for smooth starts and stops: `s = 3*p*p - 2*p*p*p` for progress `p` in 0…1.
- matplotlib: update existing artists (`line.set_data`, `scatter.set_offsets`) instead of redrawing; in 3D move the camera with `ax.view_init(elev, azim)` and fix the axis limits.
- Loops: the last frame leads into the first (full periods of sin/cos, a full 360° turn).
- Good defaults for looks: a dark or plain background, one accent color, no chart junk (hide the axes unless they mean something), anti-aliased lines, 1080p only for the final render.

## 4. Render in two steps
1. **Preview**: low resolution, 2–3 seconds, 10–15 fps, finished in well under a minute. Check the file exists and is not empty; save one frame as PNG and look at it.
2. **Final**: only after the preview is right. A command may run about 95 s, so start long renders with `background: true` and follow them with job_status. Tell the user roughly how long it will take.

Commands: `python anim.py` · `manim -ql scene.py SceneName` (preview) / `-qh` (final) · `blender --background --python scene.py` · MP4 → GIF: `ffmpeg -i out.mp4 -vf "fps=15,scale=480:-1:flags=lanczos" out.gif`.

## 5. If it fails
- "ffmpeg not found" / "unknown file extension: .mp4" → install ffmpeg or save a GIF.
- Empty or black video → the axis limits or the camera do not look at the objects; check one PNG frame.
- Very slow → lower resolution, frames and point count first; Eevee instead of Cycles in Blender.
- Too big → fewer fps, smaller size, MP4 instead of GIF.

Answer format: the path of the video or GIF, its length, size and fps, the path of the script, and the command to render it again. Mention anything you installed.
