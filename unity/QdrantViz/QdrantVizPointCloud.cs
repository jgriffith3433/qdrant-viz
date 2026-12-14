// Draws every point from a QdrantVizClient as an instanced mesh, one colour per cluster.
// Needs a material with "Enable GPU Instancing" ticked (URP Lit/Unlit or Standard all work).
// Click a point to log its title and draw lines to its nearest neighbours.
using System.Collections.Generic;
using UnityEngine;

namespace QdrantViz
{
    [RequireComponent(typeof(QdrantVizClient))]
    public class QdrantVizPointCloud : MonoBehaviour
    {
        public Mesh pointMesh;               // e.g. the built-in Sphere
        public Material pointMaterial;       // GPU instancing enabled
        public float pointSize = 0.08f;
        public int neighborCount = 8;
        public Color edgeColor = new Color(1f, 1f, 1f, 0.6f);

        QdrantVizClient client;
        readonly List<Matrix4x4[]> batches = new List<Matrix4x4[]>();
        readonly List<Material> batchMaterials = new List<Material>();
        LineRenderer edges;
        const int MaxPerCall = 1023;

        void Awake()
        {
            client = GetComponent<QdrantVizClient>();
            client.Loaded += Build;
            edges = new GameObject("NeighborEdges").AddComponent<LineRenderer>();
            edges.transform.SetParent(transform, false);
            edges.useWorldSpace = true;
            edges.widthMultiplier = pointSize * 0.25f;
            edges.material = new Material(Shader.Find("Sprites/Default"));
            edges.startColor = edges.endColor = edgeColor;
            edges.positionCount = 0;
        }

        void Build(QdrantVizClient c)
        {
            batches.Clear();
            batchMaterials.Clear();
            int k = Mathf.Max(1, c.Info != null ? c.Info.clusters : 1);
            var perCluster = new List<Matrix4x4>[k];
            for (int i = 0; i < k; i++) perCluster[i] = new List<Matrix4x4>();
            var scale = Vector3.one * pointSize;
            for (int i = 0; i < c.Positions.Length; i++)
                perCluster[Mathf.Min(c.Clusters[i], k - 1)].Add(Matrix4x4.TRS(c.Positions[i], Quaternion.identity, scale));

            for (int cl = 0; cl < k; cl++)
            {
                var mat = new Material(pointMaterial) { enableInstancing = true };
                var col = Color.HSVToRGB(cl / (float)k, 0.65f, 0.95f);
                if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", col);
                if (mat.HasProperty("_Color")) mat.SetColor("_Color", col);
                var list = perCluster[cl];
                for (int s = 0; s < list.Count; s += MaxPerCall)
                {
                    batches.Add(list.GetRange(s, Mathf.Min(MaxPerCall, list.Count - s)).ToArray());
                    batchMaterials.Add(mat);
                }
            }
            Debug.Log($"qdrant-viz: {c.Positions.Length} points, {k} clusters ({c.Info?.projection})");
        }

        void Update()
        {
            if (!client.IsLoaded || pointMesh == null) return;
            var rp = new RenderParams();
            var parent = transform.localToWorldMatrix;
            for (int b = 0; b < batches.Count; b++)
            {
                rp.material = batchMaterials[b];
                // Positions are local to this object so you can move/scale/rotate the whole cloud.
                var m = batches[b];
                var world = new Matrix4x4[m.Length];
                for (int i = 0; i < m.Length; i++) world[i] = parent * m[i];
                Graphics.RenderMeshInstanced(rp, pointMesh, 0, world);
            }

            if (Input.GetMouseButtonDown(0) && Camera.main)
            {
                int i = client.Pick(Camera.main.ScreenPointToRay(Input.mousePosition), pointSize * 3f, transform);
                if (i >= 0) ShowNeighbors(i);
            }
        }

        void ShowNeighbors(int index)
        {
            string id = client.Ids[index];
            StartCoroutine(client.GetPoint(id, p =>
                Debug.Log($"[{index}] {p?.payload?.title} > {p?.payload?.section}\n{p?.payload?.url}")));
            StartCoroutine(client.GetNeighbors(id, neighborCount, pts =>
            {
                var origin = transform.TransformPoint(client.Positions[index]);
                var line = new List<Vector3>();
                foreach (var n in pts)
                {
                    int j = client.IndexOf(n.id);
                    if (j < 0 || j == index) continue;
                    line.Add(origin);
                    line.Add(transform.TransformPoint(client.Positions[j]));
                }
                edges.positionCount = line.Count;   // drawn as a star: centre -> neighbour -> centre ...
                edges.SetPositions(line.ToArray());
            }));
        }
    }
}
