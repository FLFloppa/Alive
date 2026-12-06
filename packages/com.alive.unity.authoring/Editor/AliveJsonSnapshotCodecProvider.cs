#nullable enable
using System;
using Alive.Core;
using Alive.Unity.Editor;

namespace Alive.Unity.Authoring.Editor
{
    /// <summary>
    /// Extensible JSON snapshot codec contribution discovered via TypeCache by AliveLiveDebuggerWindow.
    /// </summary>
    public sealed class AliveJsonSnapshotCodecProvider : IAliveSnapshotFileCodec
    {
        private readonly ISnapshotCodec _codec = AliveWorldSaveBridge.CreateUnityJsonCodec();

        public string DisplayName => "Alive JSON Snapshot";
        public string FileExtension => "json";

        public byte[] Serialize(AgentSnapshot snapshot) => _codec.Serialize(snapshot);
        public AgentSnapshot Deserialize(ReadOnlySpan<byte> bytes) => _codec.Deserialize(bytes);
    }
}
