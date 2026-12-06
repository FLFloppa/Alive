#nullable enable
using System;
using System.Collections.Generic;
using Alive.Core;
using Alive.Navigation;
using UnityEngine;

namespace Alive.Unity.Navigation
{
    /// <summary>
    /// Implemented by any scene prefab component (elevator, destructible barrier, locked door, zipline, custom link)
    /// that dynamically binds and registers one or more Smart Traversal Links into an AliveNavigationWorldComponent.
    /// </summary>
    public interface IAliveSmartLinkSource
    {
        void RegisterLinks(AliveNavigationWorldComponent navWorld, List<INavigationLink> outputLinks);
    }

    /// <summary>
    /// Registered dynamic agent record tracked by AliveNavigationWorldComponent for zero-GC INavigationCrowdObserver queries.
    /// </summary>
    public interface IAliveNavCrowdAgent
    {
        AgentId CrowdAgentId { get; }
        Vector3 CrowdPosition { get; }
        Vector3 CrowdVelocity { get; }
        float CrowdRadius { get; }
    }

    /// <summary>
    /// Scene-level navigation world supporting 6-DOF surface, 3D air octree, 2D grid, and NavMesh domains.
    /// Supports baking to an asset for fast startup, runtime chunk rebuilds via <see cref="InvalidateBounds"/>,
    /// automatic traversal links, local avoidance, and Scene View gizmos.
    /// </summary>
    public sealed class AliveNavigationWorldComponent : MonoBehaviour, INavigationCrowdObserver
    {
        public Bounds worldBounds = new Bounds(new Vector3(0f, 5f, 0f), new Vector3(36f, 16f, 36f));
        public AliveNavWorldDataAsset? bakedDataAsset = null;
        [Tooltip("Optional moving platform, ship, or vehicle frame. Wraps domains so navigation moves with the frame without rebaking.")]
        public AliveMovingNavFrameComponent? movingReferenceFrame = null;
        public bool autoInitializeOnAwake = true;
        [Range(1, 8)] public int maxDirtyChunksPerFrame = 2;

        [SerializeReference]
        public List<AliveNavDomainProvider> domainProviders = new List<AliveNavDomainProvider>
        {
            new SurfaceVoxelDomainProvider(),
            new VolumetricOctreeDomainProvider()
        };

        [SerializeReference]
        public List<AliveNavLinkGeneratorModel> autoLinkGenerators = new List<AliveNavLinkGeneratorModel>();

        public bool drawBoundsGizmo = true;
        public bool drawSurfaceNodes = true;
        public bool drawOctreeAir = false;
        public bool draw2DGrid = true;
        public bool drawTraversalLinks = true;
        [Range(50, 4000)] public int maxGizmoNodes = 1200;

        private readonly NavigationWorld _world = new NavigationWorld();
        private readonly BudgetedNavigationPlanner _planner = new BudgetedNavigationPlanner();
        private readonly List<(AliveNavDomainProvider Provider, INavigationDomain Domain)> _activeDomains = new List<(AliveNavDomainProvider, INavigationDomain)>(4);
        private readonly List<INavigationLink> _autoLinks = new List<INavigationLink>(128);
        private readonly List<IAliveSmartLinkSource> _smartSources = new List<IAliveSmartLinkSource>(32);
        private readonly List<INavigationLink> _smartLinks = new List<INavigationLink>(64);
        private readonly List<IAliveNavCrowdAgent> _crowdAgents = new List<IAliveNavCrowdAgent>(64);
        private bool _initialized;
        private bool _needsSmartLinkRebind;

        public NavigationWorld World => _world;
        public INavigationWorld NavigationWorld => _world;
        public INavigationPlanner Planner => _planner;
        public bool IsInitialized => _initialized;
        public IReadOnlyList<(AliveNavDomainProvider Provider, INavigationDomain Domain)> ActiveDomains => _activeDomains;

        private void Awake()
        {
            if (autoInitializeOnAwake && !_initialized)
            {
                InitializeWorld(forceRebuildFromScene: false);
            }
        }

        private void Update()
        {
            if (!_initialized) return;

            int rebuiltTotal = 0;
            for (int i = 0; i < _activeDomains.Count; i++)
            {
                rebuiltTotal += _activeDomains[i].Provider.ProcessDirtyChunks(_activeDomains[i].Domain, maxDirtyChunksPerFrame);
            }

            if (rebuiltTotal > 0 || _needsSmartLinkRebind)
            {
                _needsSmartLinkRebind = false;
                RefreshAutoAndSmartLinks(worldBounds);
            }
        }

