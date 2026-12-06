#nullable enable
using System.Collections.Generic;
using Alive.Unity;
using UnityEngine;

namespace Alive.Sandbox.PerformanceBenchmark
{
    /// <summary>
    /// Live Play Mode HUD for the 500-Agent Benchmark Scene showing real-time FPS, AI scheduler ms,
    /// active vs. WakeHint/LOD sleeping agent counts, and a 1-click Zero-GC Pool Reset stress button.
    /// </summary>
    public sealed class AliveBenchmarkHud : MonoBehaviour
    {
        [SerializeField] private AliveSchedulerBehaviour? scheduler;
        [SerializeField] private List<AliveAgentHost> hosts = new List<AliveAgentHost>();

        private float _smoothFps = 60f;
        private double _lastResetMs;
        private long _lastResetAllocBytes;

        public void Configure(AliveSchedulerBehaviour sched, List<AliveAgentHost> spawnedHosts)
        {
            scheduler = sched;
            hosts = spawnedHosts;
        }

        private void Update()
        {
            if (Time.unscaledDeltaTime > 0.0001f)
            {
                _smoothFps = Mathf.Lerp(_smoothFps, 1f / Time.unscaledDeltaTime, 0.1f);
            }
        }

        private void OnGUI()
        {
            var rect = new Rect(14f, 14f, 340f, 178f);
            GUI.Box(rect, "Alive 500-Agent Scale & Zero-GC Pool Benchmark");

            GUILayout.BeginArea(new Rect(rect.x + 10f, rect.y + 24f, rect.width - 20f, rect.height - 30f));
            GUILayout.Label($"FPS: {_smoothFps:0.0}   |   Total Agents: {hosts.Count}");
            if (scheduler != null)
            {
                var s = scheduler.LastStats;
                GUILayout.Label($"AI Scheduler Frame: {s.LastFrameElapsedMs:0.000} ms");
                GUILayout.Label($"Ticked: {s.TickedCount}  |  Sleeping (Wake/LOD): {s.SleepingCount}  |  Deferred: {s.DeferredByBudgetCount}");
            }

            if (_lastResetMs > 0.0)
            {
                GUILayout.Label($"Last Pool Reset ({hosts.Count}): {_lastResetMs:0.000} ms | GC Alloc: {_lastResetAllocBytes} B");
            }

            if (GUILayout.Button($"Zero-GC Pool Reset All {hosts.Count} Agents"))
            {
                long beforeAlloc = System.GC.GetAllocatedBytesForCurrentThread();
                var sw = System.Diagnostics.Stopwatch.StartNew();
                for (int i = 0; i < hosts.Count; i++)
                {
                    if (hosts[i] != null) hosts[i].ResetForPool(reapplyInitialFacts: true);
                }

                sw.Stop();
                _lastResetAllocBytes = System.GC.GetAllocatedBytesForCurrentThread() - beforeAlloc;
                _lastResetMs = sw.Elapsed.TotalMilliseconds;
            }

            GUILayout.EndArea();
        }
    }
}
