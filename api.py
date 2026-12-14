"""Read-only HTTP API in front of the bundled Qdrant. Standard library only."""
import json, os, time, urllib.error, urllib.request
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from urllib.parse import parse_qs, urlparse

Q = "http://127.0.0.1:6333"
EXPORT = "/app/export"
META = json.load(open(f"{EXPORT}/meta.json"))
C, VN = META["collection"], META["vector_name"]
STATIC = {"/xyz.bin": "application/octet-stream", "/cluster.bin": "application/octet-stream",
          "/ids.json": "application/json", "/points.json": "application/json",
          "/meta.json": "application/json"}
READ_ONLY_POST = {"query": "points/query", "query/batch": "points/query/batch",
                  "query/groups": "points/query/groups", "scroll": "points/scroll",
                  "count": "points/count", "facet": "facet",
                  "matrix/pairs": "points/search/matrix/pairs",
                  "matrix/offsets": "points/search/matrix/offsets"}
ENDPOINTS = {
    "GET /": "this index",
    "GET /meta": "dataset summary + Qdrant collection info",
    "GET /xyz.bin": "all positions: float32 LE x,y,z per point (order = /ids.json)",
    "GET /cluster.bin": "uint16 LE cluster id per point",
    "GET /ids.json | /points.json | /meta.json": "bulk files",
    "GET /points?offset=&limit=100&vector=0": "page through points with full payload (vector=1 adds raw vectors)",
    "GET /points/{id}?vector=1": "one point, full payload + raw vector",
    "GET /neighbors/{id}?k=10": "nearest neighbours with scores and xyz",
    "GET /graph?sample=500&k=5": "kNN edge list (Qdrant distance matrix pairs)",
    "GET /facet/{field}?limit=50": "value counts for a payload field (content_type, cluster, title)",
    "POST /q/{op}": "raw read-only Qdrant ops: " + ", ".join(READ_ONLY_POST),
}


def qdrant(method, path, body=None):
    data = json.dumps(body).encode() if body is not None else None
    for attempt in range(40):
        try:
            req = urllib.request.Request(Q + path, data=data, method=method,
                                         headers={"Content-Type": "application/json"})
            with urllib.request.urlopen(req, timeout=60) as r:
                return r.status, r.read()
        except urllib.error.HTTPError as e:
            return e.code, e.read()
        except (urllib.error.URLError, ConnectionError):
            time.sleep(0.5)  # Qdrant still starting
    return 503, b'{"error":"qdrant unavailable"}'


def pid(s):
    return int(s) if s.isdigit() else s


def wv(flag):
    return ([VN] if VN else True) if flag else False


class H(BaseHTTPRequestHandler):
    protocol_version = "HTTP/1.1"

    def send(self, code, body, ctype="application/json"):
        if not isinstance(body, (bytes, bytearray)):
            body = json.dumps(body, separators=(",", ":")).encode()
        self.send_response(code)
        self.send_header("Content-Type", ctype)
        self.send_header("Content-Length", str(len(body)))
        self.send_header("Access-Control-Allow-Origin", "*")
        self.send_header("Access-Control-Allow-Headers", "Content-Type")
        if ctype == "application/octet-stream" or self.path.endswith(".json"):
            self.send_header("Cache-Control", "public, max-age=3600")
        self.end_headers()
        self.wfile.write(body)

    def do_OPTIONS(self):
        self.send(204, b"")

    def do_GET(self):
        u = urlparse(self.path)
        p, a = u.path.rstrip("/") or "/", {k: v[0] for k, v in parse_qs(u.query).items()}
        flag = lambda k, d="0": a.get(k, d) in ("1", "true", "yes")
        try:
            if p == "/":
                return self.send(200, {"service": "qdrant-viz", "collection": C, "endpoints": ENDPOINTS})
            if p in STATIC:
                return self.send(200, open(EXPORT + p, "rb").read(), STATIC[p])
            if p == "/meta":
                _, info = qdrant("GET", f"/collections/{C}")
                return self.send(200, {**META, "qdrant": json.loads(info).get("result")})
            if p == "/points":
                body = {"limit": min(int(a.get("limit", 100)), 1000), "with_payload": True,
                        "with_vector": wv(flag("vector"))}
                if "offset" in a:
                    body["offset"] = pid(a["offset"])
                return self.send(*qdrant("POST", f"/collections/{C}/points/scroll", body))
            if p.startswith("/points/"):
                body = {"ids": [pid(p.split("/", 2)[2])], "with_payload": True,
                        "with_vector": wv(flag("vector", "1"))}
                return self.send(*qdrant("POST", f"/collections/{C}/points", body))
            if p.startswith("/neighbors/"):
                body = {"query": pid(p.split("/", 2)[2]), "limit": min(int(a.get("k", 10)), 200),
                        "with_payload": ["x", "y", "z", "cluster", "title", "section", "url"]}
                if VN:
                    body["using"] = VN
                return self.send(*qdrant("POST", f"/collections/{C}/points/query", body))
            if p == "/graph":
                body = {"sample": min(int(a.get("sample", 500)), META["count"]),
                        "limit": min(int(a.get("k", 5)), 50)}
                if VN:
                    body["using"] = VN
                return self.send(*qdrant("POST", f"/collections/{C}/points/search/matrix/pairs", body))
            if p.startswith("/facet/"):
                body = {"key": p.split("/", 2)[2], "limit": int(a.get("limit", 50)), "exact": True}
                return self.send(*qdrant("POST", f"/collections/{C}/facet", body))
            return self.send(404, {"error": "not found", "endpoints": ENDPOINTS})
        except (ValueError, KeyError) as e:
            return self.send(400, {"error": str(e)})

    def do_POST(self):
        p = urlparse(self.path).path.rstrip("/")
        op = p[3:] if p.startswith("/q/") else None
        if op not in READ_ONLY_POST:
            return self.send(404, {"error": "unknown op", "ops": list(READ_ONLY_POST)})
        n = int(self.headers.get("Content-Length") or 0)
        try:
            body = json.loads(self.rfile.read(n) or b"{}")
        except ValueError:
            return self.send(400, {"error": "invalid json"})
        return self.send(*qdrant("POST", f"/collections/{C}/{READ_ONLY_POST[op]}", body))

    def log_message(self, *a):
        pass


if __name__ == "__main__":
    ThreadingHTTPServer(("0.0.0.0", int(os.environ.get("PORT", 8080))), H).serve_forever()
