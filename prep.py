"""Build-time prep: reads every vector from the local Qdrant, projects 384-d -> 3-d,
clusters, writes x/y/z/cluster back into each point's payload and exports raw files."""
import json, struct, sys, urllib.request
import numpy as np

Q = "http://localhost:6333"
C = sys.argv[1] if len(sys.argv) > 1 else "qdrant-docs"
OUT = "export"


def call(method, path, body=None):
    data = json.dumps(body).encode() if body is not None else None
    req = urllib.request.Request(Q + path, data=data, method=method,
                                 headers={"Content-Type": "application/json"})
    with urllib.request.urlopen(req, timeout=120) as r:
        return json.load(r)["result"]


info = call("GET", f"/collections/{C}")
vcfg = info["config"]["params"]["vectors"]
vname = next(iter(vcfg)) if "size" not in vcfg else None
dim = vcfg[vname]["size"] if vname else vcfg["size"]
dist = vcfg[vname]["distance"] if vname else vcfg["distance"]

ids, vecs, pays, off = [], [], [], None
while True:
    body = {"limit": 1000, "with_payload": True, "with_vector": [vname] if vname else True}
    if off is not None:
        body["offset"] = off
    r = call("POST", f"/collections/{C}/points/scroll", body)
    for p in r["points"]:
        ids.append(p["id"])
        v = p["vector"][vname] if vname else p["vector"]
        vecs.append(v)
        pays.append(p["payload"])
    off = r.get("next_page_offset")
    if off is None:
        break
X = np.asarray(vecs, dtype=np.float32)
X /= np.linalg.norm(X, axis=1, keepdims=True) + 1e-12
print(f"loaded {len(ids)} x {X.shape[1]}")

try:
    import umap
    Y = umap.UMAP(n_components=3, metric="cosine", n_neighbors=15, min_dist=0.1,
                  random_state=42).fit_transform(X)
    proj = "umap(n_neighbors=15,min_dist=0.1,metric=cosine)"
except Exception as e:
    print("umap unavailable, using PCA:", e)
    Xc = X - X.mean(0)
    _, _, vt = np.linalg.svd(Xc, full_matrices=False)
    Y = Xc @ vt[:3].T
    proj = "pca"
Y = Y - Y.mean(0)
Y = (Y / np.abs(Y).max()).astype(np.float32)  # fits in [-1, 1]

# k-means on the unit vectors (cosine) for colouring
K = 12
rng = np.random.default_rng(42)
cent = X[rng.choice(len(X), K, replace=False)]
for _ in range(50):
    lab = (X @ cent.T).argmax(1)
    new = np.stack([X[lab == k].mean(0) if (lab == k).any() else cent[k] for k in range(K)])
    new /= np.linalg.norm(new, axis=1, keepdims=True) + 1e-12
    if np.allclose(new, cent):
        break
    cent = new
lab = (X @ cent.T).argmax(1)

ops = [{"set_payload": {"payload": {"x": float(a), "y": float(b), "z": float(c), "cluster": int(k)},
                        "points": [pid]}} for pid, (a, b, c), k in zip(ids, Y, lab)]
for i in range(0, len(ops), 500):
    call("POST", f"/collections/{C}/points/batch?wait=true", {"operations": ops[i:i + 500]})
for field, schema in [("content_type", "keyword"), ("cluster", "integer"), ("title", "keyword")]:
    call("PUT", f"/collections/{C}/index?wait=true", {"field_name": field, "field_schema": schema})

import os
os.makedirs(OUT, exist_ok=True)
Y.astype("<f4").tofile(f"{OUT}/xyz.bin")
lab.astype("<u2").tofile(f"{OUT}/cluster.bin")
json.dump(ids, open(f"{OUT}/ids.json", "w"))
keep = ["title", "section", "url", "content_type", "has_code"]
json.dump([{"id": pid, "x": round(float(a), 5), "y": round(float(b), 5), "z": round(float(c), 5),
            "cluster": int(k), **{f: p.get(f) for f in keep}}
           for pid, (a, b, c), k, p in zip(ids, Y, lab, pays)],
          open(f"{OUT}/points.json", "w"), separators=(",", ":"))
fields = sorted({k for p in pays for k in p})
meta = {
    "collection": C, "vector_name": vname, "dim": dim, "distance": dist, "count": len(ids),
    "qdrant_version": json.load(urllib.request.urlopen(Q))["version"],
    "projection": proj, "clusters": K, "payload_fields": fields,
    "files": {
        "xyz.bin": "float32 little-endian, count*3 (x,y,z per point, range -1..1), same order as ids.json",
        "cluster.bin": "uint16 little-endian, count, cluster per point",
        "ids.json": "point ids in file order",
        "points.json": "id, x, y, z, cluster and short payload fields per point",
    },
}
json.dump(meta, open(f"{OUT}/meta.json", "w"), indent=2)
print(json.dumps(meta, indent=2))
