#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Alive.Core;
using MemoryPack;

namespace Alive.Serialization.MemoryPack
{
    /// <summary>
    /// Open extension seam for custom domain fact types serialized inside MemoryPackSnapshotCodec.
    /// </summary>
    public interface IMemoryPackFactValueCodec
    {
        string TypeTag { get; }
        Type ValueType { get; }
        byte[] Encode(object value);
        object Decode(ReadOnlySpan<byte> data);
    }

    [MemoryPackable]
    public sealed partial class MemoryPackFactEntryDto
    {
        public string KeyId = string.Empty;
        public byte KindTag;
        public string CustomTypeTag = string.Empty;
        public bool HasValue;
        public byte[] ValueBytes = Array.Empty<byte>();
    }

    [MemoryPackable]
    public sealed partial class MemoryPackNodeEntryDto
    {
        public string NodePath = string.Empty;
        public int SchemaVersion;
        public byte[] Payload = Array.Empty<byte>();
    }

    [MemoryPackable]
    public sealed partial class MemoryPackAgentSnapshotDto
    {
        public int FormatVersion;
        public string RootDefinitionId = string.Empty;
        public MemoryPackFactEntryDto[] PersistentFacts = Array.Empty<MemoryPackFactEntryDto>();
        public MemoryPackNodeEntryDto[] NodeStates = Array.Empty<MemoryPackNodeEntryDto>();
    }

    /// <summary>
    /// High-performance binary ISnapshotCodec backed by Cysharp MemoryPack.
    /// Drop-in replacement for JsonSnapshotCodec behind the identical Alive.Core seam.
    /// </summary>
    public sealed class MemoryPackSnapshotCodec : ISnapshotCodec
    {
        private const byte KindNull = 0;
        private const byte KindBool = 1;
        private const byte KindInt = 2;
        private const byte KindLong = 3;
        private const byte KindFloat = 4;
        private const byte KindDouble = 5;
        private const byte KindString = 6;
        private const byte KindBytes = 7;
        private const byte KindCustom = 100;

        private readonly Dictionary<Type, IMemoryPackFactValueCodec> _byType = new Dictionary<Type, IMemoryPackFactValueCodec>();
        private readonly Dictionary<string, IMemoryPackFactValueCodec> _byTag = new Dictionary<string, IMemoryPackFactValueCodec>(StringComparer.Ordinal);

        public MemoryPackSnapshotCodec RegisterCustomCodec(IMemoryPackFactValueCodec codec)
        {
            if (codec == null) throw new ArgumentNullException(nameof(codec));
            _byType[codec.ValueType] = codec;
            _byTag[codec.TypeTag] = codec;
            return this;
        }

        public byte[] Serialize(AgentSnapshot snapshot)
        {
            if (snapshot == null) throw new ArgumentNullException(nameof(snapshot));

            var facts = new MemoryPackFactEntryDto[snapshot.PersistentFacts.Count];
            for (int i = 0; i < snapshot.PersistentFacts.Count; i++)
            {
                facts[i] = EncodeFact(snapshot.PersistentFacts[i]);
            }

            var nodes = new MemoryPackNodeEntryDto[snapshot.NodeStates.Count];
            int idx = 0;
            foreach (var kv in snapshot.NodeStates)
            {
                nodes[idx++] = new MemoryPackNodeEntryDto
                {
                    NodePath = kv.Value.NodePath,
                    SchemaVersion = kv.Value.SchemaVersion,
                    Payload = kv.Value.Payload
                };
            }

            var dto = new MemoryPackAgentSnapshotDto
            {
                FormatVersion = snapshot.FormatVersion,
                RootDefinitionId = snapshot.RootDefinitionId,
                PersistentFacts = facts,
                NodeStates = nodes
            };

            return MemoryPackSerializer.Serialize(dto);
        }

