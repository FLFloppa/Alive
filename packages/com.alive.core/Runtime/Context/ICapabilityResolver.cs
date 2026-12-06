#nullable enable
using System;
using System.Collections.Generic;

namespace Alive.Core
{
    /// <summary>
    /// Narrow port resolver available strictly during Bind Phase (never during Tick).
    /// </summary>
    public interface ICapabilityResolver
    {
        bool TryResolve<TCapability>(out TCapability capability) where TCapability : class;
        TCapability Require<TCapability>() where TCapability : class;
    }

    public sealed class MissingCapabilityException : InvalidOperationException
    {
        public Type CapabilityType { get; }
        public NodePath NodePath { get; }

        public MissingCapabilityException(Type capabilityType, NodePath nodePath)
            : base($"Required capability '{capabilityType.FullName}' is not registered for node '{nodePath}'.")
        {
            CapabilityType = capabilityType;
            NodePath = nodePath;
        }
    }

    /// <summary>
    /// Zero-ceremony dictionary-backed Capability resolver for pure C# and Unity assembly.
    /// </summary>
    public sealed class CapabilityMap : ICapabilityResolver
    {
        private readonly Dictionary<Type, object> _capabilities = new Dictionary<Type, object>();
        private readonly ICapabilityResolver? _fallback;

        public CapabilityMap(ICapabilityResolver? fallback = null)
        {
            _fallback = fallback;
        }

        public CapabilityMap Add<TCapability>(TCapability instance) where TCapability : class
        {
            if (instance == null)
            {
                throw new ArgumentNullException(nameof(instance));
            }

            _capabilities[typeof(TCapability)] = instance;
            return this;
        }

        public CapabilityMap Add(Type capabilityType, object instance)
        {
            if (capabilityType == null) throw new ArgumentNullException(nameof(capabilityType));
            if (instance == null) throw new ArgumentNullException(nameof(instance));
            if (!capabilityType.IsInstanceOfType(instance))
            {
                throw new ArgumentException(
                    $"Capability instance of type '{instance.GetType().FullName}' does not implement '{capabilityType.FullName}'.",
                    nameof(instance));
            }

            _capabilities[capabilityType] = instance;
            return this;
        }

        public bool TryResolve<TCapability>(out TCapability capability) where TCapability : class
        {
            if (_capabilities.TryGetValue(typeof(TCapability), out var obj))
            {
                capability = (TCapability)obj;
                return true;
            }

            if (_fallback != null)
            {
                return _fallback.TryResolve(out capability);
            }

            capability = null!;
            return false;
        }

        public TCapability Require<TCapability>() where TCapability : class
        {
            if (TryResolve<TCapability>(out var capability))
            {
                return capability;
            }

            throw new MissingCapabilityException(typeof(TCapability), default);
        }
    }

    public sealed class CompositeCapabilityResolver : ICapabilityResolver
    {
        private readonly ICapabilityResolver _primary;
        private readonly ICapabilityResolver _secondary;

        public CompositeCapabilityResolver(ICapabilityResolver primary, ICapabilityResolver secondary)
        {
            _primary = primary ?? throw new ArgumentNullException(nameof(primary));
            _secondary = secondary ?? throw new ArgumentNullException(nameof(secondary));
        }

        public bool TryResolve<TCapability>(out TCapability capability) where TCapability : class
        {
            return _primary.TryResolve(out capability) || _secondary.TryResolve(out capability);
        }

        public TCapability Require<TCapability>() where TCapability : class
        {
            if (TryResolve<TCapability>(out var capability))
            {
                return capability;
            }

            throw new MissingCapabilityException(typeof(TCapability), default);
        }
    }

    internal sealed class DiagnosticCapabilityResolver : ICapabilityResolver
    {
        private readonly ICapabilityResolver _inner;
        private readonly NodePath _path;
        private readonly Action<BindDiagnostic> _report;

        public DiagnosticCapabilityResolver(
            ICapabilityResolver inner,
            NodePath path,
            Action<BindDiagnostic> report)
        {
            _inner = inner;
            _path = path;
            _report = report;
        }

        public bool TryResolve<TCapability>(out TCapability capability) where TCapability : class
            => _inner.TryResolve(out capability);

        public TCapability Require<TCapability>() where TCapability : class
        {
            if (_inner.TryResolve<TCapability>(out var capability))
            {
                return capability;
            }

            var type = typeof(TCapability);
            _report(new BindDiagnostic(
                _path,
                DiagnosticSeverity.Error,
                "ALIVE_BIND_MISSING_CAPABILITY",
                $"Required capability '{type.FullName}' is not registered.",
                type));

            throw new MissingCapabilityException(type, _path);
        }
    }
}