        /// <summary>
        /// Initializes all configured Navigation Domains (loading from bakedDataAsset when available or building live),
        /// runs all open auto-link generators (parkour + Surface <-> Air), and binds all scene Smart Traversal Link prefabs.
        /// </summary>
        public void InitializeWorld(bool forceRebuildFromScene = false)
        {
            // Clear previous registrations
            for (int i = _world.Domains.Count - 1; i >= 0; i--)
            {
                _world.UnregisterDomain(_world.Domains[i].Id);
            }

            for (int i = _world.Links.Count - 1; i >= 0; i--)
            {
                _world.UnregisterLink(_world.Links[i]);
            }

            _activeDomains.Clear();
            _autoLinks.Clear();
            _smartLinks.Clear();

            for (int i = 0; i < domainProviders.Count; i++)
            {
                var provider = domainProviders[i];
                if (provider == null || !provider.enabled) continue;
                var rawDomain = provider.CreateAndInitialize(worldBounds, bakedDataAsset, forceRebuildFromScene);
                INavigationDomain worldDomain = movingReferenceFrame != null
                    ? new MovingFrameNavDomain(rawDomain, movingReferenceFrame)
                    : rawDomain;
                _world.RegisterDomain(worldDomain);
                _activeDomains.Add((provider, rawDomain));
            }

            DiscoverSceneSmartLinkSources();
            RefreshAutoAndSmartLinks(worldBounds);
            _initialized = true;
        }

        /// <summary>
        /// Rebuilds all domains directly from current scene colliders and exports compact baked data into targetAsset.
        /// </summary>
        public void BakeIntoAsset(AliveNavWorldDataAsset targetAsset)
        {
            if (targetAsset == null) throw new ArgumentNullException(nameof(targetAsset));
            InitializeWorld(forceRebuildFromScene: true);

            targetAsset.surfaceVoxelData = null;
            targetAsset.volumetricOctreeData = null;
            targetAsset.grid2DData = null;

            for (int i = 0; i < _activeDomains.Count; i++)
            {
                _activeDomains[i].Provider.ExportToBakedAsset(_activeDomains[i].Domain, targetAsset);
            }
        }

        /// <summary>
        /// Dynamically invalidates all navigation domains intersecting bounds (e.g. when a wall breaks or door moves).
        /// Chunks rebuild time-sliced in Update() and active agents automatically replan via WorldVersion!
        /// </summary>
        public void InvalidateBounds(Bounds bounds)
        {
            if (!_initialized) return;
            _world.InvalidateBounds(bounds.ToNav());
            _needsSmartLinkRebind = true;
        }

        public void RegisterSmartLinkSource(IAliveSmartLinkSource source)
        {
            if (source == null || _smartSources.Contains(source)) return;
            _smartSources.Add(source);
            if (_initialized)
            {
                _needsSmartLinkRebind = true;
            }
        }

        public void UnregisterSmartLinkSource(IAliveSmartLinkSource source)
        {
            if (source != null && _smartSources.Remove(source) && _initialized)
            {
                _needsSmartLinkRebind = true;
            }
        }

        public void RegisterCrowdAgent(IAliveNavCrowdAgent agent)
        {
            if (agent != null && !_crowdAgents.Contains(agent)) _crowdAgents.Add(agent);
        }

        public void UnregisterCrowdAgent(IAliveNavCrowdAgent agent)
        {
            if (agent != null) _crowdAgents.Remove(agent);
        }

        public int CollectNearbyNeighbors(AgentId selfId, in NavVec3 position, float searchRadius, Span<LocalAvoidanceNeighbor> buffer)
        {
            float radSq = searchRadius * searchRadius;
            int written = 0;
            Vector3 selfPos = position.ToUnity();

            for (int i = 0; i < _crowdAgents.Count && written < buffer.Length; i++)
            {
                var a = _crowdAgents[i];
                if (a.CrowdAgentId == selfId) continue;
                Vector3 pos = a.CrowdPosition;
                if ((pos - selfPos).sqrMagnitude <= radSq)
                {
                    buffer[written++] = new LocalAvoidanceNeighbor(pos.ToNav(), a.CrowdVelocity.ToNav(), a.CrowdRadius);
                }
            }

            return written;
        }

