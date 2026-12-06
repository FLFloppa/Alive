#nullable enable
using System;
using Alive.Core;
using R3;
using UnityEngine;

namespace Alive.Unity
{
    /// <summary>
    /// Open base serializable reference pointing either to an entry inside an AliveKeyLibraryAsset
    /// or to a programmer-declared C# static key. Zero closed enums: any module or game project
    /// can declare its own [AliveKeyType] subclass on equal footing with built-in types.
    /// </summary>
    [Serializable]
    public abstract class AliveKeyRefBase
    {
        [SerializeField] private AliveKeyLibraryAsset? library = null;
        [SerializeField] private string keyId = string.Empty;
        [SerializeField] private string cachedDisplayName = string.Empty;

        public abstract string ExpectedKeyTypeId { get; }

        /// <summary>
        /// Optional C# static field type discovered automatically by AliveKeyDiscovery
        /// (e.g. typeof(FactKey&lt;T&gt;), typeof(SignalKey&lt;T&gt;), typeof(SmartTag), or any game type).
        /// </summary>
        public virtual Type? RuntimeKeyType => null;

        public AliveKeyLibraryAsset? Library => library;
        public string KeyId => keyId;
        public bool IsAssigned => !string.IsNullOrWhiteSpace(keyId);

        public string DisplayLabel
        {
            get
            {
                if (library != null)
                {
                    var entry = library.FindByStableId(keyId);
                    if (entry != null)
                    {
                        return $"{library.DomainName}/{entry.DisplayName}";
                    }
                }

                if (!string.IsNullOrWhiteSpace(cachedDisplayName))
                {
                    return cachedDisplayName;
                }

                return string.IsNullOrWhiteSpace(keyId) ? "<None>" : keyId;
            }
        }

        public string ShortLabel
        {
            get
            {
                if (!IsAssigned) return "…";
                string lbl = DisplayLabel;
                int slash = lbl.LastIndexOf('/');
                return slash >= 0 && slash + 1 < lbl.Length ? lbl.Substring(slash + 1) : lbl;
            }
        }

        public FactPersistence ResolvedPersistence
        {
            get
            {
                var entry = library != null ? library.FindByStableId(keyId) : null;
                return entry != null ? entry.Persistence : FactPersistence.Transient;
            }
        }

        public void SetLibraryEntry(AliveKeyLibraryAsset? asset, AliveKeyEntry? entry)
        {
            library = asset;
            keyId = entry != null ? entry.StableId : string.Empty;
            cachedDisplayName = entry != null && asset != null ? $"{asset.DomainName}/{entry.DisplayName}" : string.Empty;
        }

        public void SetCodeKey(string stableKeyId, string? displayName = null)
        {
            library = null;
            keyId = stableKeyId ?? string.Empty;
            cachedDisplayName = string.IsNullOrWhiteSpace(displayName) ? keyId : displayName!;
        }

        public void CopyFrom(AliveKeyRefBase source)
        {
            if (source == null) { Clear(); return; }
            if (source.Library != null)
            {
                SetLibraryEntry(source.Library, source.Library.FindByStableId(source.KeyId));
            }
            else if (source.IsAssigned)
            {
                SetCodeKey(source.KeyId, source.DisplayLabel);
            }
            else
            {
                Clear();
            }
        }

        public void Clear()
        {
            library = null;
            keyId = string.Empty;
            cachedDisplayName = string.Empty;
        }

        public string RequireKeyId(string? label = null)
        {
            if (string.IsNullOrWhiteSpace(keyId))
            {
                throw new InvalidOperationException($"Alive {label ?? ExpectedKeyTypeId} reference is not assigned. Select a key in the Inspector.");
            }

            return keyId;
        }
    }

    /// <summary>
    /// Zero-GC bound handle for clearing a typed Fact slot without re-looking up dictionaries on tick.
    /// </summary>
    public interface IAliveFactClearHandle
    {
        void Clear();
    }

    /// <summary>
    /// Non-generic base for ANY typed AliveFactRef&lt;T&gt; (built-in or custom game types).
    /// Enables polymorphic [SerializeReference] fact pickers (e.g. ClearFactNodeModel) with zero extra wrapper classes.
    /// </summary>
    [Serializable]
    public abstract class AliveFactRefBase : AliveKeyRefBase
    {
        public abstract IAliveFactClearHandle? BindClear(IKnowledgeScope knowledge, ScopeLookup lookup = ScopeLookup.LocalOnly);
    }

    /// <summary>
    /// Open generic base for ANY typed FactKey&lt;T&gt; reference (built-in or custom game types).
    /// Subclass with [Serializable] and [AliveKeyType("fact:mygame.mytype", ...)] to get instant
    /// Key Library, Searchable Key Picker, C# discovery, ClearFactNode, and AliveAgentHost.SetFact&lt;T&gt; support!
    /// </summary>
    [Serializable]
    public abstract class AliveFactRef<T> : AliveFactRefBase
    {
        public override Type? RuntimeKeyType => typeof(FactKey<T>);

        public FactKey<T> ToFactKey() => new FactKey<T>(RequireKeyId(), ResolvedPersistence);

