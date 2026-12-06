#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Alive.Core;
using Alive.Serialization.Json;
using UnityEngine;

namespace Alive.Unity.Authoring
{
    /// <summary>
    /// Registers common Unity value types (Vector2, Vector3, Quaternion, Color) into an Alive ITypeCatalog
    /// so JsonSnapshotCodec (or any custom ISnapshotCodec) can persist Unity Knowledge Facts safely.
    /// </summary>
    public sealed class AliveUnityValueTypesModule : IAliveModule
    {
        public string ModuleId => "com.alive.unity.value_types";

        public void Register(IAliveCatalogBuilder builder)
        {
            builder.RegisterType<Vector2>("unity.vector2", "Vector2");
            builder.RegisterType<Vector3>("unity.vector3", "Vector3");
            builder.RegisterType<Quaternion>("unity.quaternion", "Quaternion");
            builder.RegisterType<Color>("unity.color", "Color");
        }
    }

    /// <summary>
    /// Drop-in Unity Save / Load Snapshot Bridge for saving &amp; restoring any single AliveAgentHost
    /// or every active agent in the current scene to portable JSON via Alive.Serialization.Json.
    /// </summary>
    public sealed class AliveWorldSaveBridge : MonoBehaviour
    {
        [SerializeField] private string defaultSaveFileName = "alive_world_snapshot.json";
        [SerializeField] private bool includeTransientFacts = false;

        private static ITypeCatalog? _defaultUnityCatalog;

        public static ITypeCatalog DefaultUnityCatalog => _defaultUnityCatalog ??= new AliveCatalogBuilder()
            .AddModule(new AliveUnityValueTypesModule())
            .Build();

        public static ISnapshotCodec CreateUnityJsonCodec(ITypeCatalog? customCatalog = null)
            => new JsonSnapshotCodec(customCatalog ?? DefaultUnityCatalog);

        public string DefaultSavePath => Path.Combine(Application.persistentDataPath, defaultSaveFileName);

        [Serializable]
        private sealed class SceneSaveEnvelope
        {
            public List<AgentSaveRecord> agents = new List<AgentSaveRecord>();
        }

        [Serializable]
        private sealed class AgentSaveRecord
        {
            public string agentId = string.Empty;
            public string snapshotJson = string.Empty;
        }

        public static string CaptureAgentJson(AliveAgentHost host, bool includeTransient = false, ISnapshotCodec? codec = null)
        {
            if (host == null || host.Runtime == null) return string.Empty;
            var activeCodec = codec ?? CreateUnityJsonCodec();
            var snap = host.Runtime.CaptureSnapshot(includeTransient);
            return Encoding.UTF8.GetString(activeCodec.Serialize(snap));
        }

        public static SnapshotRestoreReport? RestoreAgentJson(
            AliveAgentHost host,
            string json,
            SnapshotMismatchBehavior onMismatch = SnapshotMismatchBehavior.ResetBranch,
            ISnapshotCodec? codec = null)
        {
            if (host == null || host.Runtime == null || string.IsNullOrWhiteSpace(json)) return null;
            var activeCodec = codec ?? CreateUnityJsonCodec();
            var snap = activeCodec.Deserialize(Encoding.UTF8.GetBytes(json));
            return host.Runtime.RestoreSnapshot(snap, onMismatch);
        }

        public string CaptureSceneJson(ISnapshotCodec? codec = null)
        {
            var activeCodec = codec ?? CreateUnityJsonCodec();
            var envelope = new SceneSaveEnvelope();
            var hosts = AliveDebugHub.Hosts;

            for (int i = 0; i < hosts.Count; i++)
            {
                var h = hosts[i];
                if (h == null || h.Runtime == null) continue;
                var snap = h.Runtime.CaptureSnapshot(includeTransientFacts);
                envelope.agents.Add(new AgentSaveRecord
                {
                    agentId = h.DisplayAgentId,
                    snapshotJson = Encoding.UTF8.GetString(activeCodec.Serialize(snap))
                });
            }

            return JsonUtility.ToJson(envelope, prettyPrint: true);
        }

        public int RestoreSceneJson(string sceneJson, ISnapshotCodec? codec = null)
        {
            if (string.IsNullOrWhiteSpace(sceneJson)) return 0;
            var envelope = JsonUtility.FromJson<SceneSaveEnvelope>(sceneJson);
            if (envelope == null || envelope.agents == null || envelope.agents.Count == 0) return 0;

            var activeCodec = codec ?? CreateUnityJsonCodec();
            var byId = new Dictionary<string, AliveAgentHost>(StringComparer.Ordinal);
            var hosts = AliveDebugHub.Hosts;
            for (int i = 0; i < hosts.Count; i++)
            {
                if (hosts[i] != null && hosts[i].Runtime != null)
                {
                    byId[hosts[i].DisplayAgentId] = hosts[i];
                }
            }

            int restored = 0;
            for (int i = 0; i < envelope.agents.Count; i++)
            {
                var rec = envelope.agents[i];
                if (string.IsNullOrEmpty(rec.agentId) || string.IsNullOrEmpty(rec.snapshotJson)) continue;
                if (byId.TryGetValue(rec.agentId, out var host) && host.Runtime != null)
                {
                    var snap = activeCodec.Deserialize(Encoding.UTF8.GetBytes(rec.snapshotJson));
                    host.Runtime.RestoreSnapshot(snap, SnapshotMismatchBehavior.ResetBranch);
                    restored++;
                }
            }

            return restored;
        }

        public void SaveSceneToFile(string? path = null)
        {
            string targetPath = string.IsNullOrWhiteSpace(path) ? DefaultSavePath : path!;
            File.WriteAllText(targetPath, CaptureSceneJson());
        }

        public int LoadSceneFromFile(string? path = null)
        {
            string targetPath = string.IsNullOrWhiteSpace(path) ? DefaultSavePath : path!;
            if (!File.Exists(targetPath)) return 0;
            return RestoreSceneJson(File.ReadAllText(targetPath));
        }
    }
}
