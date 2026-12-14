// Unity client for the qdrant-viz service. Drop this folder into Assets/.
// Loads every point's 3D position + cluster in two small binary files, then lets you
// ask for a point's full text/vector, its nearest neighbours, or a kNN edge list.
using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Networking;

namespace QdrantViz
{
    public class QdrantVizClient : MonoBehaviour
    {
        [Tooltip("Cloud Run URL of the service, no trailing slash")]
        public string baseUrl = "https://qdrant-viz-388576319982.us-central1.run.app";
        [Tooltip("Load all positions on Start")]
        public bool loadOnStart = true;
        [Tooltip("Positions come back in -1..1; this scales them into world units")]
        public float worldScale = 10f;

        // Filled by LoadAll(). Index i in every array is the same point.
        public string[] Ids { get; private set; } = Array.Empty<string>();
        public Vector3[] Positions { get; private set; } = Array.Empty<Vector3>();
        public ushort[] Clusters { get; private set; } = Array.Empty<ushort>();
        public Meta Info { get; private set; }
        public bool IsLoaded { get; private set; }

        public event Action<QdrantVizClient> Loaded;

        readonly Dictionary<string, int> indexById = new Dictionary<string, int>();

        void Start()
        {
            if (loadOnStart) StartCoroutine(LoadAll());
        }

        public int IndexOf(string id) => indexById.TryGetValue(id, out var i) ? i : -1;

        public IEnumerator LoadAll(Action<string> onError = null)
        {
            string metaJson = null, idsJson = null;
            byte[] xyz = null, clusters = null;
            yield return GetText("/meta.json", t => metaJson = t, onError);
            yield return GetText("/ids.json", t => idsJson = t, onError);
            yield return GetBytes("/xyz.bin", b => xyz = b, onError);
            yield return GetBytes("/cluster.bin", b => clusters = b, onError);
            if (metaJson == null || idsJson == null || xyz == null || clusters == null) yield break;

            Info = JsonUtility.FromJson<Meta>(metaJson);
            Ids = JsonUtility.FromJson<StringList>("{\"items\":" + idsJson + "}").items;
            int n = Ids.Length;
            if (xyz.Length != n * 12 || clusters.Length != n * 2)
            {
                onError?.Invoke($"size mismatch: {n} ids, {xyz.Length} xyz bytes, {clusters.Length} cluster bytes");
                yield break;
            }

            // Both files are little-endian, like every platform Unity ships on.
            var floats = new float[n * 3];
            Buffer.BlockCopy(xyz, 0, floats, 0, xyz.Length);
            var pos = new Vector3[n];
            for (int i = 0; i < n; i++)
                pos[i] = new Vector3(floats[3 * i], floats[3 * i + 1], floats[3 * i + 2]) * worldScale;
            var cl = new ushort[n];
            Buffer.BlockCopy(clusters, 0, cl, 0, clusters.Length);

            Positions = pos;
            Clusters = cl;
            indexById.Clear();
            for (int i = 0; i < n; i++) indexById[Ids[i]] = i;
            IsLoaded = true;
            Loaded?.Invoke(this);
        }

        /// <summary>Full payload (title, section, url, text, ...) and the raw 384-d vector.</summary>
        public IEnumerator GetPoint(string id, Action<PointDetail> done, Action<string> onError = null)
        {
            string json = null;
            yield return GetText("/points/" + UnityWebRequest.EscapeURL(id) + "?vector=1", t => json = t, onError);
            if (json == null) yield break;
            var r = JsonUtility.FromJson<PointDetailResponse>(json);
            done(r.result != null && r.result.Length > 0 ? r.result[0] : null);
        }

        /// <summary>Nearest neighbours by vector similarity (score: higher = closer).</summary>
        public IEnumerator GetNeighbors(string id, int k, Action<ScoredPoint[]> done, Action<string> onError = null)
        {
            string json = null;
            yield return GetText($"/neighbors/{UnityWebRequest.EscapeURL(id)}?k={k}", t => json = t, onError);
            if (json == null) yield break;
            done(JsonUtility.FromJson<NeighborsResponse>(json).result.points);
        }

        /// <summary>kNN edges among a random sample of points (Qdrant distance matrix).</summary>
        public IEnumerator GetGraph(int sample, int k, Action<Edge[]> done, Action<string> onError = null)
        {
            string json = null;
            yield return GetText($"/graph?sample={sample}&k={k}", t => json = t, onError);
            if (json == null) yield break;
            done(JsonUtility.FromJson<GraphResponse>(json).result.pairs);
        }

        /// <summary>Index of the point closest to a ray (e.g. Camera.main.ScreenPointToRay), or -1.</summary>
        public int Pick(Ray ray, float maxDistance, Transform space = null)
        {
            int best = -1;
            float bestD = maxDistance * maxDistance;
            for (int i = 0; i < Positions.Length; i++)
            {
                var p = space ? space.TransformPoint(Positions[i]) : Positions[i];
                var v = p - ray.origin;
                float t = Vector3.Dot(v, ray.direction);
                if (t < 0) continue;
                float d = (v - ray.direction * t).sqrMagnitude;
                if (d < bestD) { bestD = d; best = i; }
            }
            return best;
        }

        IEnumerator GetText(string path, Action<string> ok, Action<string> onError)
        {
            using (var req = UnityWebRequest.Get(baseUrl + path))
            {
                yield return req.SendWebRequest();
                if (req.result == UnityWebRequest.Result.Success) ok(req.downloadHandler.text);
                else Fail(path, req, onError);
            }
        }

        IEnumerator GetBytes(string path, Action<byte[]> ok, Action<string> onError)
        {
            using (var req = UnityWebRequest.Get(baseUrl + path))
            {
                yield return req.SendWebRequest();
                if (req.result == UnityWebRequest.Result.Success) ok(req.downloadHandler.data);
                else Fail(path, req, onError);
            }
        }

        static void Fail(string path, UnityWebRequest req, Action<string> onError)
        {
            var msg = $"qdrant-viz {path}: {req.responseCode} {req.error}";
            if (onError != null) onError(msg); else Debug.LogError(msg);
        }

        // ---- JSON shapes (JsonUtility needs concrete classes) ----
        [Serializable] class StringList { public string[] items; }

        [Serializable]
        public class Meta
        {
            public string collection, vector_name, distance, qdrant_version, projection;
            public int dim, count, clusters;
            public string[] payload_fields;
        }

        [Serializable]
        public class Payload
        {
            public string title, section, url, content_type, text, has_code;
            public float x, y, z;
            public int cluster;
        }

        [Serializable] public class NamedVector { public float[] dense; }

        [Serializable]
        public class PointDetail { public string id; public Payload payload; public NamedVector vector; }
        [Serializable] class PointDetailResponse { public PointDetail[] result; }

        [Serializable]
        public class ScoredPoint { public string id; public float score; public Payload payload; }
        [Serializable] class NeighborsResult { public ScoredPoint[] points; }
        [Serializable] class NeighborsResponse { public NeighborsResult result; }

        [Serializable] public class Edge { public string a, b; public float score; }
        [Serializable] class GraphResult { public Edge[] pairs; }
        [Serializable] class GraphResponse { public GraphResult result; }
    }
}
