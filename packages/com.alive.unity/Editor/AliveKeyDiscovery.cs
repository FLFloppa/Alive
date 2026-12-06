#nullable enable
using System;
using System.Collections.Generic;
using System.Reflection;
using Alive.Core;
using UnityEditor;
using UnityEditor.Compilation;
using UnityEngine;

namespace Alive.Unity.Editor
{
    /// <summary>
    /// Extensible descriptor for any AliveKeyRefBase subclass discovered via TypeCache.
    /// Built-in Facts/Signals, module keys (SmartTag/Token/Role/WorldAtom), and custom game keys
    /// are all discovered identically with zero hardcoded enums or type switches.
    /// </summary>
    public sealed class AliveKeyTypeInfo
    {
        public string TypeId { get; }
        public string DisplayName { get; }
        public string Badge { get; }
        public string Category { get; }
        public Color Color { get; }
        public bool SupportsPersistence { get; }
        public Type RefType { get; }
        public Type? RuntimeKeyType { get; }

        public AliveKeyTypeInfo(
            string typeId,
            string displayName,
            string badge,
            string category,
            Color color,
            bool supportsPersistence,
            Type refType,
            Type? runtimeKeyType)
        {
            TypeId = typeId;
            DisplayName = displayName;
            Badge = badge;
            Category = category;
            Color = color;
            SupportsPersistence = supportsPersistence;
            RefType = refType;
            RuntimeKeyType = runtimeKeyType;
        }
    }

    public readonly struct DiscoveredAliveKey
    {
        public string KeyTypeId { get; }
        public string StableId { get; }
        public string DisplayName { get; }
        public string CategoryPath { get; }
        public string Description { get; }
        public AliveKeyLibraryAsset? SourceLibrary { get; }
        public bool IsCodeKey => SourceLibrary == null;

        public DiscoveredAliveKey(
            string keyTypeId,
            string stableId,
            string displayName,
            string categoryPath,
            string description,
            AliveKeyLibraryAsset? sourceLibrary)
        {
            KeyTypeId = keyTypeId;
            StableId = stableId;
            DisplayName = displayName;
            CategoryPath = categoryPath;
            Description = description;
            SourceLibrary = sourceLibrary;
        }
    }

    /// <summary>
    /// Open TypeCache discovery hub for all AliveKeyRefBase types, designer AliveKeyLibraryAssets,
    /// and programmer-declared C# static keys across loaded assemblies.
    /// </summary>
    public static class AliveKeyDiscovery
    {
        private static List<AliveKeyTypeInfo>? _keyTypes;
        private static Dictionary<string, AliveKeyTypeInfo>? _byTypeId;
        private static Dictionary<Type, AliveKeyTypeInfo>? _byRefType;
        private static Dictionary<Type, string>? _typeIdByRuntimeKeyType;
        private static List<DiscoveredAliveKey>? _cachedCodeKeys;

        private static readonly AliveKeyTypeInfo FallbackTypeInfo = new AliveKeyTypeInfo(
            "custom:key",
            "Custom Key",
            "KEY",
            "Custom",
            new Color(0.58f, 0.66f, 0.78f),
            supportsPersistence: false,
            refType: typeof(AliveKeyRefBase),
            runtimeKeyType: null);

        public static IReadOnlyList<AliveKeyTypeInfo> GetAllKeyTypes()
        {
            EnsureKeyTypesDiscovered();
            return _keyTypes!;
        }

        public static AliveKeyTypeInfo GetKeyTypeInfo(string? keyTypeId)
        {
            EnsureKeyTypesDiscovered();
            if (!string.IsNullOrWhiteSpace(keyTypeId) && _byTypeId!.TryGetValue(keyTypeId!, out var info))
            {
                return info;
            }

            return FallbackTypeInfo;
        }

