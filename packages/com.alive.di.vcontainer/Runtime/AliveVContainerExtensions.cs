#nullable enable
using System;
using System.Collections.Generic;
using Alive.Core;
using Alive.Scheduling;
using VContainer;

namespace Alive.DI.VContainer
{
    /// <summary>
    /// Bridges VContainer's IObjectResolver to Alive.Core's Bind-time ICapabilityResolver seam.
    /// </summary>
    public sealed class VContainerCapabilityResolver : ICapabilityResolver
    {
        private readonly IObjectResolver _resolver;

        public VContainerCapabilityResolver(IObjectResolver resolver)
        {
            _resolver = resolver ?? throw new ArgumentNullException(nameof(resolver));
        }

        public bool TryResolve<TCapability>(out TCapability capability) where TCapability : class
        {
            if (_resolver.TryResolve(typeof(TCapability), out var obj) && obj is TCapability typed)
            {
                capability = typed;
                return true;
            }

            capability = null!;
            return false;
        }

        public TCapability Require<TCapability>() where TCapability : class
        {
            if (TryResolve<TCapability>(out var cap))
            {
                return cap;
            }

            throw new MissingCapabilityException(typeof(TCapability), default);
        }
    }

    public static class AliveVContainerExtensions
    {
        /// <summary>
        /// Registers an equal IAliveModule into VContainer so AliveCatalog builds automatically without singletons.
        /// </summary>
        public static RegistrationBuilder RegisterAliveModule<TModule>(this IContainerBuilder builder)
            where TModule : class, IAliveModule
        {
            return builder.Register<TModule>(Lifetime.Singleton).As<IAliveModule>();
        }

        /// <summary>
        /// Registers an immutable ITypeCatalog built from all registered IAliveModule instances.
        /// </summary>
        public static void RegisterAliveCatalog(this IContainerBuilder builder)
        {
            builder.Register<ITypeCatalog>(resolver =>
            {
                var catalogBuilder = new AliveCatalogBuilder();
                if (resolver.TryResolve<IEnumerable<IAliveModule>>(out var modules))
                {
                    foreach (var module in modules)
                    {
                        catalogBuilder.AddModule(module);
                    }
                }

                return catalogBuilder.Build();
            }, Lifetime.Singleton);

            builder.Register<VContainerCapabilityResolver>(Lifetime.Scoped).As<ICapabilityResolver>();
        }

        /// <summary>
        /// Registers a default AiLodScheduler behind the IScheduler seam.
        /// </summary>
        public static void RegisterAliveScheduler(
            this IContainerBuilder builder,
            int maxAgentsPerTick = 64,
            double maxMillisecondsPerTick = 2.0)
        {
            builder.Register<IScheduler>(
                _ => new AiLodScheduler(null, maxAgentsPerTick, maxMillisecondsPerTick),
                Lifetime.Singleton);
        }
    }
}