        public AgentSnapshot Deserialize(ReadOnlySpan<byte> data)
        {
            var dto = MemoryPackSerializer.Deserialize<MemoryPackAgentSnapshotDto>(data)
                ?? throw new InvalidOperationException("Failed to deserialize MemoryPack AgentSnapshot.");

            var facts = new List<FactSnapshotEntry>(dto.PersistentFacts.Length);
            for (int i = 0; i < dto.PersistentFacts.Length; i++)
            {
                facts.Add(DecodeFact(dto.PersistentFacts[i]));
            }

            var nodes = new Dictionary<string, NodeSnapshotEntry>(dto.NodeStates.Length, StringComparer.Ordinal);
            for (int i = 0; i < dto.NodeStates.Length; i++)
            {
                var n = dto.NodeStates[i];
                nodes[n.NodePath] = new NodeSnapshotEntry(n.NodePath, n.SchemaVersion, n.Payload);
            }

            return new AgentSnapshot(dto.FormatVersion, dto.RootDefinitionId, facts, nodes);
        }

        private MemoryPackFactEntryDto EncodeFact(FactSnapshotEntry entry)
        {
            if (!entry.HasValue || entry.Value == null)
            {
                return new MemoryPackFactEntryDto
                {
                    KeyId = entry.KeyId,
                    KindTag = KindNull,
                    HasValue = entry.HasValue,
                    ValueBytes = Array.Empty<byte>()
                };
            }

            switch (entry.Value)
            {
                case bool b:
                    return Make(entry.KeyId, KindBool, new[] { b ? (byte)1 : (byte)0 });
                case int i:
                    return Make(entry.KeyId, KindInt, BitConverter.GetBytes(i));
                case long l:
                    return Make(entry.KeyId, KindLong, BitConverter.GetBytes(l));
                case float f:
                    return Make(entry.KeyId, KindFloat, BitConverter.GetBytes(f));
                case double d:
                    return Make(entry.KeyId, KindDouble, BitConverter.GetBytes(d));
                case string s:
                    return Make(entry.KeyId, KindString, Encoding.UTF8.GetBytes(s));
                case byte[] bytes:
                    return Make(entry.KeyId, KindBytes, bytes);
                default:
                    if (_byType.TryGetValue(entry.Value.GetType(), out var codec))
                    {
                        return new MemoryPackFactEntryDto
                        {
                            KeyId = entry.KeyId,
                            KindTag = KindCustom,
                            CustomTypeTag = codec.TypeTag,
                            HasValue = true,
                            ValueBytes = codec.Encode(entry.Value)
                        };
                    }

                    throw new InvalidOperationException(
                        $"No MemoryPack fact codec registered for custom type '{entry.Value.GetType().FullName}' (key '{entry.KeyId}').");
            }
        }

        private FactSnapshotEntry DecodeFact(MemoryPackFactEntryDto dto)
        {
            if (!dto.HasValue || dto.KindTag == KindNull)
            {
                return new FactSnapshotEntry(dto.KeyId, "null", dto.HasValue, null);
            }

            object? val = dto.KindTag switch
            {
                KindBool => dto.ValueBytes.Length > 0 && dto.ValueBytes[0] != 0,
                KindInt => BitConverter.ToInt32(dto.ValueBytes, 0),
                KindLong => BitConverter.ToInt64(dto.ValueBytes, 0),
                KindFloat => BitConverter.ToSingle(dto.ValueBytes, 0),
                KindDouble => BitConverter.ToDouble(dto.ValueBytes, 0),
                KindString => Encoding.UTF8.GetString(dto.ValueBytes),
                KindBytes => dto.ValueBytes,
                KindCustom => _byTag.TryGetValue(dto.CustomTypeTag, out var codec)
                    ? codec.Decode(dto.ValueBytes)
                    : null,
                _ => throw new InvalidDataException($"Unknown MemoryPack fact KindTag {dto.KindTag}.")
            };

            return new FactSnapshotEntry(dto.KeyId, dto.KindTag.ToString(), true, val);
        }

        private static MemoryPackFactEntryDto Make(string keyId, byte kind, byte[] bytes)
            => new MemoryPackFactEntryDto
            {
                KeyId = keyId,
                KindTag = kind,
                HasValue = true,
                ValueBytes = bytes
            };
    }
}