        public bool TryToFactKey(out FactKey<T> key)
        {
            if (IsAssigned)
            {
                key = new FactKey<T>(KeyId, ResolvedPersistence);
                return true;
            }

            key = null!;
            return false;
        }

        public override IAliveFactClearHandle? BindClear(IKnowledgeScope knowledge, ScopeLookup lookup = ScopeLookup.LocalOnly)
        {
            if (knowledge == null || !TryToFactKey(out var fk))
            {
                return null;
            }

            return new TypedClearHandle(knowledge.BindWrite(fk, lookup));
        }

        private sealed class TypedClearHandle : IAliveFactClearHandle
        {
            private readonly FactWriter<T> _writer;
            public TypedClearHandle(FactWriter<T> writer) => _writer = writer;
            public void Clear() => _writer.Clear();
        }
    }

    /// <summary>
    /// Non-generic base for ANY typed AliveSignalRef&lt;T&gt; (built-in or custom game signals).
    /// Enables polymorphic [SerializeReference] signal listeners (e.g. WaitForSignalNodeModel) with zero extra wrapper classes.
    /// </summary>
    [Serializable]
    public abstract class AliveSignalRefBase : AliveKeyRefBase
    {
        public abstract IDisposable? BindSubscribe(ISignalBus bus, Action onReceived);
    }

    /// <summary>
    /// Open generic base for ANY typed SignalKey&lt;T&gt; reference (built-in or custom game events).
    /// </summary>
    [Serializable]
    public abstract class AliveSignalRef<T> : AliveSignalRefBase
    {
        public override Type? RuntimeKeyType => typeof(SignalKey<T>);

        public SignalKey<T> ToSignalKey() => new SignalKey<T>(RequireKeyId());

        public bool TryToSignalKey(out SignalKey<T> key)
        {
            if (IsAssigned)
            {
                key = new SignalKey<T>(KeyId);
                return true;
            }

            key = null!;
            return false;
        }

        public override IDisposable? BindSubscribe(ISignalBus bus, Action onReceived)
        {
            if (bus == null || onReceived == null || !TryToSignalKey(out var sk))
            {
                return null;
            }

            return bus.Observe(sk).Subscribe(_ => onReceived());
        }
    }

    // ==================== BUILT-IN FACT & SIGNAL REFS ====================

    [Serializable]
    [AliveKeyType(TypeId, DisplayName = "Bool Fact", Badge = "BOOL", Category = "Facts", AccentHex = "#F27373", SupportsPersistence = true)]
    public sealed class BoolFactRef : AliveFactRef<bool>
    {
        public const string TypeId = "fact:bool";
        public override string ExpectedKeyTypeId => TypeId;
    }

    [Serializable]
    [AliveKeyType(TypeId, DisplayName = "Float Fact", Badge = "FLOAT", Category = "Facts", AccentHex = "#59D185", SupportsPersistence = true)]
    public sealed class FloatFactRef : AliveFactRef<float>
    {
        public const string TypeId = "fact:float";
        public override string ExpectedKeyTypeId => TypeId;
    }

    [Serializable]
    [AliveKeyType(TypeId, DisplayName = "Int Fact", Badge = "INT", Category = "Facts", AccentHex = "#59C7D9", SupportsPersistence = true)]
    public sealed class IntFactRef : AliveFactRef<int>
    {
        public const string TypeId = "fact:int";
        public override string ExpectedKeyTypeId => TypeId;
    }

    [Serializable]
    [AliveKeyType(TypeId, DisplayName = "String Fact", Badge = "STR", Category = "Facts", AccentHex = "#EB9EE0", SupportsPersistence = true)]
    public sealed class StringFactRef : AliveFactRef<string>
    {
        public const string TypeId = "fact:string";
        public override string ExpectedKeyTypeId => TypeId;
    }

    [Serializable]
    [AliveKeyType(TypeId, DisplayName = "Vector3 Fact", Badge = "VEC3", Category = "Facts", AccentHex = "#F2CC4D", SupportsPersistence = true)]
    public sealed class Vector3FactRef : AliveFactRef<Vector3>
    {
        public const string TypeId = "fact:unity.vector3";
        public override string ExpectedKeyTypeId => TypeId;
    }

    [Serializable]
    [AliveKeyType(TypeId, DisplayName = "Int Signal", Badge = "SIG:I", Category = "Signals", AccentHex = "#D98CFF")]
    public sealed class IntSignalRef : AliveSignalRef<int>
    {
        public const string TypeId = "signal:int";
        public override string ExpectedKeyTypeId => TypeId;
    }

    [Serializable]
    [AliveKeyType(TypeId, DisplayName = "Vector3 Signal", Badge = "SIG:V3", Category = "Signals", AccentHex = "#C48CFF")]
    public sealed class Vector3SignalRef : AliveSignalRef<Vector3>
    {
        public const string TypeId = "signal:unity.vector3";
        public override string ExpectedKeyTypeId => TypeId;
    }

    [Serializable]
    [AliveKeyType(TypeId, DisplayName = "String Signal", Badge = "SIG:S", Category = "Signals", AccentHex = "#B38CFF")]
    public sealed class StringSignalRef : AliveSignalRef<string>
    {
        public const string TypeId = "signal:string";
        public override string ExpectedKeyTypeId => TypeId;
    }
}
