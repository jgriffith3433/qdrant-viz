# Master prompt: consume the qdrant-viz service from a Unity project

Copy everything below the line into the coding agent working on the Unity project.

---

You are working in a Unity project that has to visualise a vector database in 3D. All the data comes from a deployed HTTP service called **qdrant-viz**. Read this whole brief before you write code. Everything you need is here. Do not guess the response shapes; they are exact.

## 1. The service

- **Base URL:** `https://qdrant-viz-388576319982.us-central1.run.app` (no trailing slash). Put it in one serialized field so it can be changed.
- **Source and reference client:** https://github.com/jgriffith3433/qdrant-viz. A working reference implementation is in `unity/QdrantViz/` (`QdrantVizClient.cs`, `QdrantVizPointCloud.cs`). You may copy those files into `Assets/` and build on them, or write your own client against the API below.
- **Access:** read-only and public, no auth. It sends CORS `Access-Control-Allow-Origin: *`, so WebGL builds work.
- **Runtime:** Google Cloud Run, scales to zero, max 1 instance.
  - **Cold start:** the first request after idle takes about 2 s; later ones about 0.1 s. Show a loading state and use a 30 s timeout.
  - **Limits:** don't hammer the service. Load the bulk files once and cache them. Never request per-point data inside `Update()`.
- **Hosting:** Qdrant 1.20.3 runs inside the container, behind a read-only proxy. Write operations don't exist.

## 2. The dataset

- **Collection:** `qdrant-docs`. 3,593 points, one per chunk of the Qdrant documentation, courses and articles.
- **Vectors:** named vector `dense`, 384 dimensions, cosine distance, model `multilingual-e5-small`.
- **Point ids:** UUID strings, for example `001a4081-b706-5bd4-a2fa-0a66f75d2cc3`.
- **3D positions:** precomputed with UMAP (cosine, n_neighbors=15, min_dist=0.1) and normalised to the range [-1, 1] on each axis, centred at 0. Similar documents sit close together. Multiply by a world scale (for example 10) in Unity.
- **Clusters:** 12 k-means clusters (0..11) for colour.
- **Payload on every point:**

  | Field | Type | Notes |
  |---|---|---|
  | `title` | string | Page title |
  | `section` | string | Heading path inside the page, e.g. `"Build Steps > Step 3: Parse and Chunk Documents"` |
  | `url` | string | Path on qdrant.tech, e.g. `/course/essentials/day-6/final-project/`. Prefix `https://qdrant.tech` to open it. |
  | `content_type` | string | `"documentation"` (2452), `"course"` (636) or `"article"` (505) |
  | `text` | string | The chunk text, a few hundred to a few thousand characters. Only on per-point endpoints. |
  | `has_code` | string | `"True"` or `"False"` (a string, not a bool) |
  | `x`, `y`, `z` | float | Same values as `xyz.bin` |
  | `cluster` | int | 0..11 |

## 3. Bulk loading (do this once at startup)

Point **index `i`** is the position in `/ids.json`. Every bulk file uses the same order.

| GET | Format |
|---|---|
| `/meta.json` | `{"collection":"qdrant-docs","vector_name":"dense","dim":384,"distance":"Cosine","count":3593,"qdrant_version":"1.20.3","projection":"umap(...)","clusters":12,"payload_fields":[...],"files":{...}}` |
| `/ids.json` | JSON array of 3593 strings. `JsonUtility` can't parse a top-level array: wrap it as `{"items": <text>}`. |
| `/xyz.bin` | 43,116 bytes = 3593 × 3 × `float32`, little-endian. Point `i` is at byte offset `12*i`: x, y, z. Decode with `Buffer.BlockCopy` into `float[]`. Validate `length == count*12`. |
| `/cluster.bin` | 7,186 bytes = 3593 × `uint16`, little-endian. Validate `length == count*2`. |
| `/points.json` | Optional, about 1 MB: `[{"id","x","y","z","cluster","title","section","url","content_type","has_code"}, ...]` in the same order. Use it if you want labels and filters without extra calls. |

Unity runs little-endian on every supported platform, so `Buffer.BlockCopy` works directly.

## 4. Per-point and query endpoints

All of these return JSON in Qdrant's envelope: `{"result": ..., "status": "ok", "time": 0.001}`.

