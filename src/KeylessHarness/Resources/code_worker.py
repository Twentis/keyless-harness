# Keyless Harness Code Mode sandbox worker (adapted from PC Bridge code_mode.py).
from __future__ import annotations

import ast
import builtins
import io
import json
import sys
import time
import traceback
from typing import Any

MAX_SLEEP_SEC = 10.0

SAFE_MODULES = frozenset({
    "base64", "bisect", "collections", "copy", "csv", "dataclasses", "datetime",
    "decimal", "difflib", "enum", "fnmatch", "fractions", "functools", "hashlib",
    "heapq", "html", "itertools", "json", "math", "operator", "pprint", "random",
    "re", "shlex", "statistics", "string", "textwrap", "time", "typing",
    "urllib.parse", "uuid",
})

FORBIDDEN_NAMES = frozenset({
    "__builtins__", "__import__", "__loader__", "__spec__", "__package__",
    "__cached__", "__file__", "__name__", "open", "eval", "exec", "compile",
    "globals", "locals", "vars", "dir", "getattr", "setattr", "delattr",
    "input", "breakpoint", "memoryview", "object",
})


class SandboxViolation(Exception):
    pass


class _SafeTimeProxy:
    def __init__(self, real_time: Any) -> None:
        self._real = real_time

    def sleep(self, secs: float) -> None:
        val = float(secs)
        if val < 0:
            raise ValueError("sleep seconds must be >= 0")
        if val > MAX_SLEEP_SEC:
            raise ValueError(f"time.sleep capped at {MAX_SLEEP_SEC}s in sandbox")
        self._real.sleep(val)

    def __getattr__(self, name: str) -> Any:
        if name.startswith("_"):
            raise AttributeError(name)
        return getattr(self._real, name)


def _safe_import(name: str, globals=None, locals=None, fromlist=(), level=0):
    if level != 0:
        raise ImportError("Relative imports are not allowed in sandbox")
    if name not in SAFE_MODULES:
        raise ImportError(f"Module '{name}' is not allowed in sandbox")
    mod = __import__(name, globals, locals, fromlist, 0)
    if name == "time":
        return _SafeTimeProxy(mod)
    return mod


class _SandboxASTValidator(ast.NodeVisitor):
    def visit_Import(self, node: ast.Import) -> None:
        for alias in node.names:
            if alias.name not in SAFE_MODULES:
                raise SandboxViolation(f"Import of '{alias.name}' is not allowed")
        self.generic_visit(node)

    def visit_ImportFrom(self, node: ast.ImportFrom) -> None:
        if node.level != 0 or not node.module or node.module not in SAFE_MODULES:
            raise SandboxViolation(f"Import from '{node.module}' is not allowed")
        for alias in node.names:
            if alias.name == "*" or alias.name.startswith("_"):
                raise SandboxViolation(f"Disallowed import symbol '{alias.name}'")
        self.generic_visit(node)

    def visit_Attribute(self, node: ast.Attribute) -> None:
        if node.attr.startswith("__"):
            raise SandboxViolation(f"Access to dunder attribute '{node.attr}' is not allowed")
        self.generic_visit(node)

    def visit_Name(self, node: ast.Name) -> None:
        if node.id in FORBIDDEN_NAMES:
            raise SandboxViolation(f"Use of '{node.id}' is not allowed in sandbox")
        self.generic_visit(node)

    def visit_AsyncFunctionDef(self, node: ast.AsyncFunctionDef) -> None:
        raise SandboxViolation("async def is not allowed in sandbox; all keyless calls are synchronous")

    def visit_Await(self, node: ast.Await) -> None:
        raise SandboxViolation("await is not allowed in sandbox; all keyless calls are synchronous")


def compile_sandbox(code: str):
    tree = ast.parse(code, filename="<execute_code>", mode="exec")
    _SandboxASTValidator().visit(tree)
    body = list(tree.body)
    if body and isinstance(body[-1], ast.Expr):
        body[-1] = ast.Return(value=body[-1].value)
    fn_def = ast.FunctionDef(
        name="__keyless_main__",
        args=ast.arguments(posonlyargs=[], args=[], kwonlyargs=[], kw_defaults=[], defaults=[]),
        body=body or [ast.Return(value=ast.Constant(value=None))],
        decorator_list=[],
    )
    mod = ast.Module(body=[fn_def], type_ignores=[])
    ast.fix_missing_locations(mod)
    return compile(mod, filename="<execute_code>", mode="exec")


