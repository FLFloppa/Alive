#nullable enable
using System;
using Alive.Core;
using UnityEngine;

namespace Alive.Unity
{
    /// <summary>
    /// Zero-boilerplate attribute placed on ANY MonoBehaviour so AliveAgentHost automatically registers it
    /// as an Alive Capability (under the specified interface/contract types, or its own type if omitted)
    /// without needing to implement IAliveCapabilityContributor or touch AgentBuildOptions!
    /// </summary>
    [AttributeUsage(AttributeTargets.Class, Inherited = true, AllowMultiple = false)]
    public sealed class AliveCapabilityAttribute : Attribute
    {
        public Type[] ContractTypes { get; }

        public AliveCapabilityAttribute(params Type[] contractTypes)
        {
            ContractTypes = contractTypes ?? Array.Empty<Type>();
        }
    }

    /// <summary>
    /// Zero-boilerplate metadata attribute for any custom or official ActivityNodeModel subclass.
    /// Automatically picked up by the Alive Node-Graph Editor palette with category, badge, accent color, and designer tooltip.
    /// </summary>
    [AttributeUsage(AttributeTargets.Class, Inherited = false, AllowMultiple = false)]
    public sealed class AliveNodeAttribute : Attribute
    {
        public string MenuPath { get; }
        public string Badge { get; set; } = "NODE";
        public string Tooltip { get; set; } = string.Empty;
        public string AccentHex { get; set; } = "#8AA4C8";

        public AliveNodeAttribute(string menuPath)
        {
            MenuPath = string.IsNullOrWhiteSpace(menuPath) ? "Custom/Node" : menuPath;
        }

        public string DisplayName
        {
            get
            {
                int slash = MenuPath.LastIndexOf('/');
                return slash >= 0 && slash < MenuPath.Length - 1 ? MenuPath.Substring(slash + 1) : MenuPath;
            }
        }

        public string Category
        {
            get
            {
                int slash = MenuPath.LastIndexOf('/');
                return slash > 0 ? MenuPath.Substring(0, slash) : "General";
            }
        }

        public Color ResolveAccentColor()
        {
            if (!string.IsNullOrWhiteSpace(AccentHex) && ColorUtility.TryParseHtmlString(AccentHex, out var color))
            {
                return color;
            }

            return new Color(0.54f, 0.64f, 0.78f);
        }
    }

    /// <summary>
    /// Open metadata attribute placed on any AliveFactBinding subclass so AliveAgentHostEditor
    /// and AliveSquadHostComponent discover both built-in and custom game fact bindings equally via TypeCache.
    /// </summary>
    [AttributeUsage(AttributeTargets.Class, Inherited = false, AllowMultiple = false)]
    public sealed class AliveFactBindingAttribute : Attribute
    {
        public string DisplayName { get; }
        public string KeyTypeId { get; set; } = string.Empty;
        public string QuickBindLabel { get; set; } = "+ Bind";
        public int Priority { get; set; } = 0;

        public AliveFactBindingAttribute(string displayName)
        {
            DisplayName = string.IsNullOrWhiteSpace(displayName) ? "Fact Binding" : displayName;
        }
    }

    /// <summary>
    /// Optional zero-GC per-frame live sync handle created by an AliveFactBinding (e.g. Scene Transform -> Vector3Fact).
    /// </summary>
    public interface IAliveLiveFactSync
    {
        void Sync();
    }

    /// <summary>
    /// Zero-GC bound writer handle created once during Bind Phase by an AliveFactBinding
    /// so runtime action nodes (e.g. ApplyFactBindingNodeModel) write any built-in or custom Fact type with zero allocations.
    /// </summary>
    public interface IAliveFactWriterHandle
    {
        void Apply();
        void Clear();
    }

    /// <summary>
    /// Extensible polymorphic fact initializer &amp; live scene-binding base stored via [SerializeReference]
    /// on AliveAgentHost, AliveSquadHostComponent, SubBlueprintNodeModel, and ApplyFactBindingNodeModel.
    /// Zero closed enums — any game project can add its own custom fact bindings on equal footing!
    /// </summary>
    [Serializable]
    public abstract class AliveFactBinding
    {
        public abstract string BoundKeyId { get; }
        public abstract void ApplyTo(IKnowledgeScope knowledge);

        public virtual void ApplyTo(IKnowledgeScope knowledge, ScopeLookup lookup) => ApplyTo(knowledge);

        public virtual void ClearFrom(IKnowledgeScope knowledge, ScopeLookup lookup = ScopeLookup.LocalOnly) { }

