"""SpecOps helper for Python scripts: the run's parameters and context, and output SpecOps shows in its own way.

    from specops import params, context, warning, verbose, debug, information, error, progress, result

    print(f"Hello {params.Name}")              # Output
    warning("Disk is nearly full")              # Warning (and information, verbose, debug, error)
    result([{"Name": "alpha", "Size": 42}])     # rows for the Results view and CSV/JSON export

Files written to context.output_dir can be downloaded from the run page.

Anything written to stderr (including the logging module) shows as Information. A non-zero exit code, such as an
uncaught exception, fails the run; error() marks it "completed with errors".

Run outside SpecOps (python script.py), params and context are empty and output is printed as plain text.
"""

import datetime as _dt
import json as _json
import os as _os
import sys as _sys

__all__ = [
    "Credential",
    "context",
    "debug",
    "error",
    "information",
    "params",
    "progress",
    "result",
    "verbose",
    "warning",
]

# Lines starting with this go to SpecOps instead of the Output stream (the record separator never appears in text).
_MARKER = "\x1eSPECOPS "


class Credential:
    """A stored credential from the SpecOps vault. Printing it shows the user name, never the password."""

    __slots__ = ("username", "password")

    def __init__(self, username, password):
        self.username = username
        self.password = password

    def __repr__(self):
        return f"Credential(username={self.username!r})"

    def __str__(self):
        return self.username


class _Values(dict):
    """A dict whose keys can also be read as attributes: params.Name or params["Name"]."""

    def __getattr__(self, name):
        try:
            return self[name]
        except KeyError:
            raise AttributeError(f"'{name}' wasn't supplied to this run") from None


def _decode(value):
    if not isinstance(value, dict) or "$type" not in value:
        return value

    kind = value["$type"]
    if kind == "datetime":
        return _dt.datetime.fromisoformat(value["value"])
    if kind == "time":
        return _dt.time.fromisoformat(value["value"])
    if kind == "timedelta":
        return _dt.timedelta(seconds=value["value"])
    if kind == "credential":
        return Credential(value["username"], value["password"])
    raise ValueError(f"Unknown SpecOps value type '{kind}'")


def _read_input():
    # SpecOps writes one line of JSON to stdin. Run by hand, there's nothing to read (and no prompt to wait on).
    if _sys.stdin is None or _sys.stdin.isatty():
        return {}

    line = _sys.stdin.readline()
    return _json.loads(line) if line.strip() else {}


_input = _read_input()
params = _Values({name: _decode(value) for name, value in _input.get("params", {}).items()})
context = _Values(_input.get("context", {}))
# The run's folder for files to download from the run page (the current folder when run by hand).
context["output_dir"] = _os.environ.get("SPECOPS_OUTPUT_DIR") or _os.getcwd()
_in_specops = bool(_input)


def _emit(kind, **data):
    if _in_specops:
        _sys.stdout.write(_MARKER + _json.dumps({"kind": kind, **data}, default=str) + "\n")
        _sys.stdout.flush()
    else:
        print(f"{kind.upper()}: {data.get('text', data)}")


def warning(message):
    _emit("warning", text=str(message))


def information(message):
    _emit("information", text=str(message))


def verbose(message):
    _emit("verbose", text=str(message))


def debug(message):
    _emit("debug", text=str(message))


def error(message):
    """Reports an error without stopping the script; the run finishes as "completed with errors"."""
    _emit("error", text=str(message))


def progress(activity, status="", percent=None):
    _emit("progress", activity=str(activity), status=str(status), percent=percent)


def _text(value):
    if value is None:
        return None
    if isinstance(value, (list, tuple, set)):
        return ", ".join(str(v) for v in value)
    return str(value)


def result(rows, type_name="Object"):
    """Adds rows to the Results view: a dict, an object, or a list of them. One table per type_name."""
    if isinstance(rows, dict) or not hasattr(rows, "__iter__") or isinstance(rows, str):
        rows = [rows]

    for row in rows:
        if not isinstance(row, dict):
            row = vars(row) if hasattr(row, "__dict__") else {"Value": row}
        _emit("result", type=str(type_name), row={str(k): _text(v) for k, v in row.items()})