        /// <summary>
        /// Helper used by Smart Traversal Link prefabs to snap entry/exit Transform points to the nearest
        /// navigable graph node across all registered domains (preferring matching policy if provided).
        /// </summary>
        public bool TrySnapEndpoint(Vector3 worldPos, float maxRadius, ISurfaceAcceptancePolicy? policy, out NavNodeRef node, out NavPose pose)
        {
            var profile = new NavigationAgentProfile(radius: 0.2f, surfacePolicy: policy ?? AnySurfaceOrVolumePolicy.Instance);
            using var dummyScope = new KnowledgeScope("link_snap");
            var query = new NavQueryContext(new AgentId("link_snap"), profile, dummyScope, new CapabilityMap(), default);
            return _world.TrySampleNearest(worldPos.ToNav(), in query, maxRadius, out node, out pose);
        }

        private void DiscoverSceneSmartLinkSources()
        {
            var allBehaviours = FindObjectsByType<MonoBehaviour>();
            for (int i = 0; i < allBehaviours.Length; i++)
            {
                if (allBehaviours[i] is IAliveSmartLinkSource src && !_smartSources.Contains(src))
                {
                    _smartSources.Add(src);
                }
            }
        }

        private void RefreshAutoAndSmartLinks(Bounds scanBounds)
        {
            for (int i = 0; i < _autoLinks.Count; i++) _world.UnregisterLink(_autoLinks[i]);
            _autoLinks.Clear();

            for (int i = 0; i < autoLinkGenerators.Count; i++)
            {
                var gen = autoLinkGenerators[i];
                if (gen != null && gen.enabled)
                {
                    gen.GenerateLinks(_world, scanBounds, _autoLinks);
                }
            }

            for (int i = 0; i < _autoLinks.Count; i++) _world.RegisterLink(_autoLinks[i]);

            for (int i = 0; i < _smartLinks.Count; i++) _world.UnregisterLink(_smartLinks[i]);
            _smartLinks.Clear();

            for (int i = _smartSources.Count - 1; i >= 0; i--)
            {
                var src = _smartSources[i];
                if (src is UnityEngine.Object uo && uo == null)
                {
                    _smartSources.RemoveAt(i);
                    continue;
                }

                src.RegisterLinks(this, _smartLinks);
            }

            for (int i = 0; i < _smartLinks.Count; i++) _world.RegisterLink(_smartLinks[i]);
        }

        private void OnDrawGizmosSelected()
        {
            if (drawBoundsGizmo)
            {
                Gizmos.color = new Color(0.25f, 0.85f, 1f, 0.7f);
                Gizmos.DrawWireCube(worldBounds.center, worldBounds.size);
            }

            DrawDomainsAndLinksGizmos();
        }

        public void DrawDomainsAndLinksGizmos()
        {
            if (!_initialized) return;

            // Extensible dispatch: every built-in and custom domain provider renders its own gizmos equally!
            for (int d = 0; d < _activeDomains.Count; d++)
            {
                var pair = _activeDomains[d];
                pair.Provider?.DrawGizmos(pair.Domain, movingReferenceFrame, this);
            }

            if (drawTraversalLinks)
            {
                var links = _world.Links;
                for (int i = 0; i < links.Count; i++)
                {
                    var link = links[i];
                    if (!link.IsEnabled) continue;
                    Vector3 a = link.EntryPose.Position.ToUnity();
                    Vector3 b = link.ExitPose.Position.ToUnity();
                    Gizmos.color = link.LinkId.Contains("surface_air")
                        ? new Color(0.35f, 0.90f, 1f, 0.75f)
                        : (link.LinkId.Contains("elevator")
                            ? new Color(1f, 0.82f, 0.22f, 0.95f)
                            : new Color(1f, 0.48f, 0.22f, 0.9f));

                    Vector3 mid = (a + b) * 0.5f + Vector3.up * 0.45f;
                    Gizmos.DrawLine(a, mid);
                    Gizmos.DrawLine(mid, b);
                    Gizmos.DrawSphere(a, 0.14f);
                    Gizmos.DrawSphere(b, 0.14f);
                }
            }
        }
    }
}