        public virtual IAliveFactWriterHandle? BindWriter(IKnowledgeScope knowledge, ScopeLookup lookup = ScopeLookup.LocalOnly)
            => knowledge != null ? new FallbackWriterHandle(this, knowledge, lookup) : null;

        public virtual IAliveLiveFactSync? CreateLiveSync(IKnowledgeScope knowledge) => null;
        public virtual bool TryAssignKey(AliveKeyRefBase sourceRef) => false;

        public virtual string GetEditorSummary()
            => string.IsNullOrWhiteSpace(BoundKeyId) ? "<Unassigned>" : BoundKeyId;

        private sealed class FallbackWriterHandle : IAliveFactWriterHandle
        {
            private readonly AliveFactBinding _binding;
            private readonly IKnowledgeScope _knowledge;
            private readonly ScopeLookup _lookup;

            public FallbackWriterHandle(AliveFactBinding binding, IKnowledgeScope knowledge, ScopeLookup lookup)
                => (_binding, _knowledge, _lookup) = (binding, knowledge, lookup);

            public void Apply() => _binding.ApplyTo(_knowledge, _lookup);
            public void Clear() => _binding.ClearFrom(_knowledge, _lookup);
        }
    }

    /// <summary>
    /// Reusable generic base allowing any built-in or user-defined typed FactRef&lt;T&gt; to become
    /// an Inspector-editable AliveFactBinding in 3 lines of code.
    /// </summary>
    [Serializable]
    public abstract class AliveValueFactBinding<TValue, TRef> : AliveFactBinding
        where TRef : AliveFactRef<TValue>, new()
    {
        public TRef key = new TRef();
        public TValue value = default!;

        public override string BoundKeyId => key != null ? key.KeyId : string.Empty;

        public override void ApplyTo(IKnowledgeScope knowledge) => ApplyTo(knowledge, ScopeLookup.LocalOnly);

        public override void ApplyTo(IKnowledgeScope knowledge, ScopeLookup lookup)
        {
            if (knowledge != null && key != null && key.TryToFactKey(out var fk))
            {
                knowledge.BindWrite(fk, lookup).Set(value);
            }
        }

        public override void ClearFrom(IKnowledgeScope knowledge, ScopeLookup lookup = ScopeLookup.LocalOnly)
        {
            if (knowledge != null && key != null && key.TryToFactKey(out var fk))
            {
                knowledge.BindWrite(fk, lookup).Clear();
            }
        }

        public override IAliveFactWriterHandle? BindWriter(IKnowledgeScope knowledge, ScopeLookup lookup = ScopeLookup.LocalOnly)
        {
            if (knowledge == null || key == null || !key.TryToFactKey(out var fk))
            {
                return null;
            }

            return new TypedWriterHandle(knowledge.BindWrite(fk, lookup), value);
        }

        public override bool TryAssignKey(AliveKeyRefBase sourceRef)
        {
            if (sourceRef == null || !string.Equals(sourceRef.ExpectedKeyTypeId, key.ExpectedKeyTypeId, StringComparison.Ordinal))
            {
                return false;
            }

            key.CopyFrom(sourceRef);
            return true;
        }

        public override string GetEditorSummary()
        {
            string label = key != null && key.IsAssigned ? key.ShortLabel : "…";
            string valText = value != null ? value.ToString() : "null";
            return $"{label} = {valText}";
        }

        private sealed class TypedWriterHandle : IAliveFactWriterHandle
        {
            private readonly FactWriter<TValue> _writer;
            private readonly TValue _value;

            public TypedWriterHandle(FactWriter<TValue> writer, TValue value)
                => (_writer, _value) = (writer, value);

            public void Apply() => _writer.Set(in _value);
            public void Clear() => _writer.Clear();
        }
    }

    // ==================== BUILT-IN FACT BINDINGS ====================

    [Serializable]
    [AliveFactBinding("Bool Value", KeyTypeId = BoolFactRef.TypeId, QuickBindLabel = "+ Set Bool")]
    public sealed class BoolFactBinding : AliveValueFactBinding<bool, BoolFactRef> { }

    [Serializable]
    [AliveFactBinding("Float Value", KeyTypeId = FloatFactRef.TypeId, QuickBindLabel = "+ Set Float")]
    public sealed class FloatFactBinding : AliveValueFactBinding<float, FloatFactRef>
    {
        public FloatFactBinding() => value = 1.0f;
    }

