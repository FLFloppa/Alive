#nullable enable
using System;
using System.Collections.Generic;
using System.Text;
using Alive.Core;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Alive.Serialization.Json
{
    /// <summary>
    /// Human-readable JSON codec for AgentSnapshot backed by Newtonsoft.Json.
    /// Uses safe primitive type tags + explicit ITypeCatalog lookup (never unsafe TypeNameHandling.All).
    /// </summary>
    public sealed class JsonSnapshotCodec : ISnapshotCodec
    {
        private readonly ITypeCatalog _catalog;
        private readonly Formatting _formatting;

        public JsonSnapshotCodec(ITypeCatalog? catalog, Formatting formatting)
        {
            _catalog = catalog ?? AliveCatalog.Empty;
            _formatting = formatting;
        }

        public JsonSnapshotCodec(ITypeCatalog? catalog = null)
            : this(catalog, Formatting.None)
        {
        }

        public byte[] Serialize(AgentSnapshot snapshot)
        {
            if (snapshot == null) throw new ArgumentNullException(nameof(snapshot));

            var dto = new SnapshotDto
            {
                FormatVersion = snapshot.FormatVersion,
                RootDefinitionId = snapshot.RootDefinitionId,
                PersistentFacts = new List<FactDto>(snapshot.PersistentFacts.Count),
                NodeStates = new List<NodeDto>(snapshot.NodeStates.Count)
            };

            for (int i = 0; i < snapshot.PersistentFacts.Count; i++)
            {
                var f = snapshot.PersistentFacts[i];
                dto.PersistentFacts.Add(EncodeFact(f));
            }

            foreach (var kv in snapshot.NodeStates)
            {
                dto.NodeStates.Add(new NodeDto
                {
                    NodePath = kv.Value.NodePath,
                    SchemaVersion = kv.Value.SchemaVersion,
                    PayloadBase64 = Convert.ToBase64String(kv.Value.Payload)
                });
            }

            string json = JsonConvert.SerializeObject(dto, _formatting);
            return Encoding.UTF8.GetBytes(json);
        }

        public AgentSnapshot Deserialize(ReadOnlySpan<byte> data)
        {
            string json = Encoding.UTF8.GetString(data);
            var dto = JsonConvert.DeserializeObject<SnapshotDto>(json)
                ?? throw new InvalidOperationException("Failed to deserialize JSON AgentSnapshot.");

            var facts = new List<FactSnapshotEntry>(dto.PersistentFacts?.Count ?? 0);
            if (dto.PersistentFacts != null)
            {
                for (int i = 0; i < dto.PersistentFacts.Count; i++)
                {
                    facts.Add(DecodeFact(dto.PersistentFacts[i]));
                }
            }

            var nodes = new Dictionary<string, NodeSnapshotEntry>(StringComparer.Ordinal);
            if (dto.NodeStates != null)
            {
                for (int i = 0; i < dto.NodeStates.Count; i++)
                {
                    var n = dto.NodeStates[i];
                    var bytes = string.IsNullOrEmpty(n.PayloadBase64)
                        ? Array.Empty<byte>()
                        : Convert.FromBase64String(n.PayloadBase64);
                    nodes[n.NodePath] = new NodeSnapshotEntry(n.NodePath, n.SchemaVersion, bytes);
                }
            }

            return new AgentSnapshot(dto.FormatVersion, dto.RootDefinitionId, facts, nodes);
        }

        private FactDto EncodeFact(FactSnapshotEntry entry)
        {
            if (!entry.HasValue || entry.Value == null)
            {
                return new FactDto
                {
                    KeyId = entry.KeyId,
                    TypeTag = "null",
                    HasValue = entry.HasValue,
                    Value = null
                };
            }

            var val = entry.Value;
            string typeTag = val switch
            {
                bool _ => "bool",
                int _ => "int",
                long _ => "long",
                float _ => "float",
                double _ => "double",
                string _ => "string",
                byte[] _ => "bytes",
                _ => _catalog.TryGetTypeId(val.GetType(), out var tid)
                    ? "catalog:" + tid.Value
                    : throw new InvalidOperationException(
                        $"Cannot serialize persistent fact '{entry.KeyId}' of custom type '{val.GetType().FullName}': register it in ITypeCatalog.")
            };

            JToken token = val is byte[] bytes
                ? new JValue(Convert.ToBase64String(bytes))
                : JToken.FromObject(val);

            return new FactDto
            {
                KeyId = entry.KeyId,
                TypeTag = typeTag,
                HasValue = true,
                Value = token
            };
        }

        private FactSnapshotEntry DecodeFact(FactDto dto)
        {
            if (!dto.HasValue || dto.Value == null || dto.TypeTag == "null")
            {
                return new FactSnapshotEntry(dto.KeyId, dto.TypeTag, dto.HasValue, null);
            }

            object? value = dto.TypeTag switch
            {
                "bool" => dto.Value.Value<bool>(),
                "int" => dto.Value.Value<int>(),
                "long" => dto.Value.Value<long>(),
                "float" => dto.Value.Value<float>(),
                "double" => dto.Value.Value<double>(),
                "string" => dto.Value.Value<string>(),
                "bytes" => Convert.FromBase64String(dto.Value.Value<string>() ?? string.Empty),
                _ when dto.TypeTag.StartsWith("catalog:", StringComparison.Ordinal) => DecodeCatalogType(dto),
                _ => throw new InvalidOperationException($"Unknown snapshot fact type tag '{dto.TypeTag}'.")
            };

            return new FactSnapshotEntry(dto.KeyId, dto.TypeTag, true, value);
        }

        private object? DecodeCatalogType(FactDto dto)
        {
            var typeId = new TypeId(dto.TypeTag.Substring("catalog:".Length));
            if (!_catalog.TryGetRegistration(typeId, out var reg))
            {
                return null;
            }

            return dto.Value!.ToObject(reg.ClrType);
        }

        private sealed class SnapshotDto
        {
            public int FormatVersion;
            public string RootDefinitionId = string.Empty;
            public List<FactDto>? PersistentFacts;
            public List<NodeDto>? NodeStates;
        }

        private sealed class FactDto
        {
            public string KeyId = string.Empty;
            public string TypeTag = string.Empty;
            public bool HasValue;
            public JToken? Value;
        }

        private sealed class NodeDto
        {
            public string NodePath = string.Empty;
            public int SchemaVersion;
            public string PayloadBase64 = string.Empty;
        }
    }

    /// <summary>
    /// Polymorphic Blueprint serializer mapping Activity Definitions exclusively through ITypeCatalog TypeIds.
    /// Safe against namespace refactors and immune to TypeNameHandling exploits.
    /// </summary>
    public sealed class JsonBlueprintSerializer : IBlueprintSerializer
    {
        private readonly Formatting _formatting;

        public JsonBlueprintSerializer(Formatting formatting = Formatting.Indented)
        {
            _formatting = formatting;
        }

        public string Serialize(IActivityDefinition definition, ITypeCatalog catalog)
        {
            if (definition == null) throw new ArgumentNullException(nameof(definition));
            if (catalog == null) throw new ArgumentNullException(nameof(catalog));

            var settings = CreateSettings(catalog);
            return JsonConvert.SerializeObject(definition, typeof(IActivityDefinition), settings);
        }

        public IActivityDefinition Deserialize(string payload, ITypeCatalog catalog)
        {
            if (string.IsNullOrWhiteSpace(payload)) throw new ArgumentException("Payload must not be empty.", nameof(payload));
            if (catalog == null) throw new ArgumentNullException(nameof(catalog));

            var settings = CreateSettings(catalog);
            return JsonConvert.DeserializeObject<IActivityDefinition>(payload, settings)
                ?? throw new InvalidOperationException("Failed to deserialize IActivityDefinition from JSON.");
        }

        private JsonSerializerSettings CreateSettings(ITypeCatalog catalog)
        {
            return new JsonSerializerSettings
            {
                Formatting = _formatting,
                Converters = new List<JsonConverter>
                {
                    new NodeIdJsonConverter(),
                    new CatalogPolymorphicActivityConverter(catalog)
                }
            };
        }

        private sealed class NodeIdJsonConverter : JsonConverter<NodeId>
        {
            public override void WriteJson(JsonWriter writer, NodeId value, JsonSerializer serializer)
                => writer.WriteValue(value.Value);

            public override NodeId ReadJson(
                JsonReader reader,
                Type objectType,
                NodeId existingValue,
                bool hasExistingValue,
                JsonSerializer serializer)
                => new NodeId(reader.Value as string ?? string.Empty);
        }

        private sealed class CatalogPolymorphicActivityConverter : JsonConverter
        {
            private readonly ITypeCatalog _catalog;
            [ThreadStatic] private static bool _suppressNextRead;
            [ThreadStatic] private static bool _suppressNextWrite;

            public CatalogPolymorphicActivityConverter(ITypeCatalog catalog) => _catalog = catalog;

            public override bool CanConvert(Type objectType)
                => typeof(IActivityDefinition).IsAssignableFrom(objectType);

            public override bool CanRead
            {
                get
                {
                    if (_suppressNextRead)
                    {
                        _suppressNextRead = false;
                        return false;
                    }

                    return true;
                }
            }

            public override bool CanWrite
            {
                get
                {
                    if (_suppressNextWrite)
                    {
                        _suppressNextWrite = false;
                        return false;
                    }

                    return true;
                }
            }

            public override void WriteJson(JsonWriter writer, object? value, JsonSerializer serializer)
            {
                if (value == null)
                {
                    writer.WriteNull();
                    return;
                }

                var concreteType = value.GetType();
                if (!_catalog.TryGetTypeId(concreteType, out var typeId))
                {
                    throw new InvalidOperationException(
                        $"ActivityDefinition CLR type '{concreteType.FullName}' is not registered in ITypeCatalog.");
                }

                _suppressNextWrite = true;
                var obj = JObject.FromObject(value, serializer);
                obj.AddFirst(new JProperty("$type", typeId.Value));
                obj.WriteTo(writer);
            }

            public override object? ReadJson(
                JsonReader reader,
                Type objectType,
                object? existingValue,
                JsonSerializer serializer)
            {
                if (reader.TokenType == JsonToken.Null)
                {
                    return null;
                }

                var obj = JObject.Load(reader);
                var typeToken = obj["$type"]?.Value<string>();
                if (string.IsNullOrWhiteSpace(typeToken))
                {
                    throw new InvalidOperationException("Missing '$type' discriminator in ActivityDefinition JSON.");
                }

                if (!_catalog.TryGetRegistration(new TypeId(typeToken!), out var reg))
                {
                    throw new InvalidOperationException(
                        $"Unknown ActivityDefinition TypeId '{typeToken}' in ITypeCatalog.");
                }

                _suppressNextRead = true;
                using var subReader = obj.CreateReader();
                return serializer.Deserialize(subReader, reg.ClrType);
            }
        }
    }
}
