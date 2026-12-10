"""3D animation template (matplotlib): a rippling surface with the camera turning around it.

Run:  python template_3d.py            -> anim_3d.mp4 (or anim_3d.gif without ffmpeg)
      python template_3d.py --preview  -> small and short, for a quick check
"""
import shutil
import sys

import matplotlib
matplotlib.use("Agg")  # render without a window
import matplotlib.pyplot as plt
import numpy as np
from matplotlib.animation import FuncAnimation

PREVIEW = "--preview" in sys.argv
FPS = 10 if PREVIEW else 30
SECONDS = 2 if PREVIEW else 8
WIDTH, HEIGHT = (480, 360) if PREVIEW else (1280, 960)
GRID = 30 if PREVIEW else 70
OUT = "anim_3d"

DPI = 100
fig = plt.figure(figsize=(WIDTH / DPI, HEIGHT / DPI), dpi=DPI)
ax = fig.add_subplot(projection="3d")

u = np.linspace(-4, 4, GRID)
X, Y = np.meshgrid(u, u)
R = np.sqrt(X**2 + Y**2)


def update(frame):
    t = frame / FPS
    p = t / SECONDS  # progress 0..1
    # a 3D surface cannot be updated in place, so it is redrawn each frame
    ax.clear()
    ax.set_xlim(-4, 4)
    ax.set_ylim(-4, 4)
    ax.set_zlim(-1.5, 1.5)  # fixed limits keep the scene from jumping
    ax.set_axis_off()
    Z = np.cos(R * 2 - 2 * np.pi * 2 * p) * np.exp(-R / 4)
    ax.plot_surface(X, Y, Z, cmap="viridis", linewidth=0, antialiased=True)
    ax.view_init(elev=30, azim=360 * p)  # one full turn, so the animation loops


anim = FuncAnimation(fig, update, frames=FPS * SECONDS)

if shutil.which("ffmpeg"):
    path = OUT + ".mp4"
    anim.save(path, writer="ffmpeg", fps=FPS, dpi=DPI)
else:
    path = OUT + ".gif"
    anim.save(path, writer="pillow", fps=FPS, dpi=DPI)
print("saved", path)