        public static string ResolveTypeIdFromRefType(Type? fieldType)
        {
            EnsureKeyTypesDiscovered();
            if (fieldType == null) return BoolFactRef.TypeId;

            if (fieldType.IsArray) fieldType = fieldType.GetElementType();
            else if (fieldType.IsGenericType && fieldType.GetGenericTypeDefinition() == typeof(List<>))
                fieldType = fieldType.GetGenericArguments()[0];

            if (fieldType != null && _byRefType!.TryGetValue(fieldType, out var info))
            {
                return info.TypeId;
            }

            return BoolFactRef.TypeId;
        }

        public static string GetShortBadge(string? keyTypeId) => GetKeyTypeInfo(keyTypeId).Badge;
        public static Color GetKindColor(string? keyTypeId) => GetKeyTypeInfo(keyTypeId).Color;

        public static List<DiscoveredAliveKey> GetAllKeys(string keyTypeId)
        {
            var result = new List<DiscoveredAliveKey>(32);

            // 1. Designer Key Library Assets (always fresh via AssetDatabase)
            var guids = AssetDatabase.FindAssets("t:AliveKeyLibraryAsset");
            for (int i = 0; i < guids.Length; i++)
            {
                string path = AssetDatabase.GUIDToAssetPath(guids[i]);
                var lib = AssetDatabase.LoadAssetAtPath<AliveKeyLibraryAsset>(path);
                if (lib == null) continue;

                var entries = lib.Entries;
                for (int j = 0; j < entries.Count; j++)
                {
                    var e = entries[j];
                    if (e == null || !string.Equals(e.KeyTypeId, keyTypeId, StringComparison.Ordinal) || string.IsNullOrWhiteSpace(e.StableId))
                    {
                        continue;
                    }

                    string group = string.IsNullOrWhiteSpace(e.Group) ? "General" : e.Group;
                    result.Add(new DiscoveredAliveKey(
                        keyTypeId,
                        e.StableId,
                        $"{lib.DomainName}/{e.DisplayName}",
                        $"Key Libraries/{lib.DomainName}/{group}",
                        e.Description,
                        lib));
                }
            }

            // 2. Programmer-declared static readonly C# keys (discovered dynamically via RuntimeKeyType!)
            var codeKeys = GetOrScanCodeKeys();
            for (int i = 0; i < codeKeys.Count; i++)
            {
                if (string.Equals(codeKeys[i].KeyTypeId, keyTypeId, StringComparison.Ordinal))
                {
                    result.Add(codeKeys[i]);
                }
            }

            result.Sort((a, b) => string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase));
            return result;
        }

