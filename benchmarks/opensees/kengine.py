"""Client for konstrui-engine: the shipped engine program, driven over its own protocol
(host/PROTOCOL.md): 4-byte little-endian length + UTF-8 JSON, both ways."""
import json, os, struct, subprocess, atexit

ENGINE = os.environ.get("KONSTRUI_ENGINE", os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", "target", "release", "konstrui-engine"))

class EngineError(Exception):
    def __init__(self, err):
        super().__init__(f"{err.get('code')}: {err.get('message')}")
        self.code, self.err = err.get("code"), err

class Engine:
    def __init__(self, path=ENGINE):
        self.p = subprocess.Popen([path], stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL)
        self.n = 0
        atexit.register(self.close)
    def close(self):
        try: self.p.stdin.close(); self.p.wait(2)
        except Exception: self.p.kill()
    def _read(self, n):
        b = b""
        while len(b) < n:
            c = self.p.stdout.read(n - len(b))
            if not c: raise RuntimeError("engine closed its output (crash?)")
            b += c
        return b
    def call(self, method, inp=None, **options):
        self.n += 1
        params = {} if inp is None else {"input": inp}
        if options: params["options"] = options
        body = json.dumps({"v": 1, "id": self.n, "method": method, "params": params or None}, allow_nan=False).encode()
        self.p.stdin.write(struct.pack("<I", len(body)) + body); self.p.stdin.flush()
        a = json.loads(self._read(struct.unpack("<I", self._read(4))[0]))
        assert a["id"] == self.n
        if not a["ok"]: raise EngineError(a["error"])
        return a["result"]

def known_issues(res):
    """ids of the engine's own warnings attached to a result (searched at any depth)."""
    out = set()
    def walk(v):
        if isinstance(v, dict):
            if v.get("code") == "known_issue": out.add(v.get("phase"))
            for x in v.values(): walk(x)
        elif isinstance(v, list):
            for x in v: walk(x)
    walk(res); return sorted(x for x in out if x)
