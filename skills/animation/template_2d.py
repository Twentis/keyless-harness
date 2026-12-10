"""2D animation template (matplotlib): a ball bouncing along a travelling wave.

Run:  python template_2d.py            -> anim_2d.mp4 (or anim_2d.gif without ffmpeg)
      python template_2d.py --preview  -> small and short, for a quick check
"""
import shutil
import sys

import matplotlib
matplotlib.use("Agg")  # render without a window
import matplotlib.pyplot as plt
import numpy as np
from matplotlib.animation import FuncAnimation

PREVIEW = "--preview" in sys.argv
FPS = 12 if PREVIEW else 30
SECONDS = 2 if PREVIEW else 6
WIDTH, HEIGHT = (480, 270) if PREVIEW else (1280, 720)
OUT = "anim_2d"

DPI = 100
fig, ax = plt.subplots(figsize=(WIDTH / DPI, HEIGHT / DPI), dpi=DPI)
ax.set_xlim(0, 2 * np.pi)
ax.set_ylim(-1.6, 1.6)
ax.set_axis_off()

x = np.linspace(0, 2 * np.pi, 300)
(line,) = ax.plot([], [], lw=3, color="#2f6fed")
(ball,) = ax.plot([], [], "o", ms=18, color="#ff7a59")


def update(frame):
    t = frame / FPS  # seconds; motion depends on time, not on the frame number
    phase = 2 * np.pi * t / SECONDS  # one full period, so the animation loops
    line.set_data(x, np.sin(x - phase))
    bx = np.pi
    ball.set_data([bx], [np.sin(bx - phase) + 0.25])
    return line, ball


anim = FuncAnimation(fig, update, frames=FPS * SECONDS, blit=True)

if shutil.which("ffmpeg"):
    path = OUT + ".mp4"
    anim.save(path, writer="ffmpeg", fps=FPS, dpi=DPI)
else:
    path = OUT + ".gif"
    anim.save(path, writer="pillow", fps=FPS, dpi=DPI)
print("saved", path)
