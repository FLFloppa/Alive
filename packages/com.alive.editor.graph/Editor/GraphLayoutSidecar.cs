#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Alive.Unity;
using UnityEditor;
using UnityEngine;

namespace Alive.Editor.Graph
{
    /// <summary>
    /// Editor-only sidecar layout metadata stored strictly alongside AliveBlueprintAsset as ".alivegraph.json".
    /// Keeps Alive.Core and runtime builds 100% free of editor pixel coordinates, comments, groups, or UI state.
    /// </summary>
    [Serializable]
    public sealed class GraphLayoutMetadata
    {
        public int version = 2;
        public Vector2 pan = new Vector2(40f, 40f);
        public float zoom = 1.0f;
        public bool snapToGrid = true;
        public bool showMinimap = true;
        public List<NodeLayoutEntry> nodes = new List<NodeLayoutEntry>();
        public List<ScopeCameraEntry> cameras = new List<ScopeCameraEntry>();
        public List<GraphGroupEntry> groups = new List<GraphGroupEntry>();

        public bool HasCamera(string scopeKey)
        {
            string key = string.IsNullOrEmpty(scopeKey) ? "root" : scopeKey;
            for (int i = 0; i < cameras.Count; i++)
            {
                if (string.Equals(cameras[i].scopeKey, key, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        public ScopeCameraEntry GetOrCreateCamera(string scopeKey)
        {
            string key = string.IsNullOrEmpty(scopeKey) ? "root" : scopeKey;
            for (int i = 0; i < cameras.Count; i++)
            {
                if (string.Equals(cameras[i].scopeKey, key, StringComparison.Ordinal))
                {
                    if (cameras[i].zoom < 0.25f) cameras[i].zoom = 1.0f;
                    return cameras[i];
                }
            }

            var created = new ScopeCameraEntry
            {
                scopeKey = key,
                pan = string.Equals(key, "root", StringComparison.Ordinal) ? pan : new Vector2(40f, 40f),
                zoom = string.Equals(key, "root", StringComparison.Ordinal) ? Mathf.Clamp(zoom, 0.35f, 2.0f) : 1.0f
            };
            cameras.Add(created);
            return created;
        }

        public Vector2 GetPan(string scopeKey) => GetOrCreateCamera(scopeKey).pan;

        public void SetPan(string scopeKey, Vector2 value)
        {
            var cam = GetOrCreateCamera(scopeKey);
            cam.pan = value;
            if (string.Equals(cam.scopeKey, "root", StringComparison.Ordinal)) pan = value;
        }

        public float GetZoom(string scopeKey) => Mathf.Clamp(GetOrCreateCamera(scopeKey).zoom, 0.35f, 2.0f);

        public void SetZoom(string scopeKey, float value)
        {
            float clamped = Mathf.Clamp(value, 0.35f, 2.0f);
            var cam = GetOrCreateCamera(scopeKey);
            cam.zoom = clamped;
            if (string.Equals(cam.scopeKey, "root", StringComparison.Ordinal)) zoom = clamped;
        }

        public NodeLayoutEntry? Find(string key)
        {
            for (int i = 0; i < nodes.Count; i++)
            {
                if (string.Equals(nodes[i].nodeKey, key, StringComparison.Ordinal))
                {
                    return nodes[i];
                }
            }

            return null;
        }

        public NodeLayoutEntry GetOrCreate(string key, Vector2 defaultPos)
        {
            var found = Find(key);
            if (found != null) return found;

            var created = new NodeLayoutEntry { nodeKey = key, position = defaultPos, note = string.Empty, collapsed = false };
            nodes.Add(created);
            return created;
        }

        public void SetPosition(string key, Vector2 position)
        {
            var entry = GetOrCreate(key, position);
            entry.position = position;
        }

        public void SetNote(string key, string note)
        {
            var entry = GetOrCreate(key, Vector2.zero);
            entry.note = note ?? string.Empty;
        }

        public bool IsCollapsed(string key) => Find(key)?.collapsed ?? false;

        public void SetCollapsed(string key, bool collapsed)
        {
            var entry = GetOrCreate(key, Vector2.zero);
            entry.collapsed = collapsed;
        }

        public GraphGroupEntry AddGroup(string scopeKey, string title, Rect bounds, string colorHex = "#3E6B9E")
        {
            var g = new GraphGroupEntry
            {
                groupId = Guid.NewGuid().ToString("N").Substring(0, 8),
                scopeKey = string.IsNullOrEmpty(scopeKey) ? "root" : scopeKey,
                title = string.IsNullOrWhiteSpace(title) ? "Group" : title,
                bounds = bounds,
                colorHex = colorHex
            };
            groups.Add(g);
            return g;
        }

        public void RemoveGroup(string groupId)
        {
            for (int i = groups.Count - 1; i >= 0; i--)
            {
                if (string.Equals(groups[i].groupId, groupId, StringComparison.Ordinal))
                {
                    groups.RemoveAt(i);
                }
            }
        }

        public void PruneUnused(HashSet<string> validKeys)
        {
            for (int i = nodes.Count - 1; i >= 0; i--)
            {
                if (!validKeys.Contains(nodes[i].nodeKey))
                {
                    nodes.RemoveAt(i);
                }
            }
        }
    }

    [Serializable]
    public sealed class NodeLayoutEntry
    {
        public string nodeKey = string.Empty;
        public Vector2 position;
        public string note = string.Empty;
        public bool collapsed;
    }

    [Serializable]
    public sealed class GraphGroupEntry
    {
        public string groupId = string.Empty;
        public string scopeKey = "root";
        public string title = "Group";
        public Rect bounds = new Rect(40f, 40f, 340f, 220f);
        public string colorHex = "#3E6B9E";

        public Color ResolveColor()
            => ColorUtility.TryParseHtmlString(colorHex, out var c) ? c : new Color(0.28f, 0.48f, 0.72f);
    }

    [Serializable]
    public sealed class ScopeCameraEntry
    {
        public string scopeKey = "root";
        public Vector2 pan = new Vector2(40f, 40f);
        public float zoom = 1.0f;
    }

    public static class GraphLayoutSidecarStore
    {
        public static string? GetSidecarPath(AliveBlueprintAsset asset)
        {
            if (asset == null) return null;
            string assetPath = AssetDatabase.GetAssetPath(asset);
            if (string.IsNullOrEmpty(assetPath)) return null;
            return assetPath + ".alivegraph.json";
        }

        public static GraphLayoutMetadata Load(AliveBlueprintAsset asset)
        {
            string? path = GetSidecarPath(asset);
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                return new GraphLayoutMetadata();
            }

            try
            {
                string json = File.ReadAllText(path, Encoding.UTF8);
                var loaded = JsonUtility.FromJson<GraphLayoutMetadata>(json);
                return loaded ?? new GraphLayoutMetadata();
            }
            catch
            {
                return new GraphLayoutMetadata();
            }
        }

        public static void Save(AliveBlueprintAsset asset, GraphLayoutMetadata metadata)
        {
            string? path = GetSidecarPath(asset);
            if (string.IsNullOrEmpty(path) || metadata == null) return;

            try
            {
                string json = JsonUtility.ToJson(metadata, prettyPrint: true);
                File.WriteAllText(path, json, new UTF8Encoding(false));
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[Alive.Editor.Graph] Failed to save sidecar layout '{path}': {ex.Message}");
            }
        }
    }
}
