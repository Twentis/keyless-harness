# notion-code bridge for Blender.
# Connects Blender to the local bridge (notion-code bridge) and runs the Python code it sends, inside this Blender.
#
# Use it in one of two ways:
#   1. Start Blender with it:   blender --python blender_addon.py
#   2. Install it once:         Edit > Preferences > Add-ons > Install from Disk, choose this file, enable it.

bl_info = {
    "name": "notion-code bridge",
    "author": "notion-code",
    "version": (1, 0, 0),
    "blender": (3, 2, 0),
    "category": "Development",
    "description": "Lets the notion-code agent run Python in this Blender through a local bridge",
}

import contextlib
import io
import json
import os
import queue
import threading
import traceback
import urllib.request

import bpy

PORT = int(os.environ.get("NOTION_CODE_BRIDGE_PORT", "8791"))
URL = f"http://127.0.0.1:{PORT}"
MAX_OUTPUT = 100_000

_jobs = queue.Queue()
_stop = threading.Event()
_thread = None
# no system proxy: the bridge is on this PC
_opener = urllib.request.build_opener(urllib.request.ProxyHandler({}))


def _request(method, path, body=None, timeout=30):
    data = json.dumps(body).encode("utf-8") if body is not None else None
    req = urllib.request.Request(URL + path, data=data, method=method,
                                 headers={"Content-Type": "application/json", "X-Bridge": "1"})
    with _opener.open(req, timeout=timeout) as r:
        return r.status, r.read()


def _poll_loop():
    """Background thread: only talks to the bridge. Blender's data is touched on the main thread."""
    while not _stop.is_set():
        try:
            status, raw = _request("GET", "/poll?app=blender")
            if status != 200:
                continue
            job = json.loads(raw)
            done = threading.Event()
            result = {}
            _jobs.put((job, result, done))
            while not done.wait(0.5):
                if _stop.is_set():
                    return
            _request("POST", "/result", {"id": job.get("id"), **result})
        except Exception:
            _stop.wait(3)  # the bridge is not running yet, or the connection dropped


def _view3d_context():
    """A 3D viewport to run in, so that viewport operators work. Empty when Blender has no window."""
    wm = bpy.context.window_manager
    for window in getattr(wm, "windows", []):
        for area in window.screen.areas:
            if area.type == "VIEW_3D":
                region = next((r for r in area.regions if r.type == "WINDOW"), None)
                return {"window": window, "screen": window.screen, "area": area, "region": region}
    return {}


def _run(code):
    out = io.StringIO()
    ok = True
    try:
        with contextlib.redirect_stdout(out), contextlib.redirect_stderr(out):
            with bpy.context.temp_override(**_view3d_context()):
                exec(compile(code, "<notion-code>", "exec"), {"__name__": "__main__", "bpy": bpy})
    except BaseException:
        ok = False
        out.write(traceback.format_exc())
    text = out.getvalue()
    if len(text) > MAX_OUTPUT:
        text = text[:MAX_OUTPUT] + "\n… (output cut)"
    return ok, text


def _drain():
    """Main-thread timer: runs the waiting code."""
    while True:
        try:
            job, result, done = _jobs.get_nowait()
        except queue.Empty:
            break
        ok, text = _run(str(job.get("code", "")))
        result.update(ok=ok, output=text)
        done.set()
    return 0.2


def register():
    global _thread
    _stop.clear()
    if _thread is None or not _thread.is_alive():
        _thread = threading.Thread(target=_poll_loop, name="notion-code-bridge", daemon=True)
        _thread.start()
    if not bpy.app.timers.is_registered(_drain):
        bpy.app.timers.register(_drain, persistent=True)
    print(f"notion-code bridge: waiting for the bridge on {URL}")


def unregister():
    _stop.set()
    if bpy.app.timers.is_registered(_drain):
        bpy.app.timers.unregister(_drain)


if __name__ == "__main__":
    register()
