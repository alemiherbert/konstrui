"""Runs a function in a forked copy of this process and returns its result.

OpenSees 3.8.0 keeps constraint equations after wipe() (the next model then stops with 'Constrained Node does not
exist in Domain'), and it ends the whole process on some errors, so every OpenSees model gets its own process."""
import os, pickle, sys, tempfile, signal

def isolated(fn, *a, timeout=600, quiet=True, **k):
    r, w = os.pipe(); pid = os.fork()
    if pid == 0:
        try:
            os.close(r)
            if quiet:
                dn = os.open(os.devnull, os.O_WRONLY); os.dup2(dn, 2)
            signal.alarm(timeout)
            try: res = ("ok", fn(*a, **k))
            except BaseException as x: res = ("err", f"{type(x).__name__}: {x}")
            with os.fdopen(w, "wb") as f: pickle.dump(res, f)
        finally: os._exit(0)
    os.close(w)
    with os.fdopen(r, "rb") as f: data = f.read()
    os.waitpid(pid, 0)
    if not data: raise RuntimeError("OpenSees process ended without a result")
    tag, v = pickle.loads(data)
    if tag == "err": raise RuntimeError(v)
    return v