**`GET /points/{id}?vector=1`** returns the full detail for one point:
```json
{"result":[{"id":"…","payload":{"title":"…","section":"…","url":"…","content_type":"course","text":"…","has_code":"False","x":0.01,"y":-0.16,"z":-0.14,"cluster":3},"vector":{"dense":[384 floats]}}]}
```
`vector=0` omits the vector.

**`GET /neighbors/{id}?k=10`** returns the nearest neighbours by cosine similarity (k is at most 200):
```json
{"result":{"points":[{"id":"…","version":749,"score":0.9157,"payload":{"x":…,"y":…,"z":…,"cluster":…,"title":"…","section":"…","url":"…"}}]}}
```
Qdrant leaves the query point itself out of the results. Scores are cosine similarity, higher means closer, roughly 0.75 to 1.0 here.

**`GET /graph?sample=500&k=5`** returns kNN edges among a random sample of points (sample is at most 3593, k at most 50):
```json
{"result":{"pairs":[{"a":"<id>","b":"<id>","score":0.926}, ...]}}
```
The sample is random on every call, so cache it if you need it to stay stable. Map ids to indices with a `Dictionary<string,int>` built from `ids.json`.

**`GET /points?limit=100&offset=<id>&vector=0|1`** pages through all points with full payload:
```json
{"result":{"points":[...],"next_page_offset":"<id or null>"}}
```

**`GET /facet/{field}?limit=50`** returns value counts. `field` is `content_type`, `cluster` or `title`:
```json
{"result":{"hits":[{"value":"documentation","count":2452}, ...]}}
```

**`POST /q/{op}`** passes a raw read-only Qdrant request body through to the collection. `op` is one of `query`, `query/batch`, `query/groups`, `scroll`, `count`, `facet`, `matrix/pairs`, `matrix/offsets`. Send `Content-Type: application/json` and follow the Qdrant REST API. For vector queries you **must** include `"using": "dense"`. Example (filtered similarity search from a point id):
```json
POST /q/query
{"query":"001a4081-b706-5bd4-a2fa-0a66f75d2cc3","using":"dense","limit":20,
 "filter":{"must":[{"key":"content_type","match":{"value":"article"}}]},
 "with_payload":["title","x","y","z","cluster"]}
```
Anything else returns 404 `{"error":"unknown op"}`.

**`GET /meta`** returns `meta.json` plus Qdrant's live collection info under `"qdrant"`. **`GET /`** lists all endpoints.

**Errors:** 400 for a malformed parameter, 404 for an unknown route or a missing point (Qdrant's own error JSON passes through), 503 if Qdrant hasn't started yet (retry after 1 s).

## 5. What to build

1. **Data layer.** A `MonoBehaviour` or plain class that loads `meta.json`, `ids.json`, `xyz.bin` and `cluster.bin` with `UnityWebRequest`, in parallel or in sequence. It validates the sizes and exposes:
   - `string[] Ids`, `Vector3[] Positions`, `ushort[] Clusters`, and a `Dictionary<string,int> IndexById`
   - a `Loaded` event
   - async or coroutine calls for point detail, neighbours, graph and query

   Use `JsonUtility` with `[Serializable]` classes that match the JSON above, or Newtonsoft if the project already has it.
2. **Rendering.** Draw 3,593 points efficiently: `Graphics.RenderMeshInstanced` (batches of at most 1023), a single mesh with `MeshTopology.Points` and a point shader, or a VFX Graph / GPU buffer. Don't create 3,593 GameObjects. Colour by cluster with 12 distinct hues, or by `content_type`.
3. **Interaction.** Hover or click picking with a ray-to-nearest-point test over the positions (3.6K points makes brute force fine). On select:
   - call `/points/{id}?vector=0` and show title, section, `content_type` and the text in a UI panel, plus a button that opens `https://qdrant.tech` + `url`
   - call `/neighbors/{id}?k=10` and draw lines to the neighbours, with line opacity driven by score
4. **Optional extras.**
   - A toggle to show the `/graph` edge network.
   - A filter by `content_type` using `points.json`.
   - "Fly to point" camera moves.

## 6. Acceptance checks

- On Play, the console logs 3593 points and 12 clusters, and the cloud is visible and centred.
- The first point's position matches `(0.0155, -0.1671, -0.1491)` × world scale. Its id is `ids[0]` from `/ids.json`.
- Clicking any point shows its title. Its first neighbour has a score of about 0.8 to 0.95.
- Turning off the network adapter gives a clear error message, not an exception.
- No per-frame allocations while idle other than the instanced render call.