        public static List<DiscoveredAliveKey> GetAllKeysInCategory(string category)
        {
            EnsureKeyTypesDiscovered();
            var result = new List<DiscoveredAliveKey>(16);
            for (int i = 0; i < _keyTypes!.Count; i++)
            {
                if (string.Equals(_keyTypes[i].Category, category, StringComparison.OrdinalIgnoreCase))
                {
                    result.AddRange(GetAllKeys(_keyTypes[i].TypeId));
                }
            }

            result.Sort((a, b) => string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase));
            return result;
        }

        public static List<DiscoveredAliveKey> GetAllSignalKeys()
        {
            EnsureKeyTypesDiscovered();
            var result = new List<DiscoveredAliveKey>(16);
            for (int i = 0; i < _keyTypes!.Count; i++)
            {
                var info = _keyTypes[i];
                bool isSignal = string.Equals(info.Category, "Signals", StringComparison.OrdinalIgnoreCase)
                    || (info.RuntimeKeyType != null
                        && info.RuntimeKeyType.IsGenericType
                        && info.RuntimeKeyType.GetGenericTypeDefinition() == typeof(SignalKey<>));
                if (isSignal)
                {
                    result.AddRange(GetAllKeys(info.TypeId));
                }
            }

            result.Sort((a, b) => string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase));
            return result;
        }

        public static List<AliveKeyLibraryAsset> FindAllLibraries()
        {
            var libs = new List<AliveKeyLibraryAsset>();
            var guids = AssetDatabase.FindAssets("t:AliveKeyLibraryAsset");
            for (int i = 0; i < guids.Length; i++)
            {
                var lib = AssetDatabase.LoadAssetAtPath<AliveKeyLibraryAsset>(AssetDatabase.GUIDToAssetPath(guids[i]));
                if (lib != null) libs.Add(lib);
            }

            return libs;
        }

        public static string ResolveFriendlyName(string stableId)
        {
            if (string.IsNullOrWhiteSpace(stableId)) return "<None>";

            var libs = FindAllLibraries();
            for (int i = 0; i < libs.Count; i++)
            {
                var entry = libs[i].FindByStableId(stableId);
                if (entry != null)
                {
                    return $"{libs[i].DomainName}/{entry.DisplayName}";
                }
            }

            var codeKeys = GetOrScanCodeKeys();
            for (int i = 0; i < codeKeys.Count; i++)
            {
                if (string.Equals(codeKeys[i].StableId, stableId, StringComparison.Ordinal))
                {
                    return codeKeys[i].DisplayName;
                }
            }

            return stableId;
        }

        private static void EnsureKeyTypesDiscovered()
        {
            if (_keyTypes != null) return;

            _keyTypes = new List<AliveKeyTypeInfo>(16);
            _byTypeId = new Dictionary<string, AliveKeyTypeInfo>(StringComparer.Ordinal);
            _byRefType = new Dictionary<Type, AliveKeyTypeInfo>();
            _typeIdByRuntimeKeyType = new Dictionary<Type, string>();

            foreach (var t in TypeCache.GetTypesDerivedFrom<AliveKeyRefBase>())
            {
                if (t.IsAbstract || t.IsInterface || t.IsGenericType || t.GetConstructor(Type.EmptyTypes) == null) continue;

                try
                {
                    if (Activator.CreateInstance(t) is not AliveKeyRefBase probe) continue;

                    var attr = t.GetCustomAttribute<AliveKeyTypeAttribute>();
                    string typeId = !string.IsNullOrWhiteSpace(probe.ExpectedKeyTypeId)
                        ? probe.ExpectedKeyTypeId
                        : (attr != null ? attr.KeyTypeId : t.FullName ?? t.Name);
                    string displayName = attr != null && !string.IsNullOrWhiteSpace(attr.DisplayName)
                        ? attr.DisplayName
                        : ObjectNames.NicifyVariableName(t.Name.Replace("Ref", string.Empty));
                    string badge = attr != null && !string.IsNullOrWhiteSpace(attr.Badge)
                        ? attr.Badge
                        : displayName.Substring(0, Mathf.Min(5, displayName.Length)).ToUpperInvariant();
                    string category = attr != null && !string.IsNullOrWhiteSpace(attr.Category) ? attr.Category : "Custom";
                    Color color = attr != null ? attr.ResolveColor() : new Color(0.58f, 0.66f, 0.78f);
                    bool supportsPersistence = attr != null && attr.SupportsPersistence;
                    Type? runtimeType = probe.RuntimeKeyType;

                    var info = new AliveKeyTypeInfo(
                        typeId,
                        displayName,
                        badge,
                        category,
                        color,
                        supportsPersistence,
                        t,
                        runtimeType);

                    _keyTypes.Add(info);
                    _byTypeId[typeId] = info;
                    _byRefType[t] = info;

                    if (runtimeType != null && !_typeIdByRuntimeKeyType.ContainsKey(runtimeType))
                    {
                        _typeIdByRuntimeKeyType[runtimeType] = typeId;
                    }
                }
                catch { }
            }

            _keyTypes.Sort((a, b) =>
            {
                int catOrder(string c) => c switch
                {
                    "Facts" => 0,
                    "Signals" => 1,
                    _ => 2
                };

                int cmp = catOrder(a.Category).CompareTo(catOrder(b.Category));
                if (cmp != 0) return cmp;
                cmp = string.Compare(a.Category, b.Category, StringComparison.OrdinalIgnoreCase);
                return cmp != 0 ? cmp : string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase);
            });
        }

        private static List<DiscoveredAliveKey> GetOrScanCodeKeys()
        {
            if (_cachedCodeKeys != null) return _cachedCodeKeys;
            EnsureKeyTypesDiscovered();

            var list = new List<DiscoveredAliveKey>(64);
            var compiled = CompilationPipeline.GetAssemblies();
            var scannedNames = new HashSet<string>(StringComparer.Ordinal);

            for (int a = 0; a < compiled.Length; a++)
            {
                string asmName = compiled[a].name ?? string.Empty;
                if (string.IsNullOrEmpty(asmName) || !scannedNames.Add(asmName) || ShouldSkipAssembly(asmName))
                {
                    continue;
                }

                System.Reflection.Assembly asm;
                try { asm = System.Reflection.Assembly.Load(asmName); }
                catch { continue; }

                Type[] types;
                try { types = asm.GetTypes(); }
                catch (ReflectionTypeLoadException ex) { types = ex.Types!; }
                catch { continue; }

                for (int t = 0; t < types.Length; t++)
                {
                    var type = types[t];
                    if (type == null || type.IsGenericTypeDefinition) continue;

                    FieldInfo[] fields;
                    try { fields = type.GetFields(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly); }
                    catch { continue; }

                    for (int f = 0; f < fields.Length; f++)
                    {
                        var field = fields[f];
                        if (!_typeIdByRuntimeKeyType!.TryGetValue(field.FieldType, out string keyTypeId)) continue;

                        object? val;
                        try { val = field.GetValue(null); }
                        catch { continue; }

                        if (!TryExtractKeyId(val, out string id) || string.IsNullOrWhiteSpace(id)) continue;

                        string className = type.Name;
                        list.Add(new DiscoveredAliveKey(
                            keyTypeId,
                            id,
                            $"{ObjectNames.NicifyVariableName(field.Name)} ({className})",
                            $"C# Code/{className}",
                            $"C# static key: {type.FullName}.{field.Name} (id: {id})",
                            sourceLibrary: null));
                    }
                }
            }

            _cachedCodeKeys = list;
            return _cachedCodeKeys;
        }

        private static bool ShouldSkipAssembly(string name)
        {
            if (string.IsNullOrEmpty(name)) return true;
            return name.StartsWith("System", StringComparison.Ordinal) ||
                   name.StartsWith("mscorlib", StringComparison.Ordinal) ||
                   name.StartsWith("netstandard", StringComparison.Ordinal) ||
                   name.StartsWith("Mono.", StringComparison.Ordinal) ||
                   name.StartsWith("Unity.", StringComparison.Ordinal) ||
                   name.StartsWith("UnityEngine", StringComparison.Ordinal) ||
                   name.StartsWith("UnityEditor", StringComparison.Ordinal) ||
                   name.StartsWith("Newtonsoft", StringComparison.Ordinal) ||
                   name.StartsWith("nunit", StringComparison.OrdinalIgnoreCase) ||
                   name.StartsWith("R3", StringComparison.Ordinal) ||
                   name.StartsWith("UniTask", StringComparison.Ordinal) ||
                   name.StartsWith("VContainer", StringComparison.Ordinal) ||
                   name.StartsWith("MemoryPack", StringComparison.Ordinal) ||
                   name.StartsWith("NuGet", StringComparison.Ordinal) ||
                   name.StartsWith("Bee.", StringComparison.Ordinal);
        }

        private static bool TryExtractKeyId(object? val, out string id)
        {
            if (val == null) { id = string.Empty; return false; }
            if (val is IFactKey fk) { id = fk.Id; return true; }
            if (val is ISignalKey sk) { id = sk.Id; return true; }

            var valueProp = val.GetType().GetProperty("Value", BindingFlags.Public | BindingFlags.Instance);
            if (valueProp != null && valueProp.PropertyType == typeof(string))
            {
                id = valueProp.GetValue(val) as string ?? string.Empty;
                return !string.IsNullOrEmpty(id);
            }

            id = string.Empty;
            return false;
        }
    }
}
