#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Alive.Core
{
    public interface ISnapshotWriter
    {
        void WriteBool(bool value);
        void WriteInt(int value);
        void WriteLong(long value);
        void WriteFloat(float value);
        void WriteDouble(double value);
        void WriteString(string? value);
        void WriteBytes(ReadOnlySpan<byte> bytes);
    }

    public interface ISnapshotReader
    {
        bool ReadBool();
        int ReadInt();
        long ReadLong();
        float ReadFloat();
        double ReadDouble();
        string? ReadString();
        byte[] ReadBytes();
    }

    /// <summary>
    /// Opt-in persistence contract for stateful Activity Instances (timers, FSM state, active schedule/plan).
    /// Simple stateless or reactive nodes do not need to implement this interface.
    /// </summary>
    public interface ISnapshotable
    {
        int SchemaVersion { get; }
        void CaptureSnapshot(ISnapshotWriter writer);
        void RestoreSnapshot(ISnapshotReader reader, int capturedSchemaVersion);
    }

    public enum SnapshotMismatchBehavior : byte
    {
        ResetBranch = 0,
        SkipNode = 1,
        FailLoad = 2
    }

    public sealed class FactSnapshotEntry
    {
        public string KeyId { get; }
        public string TypeName { get; }
        public bool HasValue { get; }
        public object? Value { get; }

        public FactSnapshotEntry(string keyId, string typeName, bool hasValue, object? value)
        {
            KeyId = keyId ?? string.Empty;
            TypeName = typeName ?? string.Empty;
            HasValue = hasValue;
            Value = value;
        }
    }

    public sealed class NodeSnapshotEntry
    {
        public string NodePath { get; }
        public int SchemaVersion { get; }
        public byte[] Payload { get; }

        public NodeSnapshotEntry(string nodePath, int schemaVersion, byte[] payload)
        {
            NodePath = nodePath ?? string.Empty;
            SchemaVersion = schemaVersion;
            Payload = payload ?? Array.Empty<byte>();
        }
    }

    public sealed class AgentSnapshot
    {
        public const int CurrentFormatVersion = 1;

        public int FormatVersion { get; }
        public string RootDefinitionId { get; }
        public IReadOnlyList<FactSnapshotEntry> PersistentFacts { get; }
        public IReadOnlyDictionary<string, NodeSnapshotEntry> NodeStates { get; }

        public AgentSnapshot(
            int formatVersion,
            string rootDefinitionId,
            IReadOnlyList<FactSnapshotEntry> persistentFacts,
            IReadOnlyDictionary<string, NodeSnapshotEntry> nodeStates)
        {
            FormatVersion = formatVersion;
            RootDefinitionId = rootDefinitionId ?? string.Empty;
            PersistentFacts = persistentFacts ?? Array.Empty<FactSnapshotEntry>();
            NodeStates = nodeStates ?? new Dictionary<string, NodeSnapshotEntry>(StringComparer.Ordinal);
        }
    }

    public sealed class SnapshotRestoreReport
    {
        public int RestoredFactCount { get; }
        public int SkippedFactCount { get; }
        public int RestoredNodeCount { get; }
        public int ResetNodeCount { get; }
        public IReadOnlyList<string> Warnings { get; }
        public bool Succeeded { get; }

        public SnapshotRestoreReport(
            int restoredFactCount,
            int skippedFactCount,
            int restoredNodeCount,
            int resetNodeCount,
            IReadOnlyList<string> warnings,
            bool succeeded)
        {
            RestoredFactCount = restoredFactCount;
            SkippedFactCount = skippedFactCount;
            RestoredNodeCount = restoredNodeCount;
            ResetNodeCount = resetNodeCount;
            Warnings = warnings;
            Succeeded = succeeded;
        }
    }

    /// <summary>
    /// Seam implemented by external serialization packages (Alive.Serialization.Json, Alive.Serialization.MemoryPack).
    /// </summary>
    public interface ISnapshotCodec
    {
        byte[] Serialize(AgentSnapshot snapshot);
        AgentSnapshot Deserialize(ReadOnlySpan<byte> data);
    }

    /// <summary>
    /// Seam for polymorphic serialization of Activity Definitions using an explicit ITypeCatalog.
    /// </summary>
    public interface IBlueprintSerializer
    {
        string Serialize(IActivityDefinition definition, ITypeCatalog catalog);
        IActivityDefinition Deserialize(string payload, ITypeCatalog catalog);
    }

    /// <summary>
    /// Compact deterministic binary buffer used internally for node-level snapshot payloads.
    /// </summary>
    internal sealed class BinarySnapshotWriter : ISnapshotWriter, IDisposable
    {
        private readonly MemoryStream _stream = new MemoryStream(64);
        private readonly BinaryWriter _writer;

        public BinarySnapshotWriter()
        {
            _writer = new BinaryWriter(_stream, Encoding.UTF8, leaveOpen: true);
        }

        public void WriteBool(bool value) => _writer.Write(value);
        public void WriteInt(int value) => _writer.Write(value);
        public void WriteLong(long value) => _writer.Write(value);
        public void WriteFloat(float value) => _writer.Write(value);
        public void WriteDouble(double value) => _writer.Write(value);

        public void WriteString(string? value)
        {
            if (value == null)
            {
                _writer.Write(false);
            }
            else
            {
                _writer.Write(true);
                _writer.Write(value);
            }
        }

        public void WriteBytes(ReadOnlySpan<byte> bytes)
        {
            _writer.Write(bytes.Length);
            if (bytes.Length > 0)
            {
                _writer.Write(bytes);
            }
        }

        public byte[] ToArray()
        {
            _writer.Flush();
            return _stream.ToArray();
        }

        public void Dispose()
        {
            _writer.Dispose();
            _stream.Dispose();
        }
    }

    internal sealed class BinarySnapshotReader : ISnapshotReader, IDisposable
    {
        private readonly MemoryStream _stream;
        private readonly BinaryReader _reader;

        public BinarySnapshotReader(byte[] data)
        {
            _stream = new MemoryStream(data, writable: false);
            _reader = new BinaryReader(_stream, Encoding.UTF8, leaveOpen: true);
        }

        public bool ReadBool() => _reader.ReadBoolean();
        public int ReadInt() => _reader.ReadInt32();
        public long ReadLong() => _reader.ReadInt64();
        public float ReadFloat() => _reader.ReadSingle();
        public double ReadDouble() => _reader.ReadDouble();

        public string? ReadString()
        {
            bool hasValue = _reader.ReadBoolean();
            return hasValue ? _reader.ReadString() : null;
        }

        public byte[] ReadBytes()
        {
            int length = _reader.ReadInt32();
            return length > 0 ? _reader.ReadBytes(length) : Array.Empty<byte>();
        }

        public void Dispose()
        {
            _reader.Dispose();
            _stream.Dispose();
        }
    }
}