def _safe_type(obj):
    return type(obj)


def _build_safe_builtins() -> dict[str, Any]:
    allowed = (
        "abs", "all", "any", "ascii", "bin", "bool", "bytearray", "bytes", "callable",
        "chr", "complex", "dict", "divmod", "enumerate", "filter", "float", "format",
        "frozenset", "hash", "hex", "int", "isinstance", "issubclass", "iter", "len",
        "list", "map", "max", "min", "next", "oct", "ord", "pow", "print", "range",
        "repr", "reversed", "round", "set", "slice", "sorted", "str", "sum", "tuple",
        "zip",
        "Exception", "ValueError", "TypeError", "KeyError", "IndexError", "RuntimeError",
        "StopIteration", "AssertionError", "ZeroDivisionError", "LookupError", "ArithmeticError",
        "AttributeError", "ImportError",
    )
    env = {k: getattr(builtins, k) for k in allowed}
    env["__import__"] = _safe_import
    env["type"] = _safe_type
    env["True"] = True
    env["False"] = False
    env["None"] = None
    return env


class _KeylessProxy:
    def __init__(self, available_tools: list[str], call_fn) -> None:
        self._available = list(available_tools)
        self._call = call_fn

    def available(self) -> list[str]:
        return list(self._available)

    def call(self, name: str, *args: Any, **kwargs: Any) -> Any:
        return self._call(name, args, kwargs)

    def __getattr__(self, name: str) -> Any:
        if name.startswith("_"):
            raise AttributeError(name)
        def _invoke(*args: Any, **kwargs: Any) -> Any:
            return self._call(name, args, kwargs)
        return _invoke


def _json_safe(val: Any) -> Any:
    if val is None or isinstance(val, (bool, int, float, str)):
        return val
    if isinstance(val, (list, tuple)):
        return [_json_safe(x) for x in val]
    if isinstance(val, dict):
        return {str(k): _json_safe(v) for k, v in val.items()}
    return str(val)


def main() -> int:
    for _stream in (sys.stdin, sys.stdout, sys.stderr):
        if hasattr(_stream, "reconfigure"):
            try:
                _stream.reconfigure(encoding="utf-8", errors="strict")
            except Exception:
                pass
    raw_in = sys.stdin
    raw_out = sys.stdout
    buf = io.StringIO()
    sys.stdout = buf
    try:
        line = raw_in.readline()
        if not line:
            return 1
        req = json.loads(line)
        code = req.get("code", "")
        available = req.get("tools", [])

        def rpc_call(name: str, args: tuple, kwargs: dict) -> Any:
            payload = {"type": "call", "name": name, "args": _json_safe(list(args)), "kwargs": _json_safe(kwargs)}
            raw_out.write(json.dumps(payload, ensure_ascii=True) + "\n")  # B25: ASCII on the pipe, whatever the console code page
            raw_out.flush()
            resp_line = raw_in.readline()
            if not resp_line:
                raise RuntimeError("Host closed RPC pipe")
            resp = json.loads(resp_line)
            if not resp.get("ok"):
                raise RuntimeError(resp.get("error", f"Tool '{name}' failed"))
            return resp.get("result")

        compiled = compile_sandbox(code)
        proxy = _KeylessProxy(available, rpc_call)
        g: dict[str, Any] = {
            "__builtins__": _build_safe_builtins(),
            "keyless": proxy,
            "pcbridge": proxy,
        }
        exec(compiled, g, g)
        res = g["__keyless_main__"]()
        out_msg = {"type": "done", "ok": True, "result": _json_safe(res), "stdout": buf.getvalue()}
    except Exception as exc:
        out_msg = {
            "type": "done",
            "ok": False,
            "error": f"{type(exc).__name__}: {exc}",
            "stdout": buf.getvalue(),
            "traceback": traceback.format_exc(limit=6),
        }
    raw_out.write(json.dumps(out_msg, ensure_ascii=True) + "\n")  # B25: never UnicodeEncodeError on a cp1251 stdout
    raw_out.flush()
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
