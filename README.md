# qdrant-viz

A tiny, read-only vector database service for 3D visualisation. It runs on Google Cloud Run, scales to zero and costs nothing when idle.

- **Live URL:** https://qdrant-viz-388576319982.us-central1.run.app
- **Data:** Qdrant's documentation dataset: 3,593 chunks embedded with `multilingual-e5-small` (384-dim, cosine).
- **3D layout:** UMAP (cosine, n_neighbors=15, min_dist=0.1) to x/y/z in the range -1..1, plus k-means into 12 clusters for colour.
- **Inside the container:** Qdrant 1.20.3 (bound to localhost) and a small Python standard-library proxy that only exposes read operations.

## API

All responses send `Access-Control-Allow-Origin: *`. The bulk files are cached for one hour.

| Method & path | Returns |
|---|---|
| `GET /` | Endpoint index |
| `GET /meta` | Dataset summary plus Qdrant collection info |
| `GET /meta.json` | Dataset summary only (static) |
| `GET /ids.json` | JSON array of point ids (UUID strings). This order defines point index `i` in every bulk file. |
| `GET /xyz.bin` | `float32` little-endian, `count*3` values: x,y,z for point `i` at bytes `[12i, 12i+12)`. Range -1..1. |
| `GET /cluster.bin` | `uint16` little-endian, `count` values: cluster 0..11 for point `i` |
| `GET /points.json` | `[{id,x,y,z,cluster,title,section,url,content_type,has_code}]`, about 1 MB |
| `GET /points?limit=100&offset=<id>&vector=0\|1` | Qdrant scroll page with full payload: `{result:{points:[...], next_page_offset}}` |
| `GET /points/{id}?vector=1` | `{result:[{id, payload:{...,text}, vector:{dense:[384 floats]}}]}` |
| `GET /neighbors/{id}?k=10` | `{result:{points:[{id, score, payload:{x,y,z,cluster,title,section,url}}]}}`. The query point itself is left out. k is at most 200. |
| `GET /graph?sample=500&k=5` | `{result:{pairs:[{a,b,score}]}}`: kNN edges among a random sample. k is at most 50. |
| `GET /facet/{field}?limit=50` | `{result:{hits:[{value,count}]}}` for `content_type`, `cluster` or `title` |
| `POST /q/{op}` | Raw read-only Qdrant body passthrough. `op` is one of `query`, `query/batch`, `query/groups`, `scroll`, `count`, `facet`, `matrix/pairs`, `matrix/offsets`. Use `"using":"dense"` for vector queries. |

Payload fields: `title`, `section`, `url` (a path on qdrant.tech), `content_type` (`documentation` / `course` / `article`), `text` (the chunk), `has_code` (string `"True"`/`"False"`), `x`, `y`, `z`, `cluster`.

Example: search with your own 384-dim vector, filtered to articles:

```bash
curl -X POST $URL/q/query -H 'Content-Type: application/json' -d '{
  "query": [0.01, ...384 floats...], "using": "dense", "limit": 10,
  "filter": {"must": [{"key": "content_type", "match": {"value": "article"}}]},
  "with_payload": ["title", "x", "y", "z", "cluster"]}'
```

## Unity

Copy `unity/QdrantViz/` into `Assets/`. Then:

1. Add `QdrantVizClient` to a GameObject. Its URL defaults to the live service.
2. Add `QdrantVizPointCloud`. Set its mesh to Sphere and give it a material with **Enable GPU Instancing** turned on.
3. Press Play. You get 3,593 points coloured by cluster. Click a point to log its title and draw lines to its neighbours.

The client exposes `Ids`, `Positions`, `Clusters`, `Info`, `GetPoint`, `GetNeighbors`, `GetGraph` and `Pick`.

## Rebuild and deploy (Cloud Shell)

```bash
./build-data.sh   # restores the snapshot into storage/, runs prep.py into export/
./deploy.sh       # Cloud Build -> Artifact Registry -> Cloud Run (min 0, max 1 instance)
```

To use another Qdrant snapshot, set `SNAPSHOT` and `COLLECTION`. The service reads the collection name and vector name from `export/meta.json`. The Unity `Payload` class lists this dataset's fields, so adjust it for a new dataset.

## Cost notes

- Cloud Run: request-based billing, scales to zero, capped at 1 instance, 1 vCPU / 1 GiB.
- The image is about 104 MB, under Artifact Registry's 0.5 GB free tier.
- Cloud Build: about a 1-minute build per deploy.
