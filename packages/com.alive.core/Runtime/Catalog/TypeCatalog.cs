#nullable enable
using System;
using System.Collections.Generic;

namespace Alive.Core
{
    /// <summary>
    /// Stable serializable type identifier (e.g. "alive.composition.sequence", "mygame.combat.dodge")
    /// decoupled from C# namespace/assembly names.
    /// </summary>
    public readonly struct TypeId : IEquatable<TypeId>
    {
        public string Value { get; }
        public bool IsValid => !string.IsNullOrEmpty(Value);

        public TypeId(string value)
        {
            Value = value ?? string.Empty;
        }

        public bool Equals(TypeId other) => string.Equals(Value, other.Value, StringComparison.Ordinal);
        public override bool Equals(object? obj) => obj is TypeId other && Equals(other);
        public override int GetHashCode() => Value == null ? 0 : StringComparer.Ordinal.GetHashCode(Value);
        public override string ToString() => Value ?? string.Empty;

        public static bool operator ==(TypeId left, TypeId right) => left.Equals(right);
        public static bool operator !=(TypeId left, TypeId right) => !left.Equals(right);
        public static implicit operator TypeId(string value) => new TypeId(value);
    }

    public sealed class TypeRegistration
    {
        public TypeId TypeId { get; }
        public Type ClrType { get; }
        public string ModuleId { get; }
        public string? DisplayName { get; }

        public TypeRegistration(TypeId typeId, Type clrType, string moduleId, string? displayName = null)
        {
            TypeId = typeId;
            ClrType = clrType ?? throw new ArgumentNullException(nameof(clrType));
            ModuleId = moduleId ?? string.Empty;
            DisplayName = displayName;
        }
    }

    /// <summary>
    /// Equal module entrypoint implemented by both official packages and user game modules.
    /// </summary>
    public interface IAliveModule
    {
        string ModuleId { get; }
        void Register(IAliveCatalogBuilder builder);
    }

    public interface IAliveCatalogBuilder
    {
        IAliveCatalogBuilder AddModule(IAliveModule module);
        IAliveCatalogBuilder RegisterType(TypeId typeId, Type clrType, string? displayName = null);
        IAliveCatalogBuilder RegisterType<T>(TypeId typeId, string? displayName = null);
        ITypeCatalog Build();
    }

    /// <summary>
    /// Explicit immutable registry built per Composition Root — zero global static singletons.
    /// </summary>
    public interface ITypeCatalog
    {
        bool TryGetRegistration(TypeId typeId, out TypeRegistration registration);
        bool TryGetTypeId(Type clrType, out TypeId typeId);
        IReadOnlyCollection<TypeRegistration> Registrations { get; }
    }

    public sealed class AliveCatalogBuilder : IAliveCatalogBuilder
    {
        private readonly Dictionary<TypeId, TypeRegistration> _byId = new Dictionary<TypeId, TypeRegistration>();
        private readonly Dictionary<Type, TypeId> _byType = new Dictionary<Type, TypeId>();
        private readonly HashSet<string> _loadedModules = new HashSet<string>(StringComparer.Ordinal);
        private string _currentModuleId = "user";

        public IAliveCatalogBuilder AddModule(IAliveModule module)
        {
            if (module == null)
            {
                throw new ArgumentNullException(nameof(module));
            }

            if (string.IsNullOrWhiteSpace(module.ModuleId))
            {
                throw new ArgumentException("ModuleId must not be empty.", nameof(module));
            }

            if (!_loadedModules.Add(module.ModuleId))
            {
                throw new InvalidOperationException($"Module '{module.ModuleId}' has already been registered.");
            }

            var prev = _currentModuleId;
            _currentModuleId = module.ModuleId;
            try
            {
                module.Register(this);
            }
            finally
            {
                _currentModuleId = prev;
            }

            return this;
        }

        public IAliveCatalogBuilder RegisterType(TypeId typeId, Type clrType, string? displayName = null)
        {
            if (!typeId.IsValid)
            {
                throw new ArgumentException("TypeId must not be empty.", nameof(typeId));
            }

            if (clrType == null)
            {
                throw new ArgumentNullException(nameof(clrType));
            }

            if (_byId.ContainsKey(typeId))
            {
                throw new InvalidOperationException($"TypeId '{typeId}' is already registered.");
            }

            if (_byType.ContainsKey(clrType))
            {
                throw new InvalidOperationException($"CLR type '{clrType.FullName}' is already registered under '{_byType[clrType]}'.");
            }

            var reg = new TypeRegistration(typeId, clrType, _currentModuleId, displayName);
            _byId.Add(typeId, reg);
            _byType.Add(clrType, typeId);
            return this;
        }

        public IAliveCatalogBuilder RegisterType<T>(TypeId typeId, string? displayName = null)
            => RegisterType(typeId, typeof(T), displayName);

        public ITypeCatalog Build()
        {
            return new ImmutableTypeCatalog(
                new Dictionary<TypeId, TypeRegistration>(_byId),
                new Dictionary<Type, TypeId>(_byType));
        }
    }

    public static class AliveCatalog
    {
        public static ITypeCatalog Empty { get; } = new AliveCatalogBuilder().Build();
    }

    internal sealed class ImmutableTypeCatalog : ITypeCatalog
    {
        private readonly Dictionary<TypeId, TypeRegistration> _byId;
        private readonly Dictionary<Type, TypeId> _byType;

        public IReadOnlyCollection<TypeRegistration> Registrations => _byId.Values;

        public ImmutableTypeCatalog(
            Dictionary<TypeId, TypeRegistration> byId,
            Dictionary<Type, TypeId> byType)
        {
            _byId = byId;
            _byType = byType;
        }

        public bool TryGetRegistration(TypeId typeId, out TypeRegistration registration)
            => _byId.TryGetValue(typeId, out registration!);

        public bool TryGetTypeId(Type clrType, out TypeId typeId)
            => _byType.TryGetValue(clrType, out typeId);
    }
}