    [Serializable]
    [AliveFactBinding("Int Value", KeyTypeId = IntFactRef.TypeId, QuickBindLabel = "+ Set Int")]
    public sealed class IntFactBinding : AliveValueFactBinding<int, IntFactRef> { }

    [Serializable]
    [AliveFactBinding("String Value", KeyTypeId = StringFactRef.TypeId, QuickBindLabel = "+ Set String")]
    public sealed class StringFactBinding : AliveValueFactBinding<string, StringFactRef>
    {
        public StringFactBinding() => value = string.Empty;
    }

    [Serializable]
    [AliveFactBinding("Vector3 Value", KeyTypeId = Vector3FactRef.TypeId, QuickBindLabel = "+ Set Vec3")]
    public sealed class Vector3FactBinding : AliveValueFactBinding<Vector3, Vector3FactRef> { }

    [Serializable]
    [AliveFactBinding("Scene Transform → Position", KeyTypeId = Vector3FactRef.TypeId, QuickBindLabel = "+ Bind Transform", Priority = 10)]
    public sealed class TransformPositionFactBinding : AliveFactBinding
    {
        public Vector3FactRef key = new Vector3FactRef();
        public Transform? targetTransform = null;
        public bool syncContinuously = true;

        public override string BoundKeyId => key != null ? key.KeyId : string.Empty;

        public override void ApplyTo(IKnowledgeScope knowledge) => ApplyTo(knowledge, ScopeLookup.LocalOnly);

        public override void ApplyTo(IKnowledgeScope knowledge, ScopeLookup lookup)
        {
            if (knowledge != null && targetTransform != null && key != null && key.TryToFactKey(out var fk))
            {
                knowledge.BindWrite(fk, lookup).Set(targetTransform.position);
            }
        }

        public override void ClearFrom(IKnowledgeScope knowledge, ScopeLookup lookup = ScopeLookup.LocalOnly)
        {
            if (knowledge != null && key != null && key.TryToFactKey(out var fk))
            {
                knowledge.BindWrite(fk, lookup).Clear();
            }
        }

        public override IAliveFactWriterHandle? BindWriter(IKnowledgeScope knowledge, ScopeLookup lookup = ScopeLookup.LocalOnly)
        {
            if (knowledge == null || key == null || !key.TryToFactKey(out var fk))
            {
                return null;
            }

            return new TransformWriterHandle(targetTransform, knowledge.BindWrite(fk, lookup));
        }

        public override string GetEditorSummary()
        {
            string label = key != null && key.IsAssigned ? key.ShortLabel : "…";
            string tf = targetTransform != null ? targetTransform.name : "<None>";
            return $"{label} ← {tf}.pos";
        }

        private sealed class TransformWriterHandle : IAliveFactWriterHandle
        {
            private readonly Transform? _target;
            private readonly FactWriter<Vector3> _writer;

            public TransformWriterHandle(Transform? target, FactWriter<Vector3> writer)
                => (_target, _writer) = (target, writer);

            public void Apply()
            {
                if (_target != null) _writer.Set(_target.position);
            }

            public void Clear() => _writer.Clear();
        }

        public override IAliveLiveFactSync? CreateLiveSync(IKnowledgeScope knowledge)
        {
            if (!syncContinuously || targetTransform == null || key == null || !key.TryToFactKey(out var fk))
            {
                return null;
            }

            var writer = knowledge.BindWrite(fk);
            Vector3 initial = targetTransform.position;
            writer.Set(initial);
            return new TransformLiveSync(targetTransform, writer, initial);
        }

        public override bool TryAssignKey(AliveKeyRefBase sourceRef)
        {
            if (sourceRef == null || !string.Equals(sourceRef.ExpectedKeyTypeId, Vector3FactRef.TypeId, StringComparison.Ordinal))
            {
                return false;
            }

            key.CopyFrom(sourceRef);
            return true;
        }

        private sealed class TransformLiveSync : IAliveLiveFactSync
        {
            private readonly Transform _target;
            private readonly FactWriter<Vector3> _writer;
            private Vector3 _lastPos;

            public TransformLiveSync(Transform target, FactWriter<Vector3> writer, Vector3 initial)
            {
                _target = target;
                _writer = writer;
                _lastPos = initial;
            }

            public void Sync()
            {
                if (_target == null) return;
                Vector3 pos = _target.position;
                if ((pos - _lastPos).sqrMagnitude > 1e-6f)
                {
                    _lastPos = pos;
                    _writer.Set(pos);
                }
            }
        }
    }
}
