using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Assets.Scripts.Util;
using CableLabels.Contracts;
using UnityEngine;

namespace CableLabels
{
    /// <summary>
    /// Caches custom label meshes per cable prefab, and refits that prefab's labels when a
    /// mesh's change token is cancelled.
    /// </summary>
    /// <remarks>
    /// Everything here runs on the main thread. A token may be cancelled from any thread (SBR
    /// Electrical's solvers run on their own), so its callback only queues the invalidation on
    /// the game's <c>UnityMainThreadDispatcher</c>.
    /// </remarks>
    internal static class CableLabelMeshes
    {
        /// <summary>One cable prefab's answer from <see cref="ICableLabelMount.TryCreateLabelMesh"/>.</summary>
        internal sealed class Entry
        {
            public int PrefabHash;
            public bool HasMesh;
            public Mesh Mesh;
            public Vector3 Offset;
            public Quaternion Rotation;
            /// <summary>The way up of the mesh's text, in the mesh's frame; zero if it has none.</summary>
            public Vector3 TextUp;
            public CancellationTokenRegistration Registration;
        }

        private static readonly Dictionary<int, Entry> Entries = new Dictionary<int, Entry>();
        private static readonly Dictionary<int, HashSet<CableLabel>> Labels =
            new Dictionary<int, HashSet<CableLabel>>();

        /// <summary>The prefab's entry, asking <paramref name="mount"/> the first time.</summary>
        public static Entry Get(int prefabHash, ICableLabelMount mount)
        {
            if (Entries.TryGetValue(prefabHash, out var entry))
                return entry;
            entry = new Entry { PrefabHash = prefabHash };
            entry.HasMesh = mount.TryCreateLabelMesh(out entry.Mesh, out entry.Offset,
                out entry.Rotation, out var changed) && entry.Mesh != null;
            if (entry.HasMesh)
                entry.TextUp = TextUpOf(entry.Mesh);
            Entries[prefabHash] = entry;
            // A token already cancelled calls back at once, which queues an invalidation as usual.
            if (changed.CanBeCanceled)
                entry.Registration = changed.Register(() => QueueInvalidate(entry));
            return entry;
        }

        /// <summary>
        /// The way up of a mesh's text, from its UVs: each textured triangle's direction of
        /// increasing v (the contract's "v up"), summed. Zero for an unreadable mesh or one whose
        /// faces disagree.
        /// </summary>
        internal static Vector3 TextUpOf(Mesh mesh)
        {
            if (mesh == null || !mesh.isReadable)
                return Vector3.zero;
            var vertices = mesh.vertices;
            var uvs = mesh.uv;
            var triangles = mesh.triangles;
            if (uvs.Length != vertices.Length)
                return Vector3.zero;
            var up = Vector3.zero;
            for (var i = 0; i + 2 < triangles.Length; i += 3)
            {
                int a = triangles[i], b = triangles[i + 1], c = triangles[i + 2];
                var e1 = vertices[b] - vertices[a];
                var e2 = vertices[c] - vertices[a];
                var d1 = uvs[b] - uvs[a];
                var d2 = uvs[c] - uvs[a];
                var det = d1.x * d2.y - d2.x * d1.y;
                // A face in one corner of the texture (no text) has no UV area.
                if (Mathf.Abs(det) < 1e-6f)
                    continue;
                up += ((e2 * d1.x - e1 * d2.x) / det).normalized;
            }
            return up.sqrMagnitude < 1e-6f ? Vector3.zero : up.normalized;
        }

        /// <summary>
        /// Records which cable prefab a label is fitted to, so an invalidation finds it;
        /// <paramref name="prefabHash"/> 0 removes it.
        /// </summary>
        public static void Track(CableLabel label, int previousHash, int prefabHash)
        {
            if (previousHash == prefabHash)
                return;
            if (previousHash != 0 && Labels.TryGetValue(previousHash, out var old))
                old.Remove(label);
            if (prefabHash == 0)
                return;
            if (!Labels.TryGetValue(prefabHash, out var set))
                Labels[prefabHash] = set = new HashSet<CableLabel>();
            set.Add(label);
        }

        private static void QueueInvalidate(Entry entry)
        {
            if (UnityMainThreadDispatcher.Exists())
                UnityMainThreadDispatcher.Instance().Enqueue(() => Invalidate(entry));
        }

        /// <summary>Drops <paramref name="entry"/> and refits its prefab's labels.</summary>
        private static void Invalidate(Entry entry)
        {
            // A newer entry may have replaced this one already.
            if (!Entries.TryGetValue(entry.PrefabHash, out var current) || current != entry)
                return;
            Entries.Remove(entry.PrefabHash);
            entry.Registration.Dispose();
            if (!Labels.TryGetValue(entry.PrefabHash, out var labels))
                return;
            foreach (var label in labels.ToList())
            {
                if (label != null)
                    label.Refit();
            }
        }
    }
}
