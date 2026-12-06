#nullable enable
using System;
using System.Collections.Generic;
using Alive.Core;
using UnityEngine;

namespace Alive.Unity
{
    /// <summary>
    /// Extensible metadata attribute placed on any AliveKeyRefBase subclass
    /// (built-in Facts/Signals, module keys like SmartTag/Token/WorldAtom, or custom game keys).
    /// Auto-discovered by Key Library Inspector, Searchable Key Picker, and C# static key scanner via TypeCache.
    /// </summary>
    [AttributeUsage(AttributeTargets.Class, Inherited = false, AllowMultiple = false)]
    public sealed class AliveKeyTypeAttribute : Attribute
    {
        public string KeyTypeId { get; }
        public string DisplayName { get; set; }
        public string Badge { get; set; } = "KEY";
        public string Category { get; set; } = "Custom";
        public string AccentHex { get; set; } = "#8AA4C8";
        public bool SupportsPersistence { get; set; } = false;

        public AliveKeyTypeAttribute(string keyTypeId)
        {
            KeyTypeId = string.IsNullOrWhiteSpace(keyTypeId) ? "custom:key" : keyTypeId;
            DisplayName = KeyTypeId;
        }

        public Color ResolveColor()
        {
            if (!string.IsNullOrWhiteSpace(AccentHex) && ColorUtility.TryParseHtmlString(AccentHex, out var col))
            {
                return col;
            }

            return new Color(0.54f, 0.64f, 0.78f);
        }
    }

    [Serializable]
    public sealed class AliveKeyEntry
    {
        [SerializeField] private string stableId = string.Empty;
        [SerializeField] private string displayName = "New Key";
        [SerializeField] private string group = "General";
        [SerializeField] private string description = string.Empty;
        [SerializeField] private string keyTypeId = "fact:bool";
        [SerializeField] private FactPersistence persistence = FactPersistence.Transient;

        public string StableId => stableId;
        public string DisplayName { get => displayName; set => displayName = value ?? string.Empty; }
        public string Group { get => group; set => group = value ?? string.Empty; }
        public string Description { get => description; set => description = value ?? string.Empty; }
        public string KeyTypeId { get => keyTypeId; set => keyTypeId = string.IsNullOrWhiteSpace(value) ? "fact:bool" : value; }
        public FactPersistence Persistence { get => persistence; set => persistence = value; }

        public AliveKeyEntry() { }

        public AliveKeyEntry(
            string stableId,
            string displayName,
            string keyTypeId,
            string group = "General",
            string description = "",
            FactPersistence persistence = FactPersistence.Transient)
        {
            this.stableId = stableId;
            this.displayName = displayName;
            this.keyTypeId = string.IsNullOrWhiteSpace(keyTypeId) ? "fact:bool" : keyTypeId;
            this.group = group;
            this.description = description;
            this.persistence = persistence;
        }

        internal void EnsureStableId(string domainPrefix)
        {
            if (string.IsNullOrWhiteSpace(stableId))
            {
                string slug = SanitizeSlug(displayName);
                string suffix = Guid.NewGuid().ToString("N").Substring(0, 6);
                string prefix = SanitizeSlug(domainPrefix);
                stableId = string.IsNullOrEmpty(prefix) ? $"{slug}_{suffix}" : $"{prefix}.{slug}_{suffix}";
            }
        }

        private static string SanitizeSlug(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "key";
            var chars = new char[raw.Length];
            int len = 0;
            for (int i = 0; i < raw.Length; i++)
            {
                char c = char.ToLowerInvariant(raw[i]);
                if ((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '_')
                {
                    chars[len++] = c;
                }
                else if (c == ' ' || c == '-' || c == '.')
                {
                    if (len > 0 && chars[len - 1] != '_')
                    {
                        chars[len++] = '_';
                    }
                }
            }

            return len > 0 ? new string(chars, 0, len).Trim('_') : "key";
        }
    }

    /// <summary>
    /// Extensible domain ScriptableObject library of designer-created Alive keys
    /// (any built-in or user-defined KeyTypeId) backed by immutable stableIds.
    /// Renaming DisplayName in the Inspector never breaks Blueprint or Scene references.
    /// </summary>
    [CreateAssetMenu(fileName = "NewAliveKeyLibrary", menuName = "Alive/Key Library", order = 2)]
    public sealed class AliveKeyLibraryAsset : ScriptableObject
    {
        [SerializeField] private string domainName = "Game";
        [SerializeField] private List<AliveKeyEntry> entries = new List<AliveKeyEntry>();

        public string DomainName
        {
            get => string.IsNullOrWhiteSpace(domainName) ? name : domainName;
            set => domainName = value ?? string.Empty;
        }

        public IReadOnlyList<AliveKeyEntry> Entries => entries;

        public AliveKeyEntry? FindByStableId(string? stableId)
        {
            if (string.IsNullOrEmpty(stableId)) return null;
            for (int i = 0; i < entries.Count; i++)
            {
                if (string.Equals(entries[i].StableId, stableId, StringComparison.Ordinal))
                {
                    return entries[i];
                }
            }

            return null;
        }

        public AliveKeyEntry AddEntry(
            string displayName,
            string keyTypeId,
            string group = "General",
            string description = "",
            FactPersistence persistence = FactPersistence.Transient,
            string? explicitStableId = null)
        {
            var entry = new AliveKeyEntry(
                explicitStableId ?? string.Empty,
                string.IsNullOrWhiteSpace(displayName) ? "New Key" : displayName,
                keyTypeId,
                string.IsNullOrWhiteSpace(group) ? "General" : group,
                description,
                persistence);

            entry.EnsureStableId(DomainName);
            entries.Add(entry);
            return entry;
        }

        public bool RemoveEntry(string stableId)
        {
            for (int i = 0; i < entries.Count; i++)
            {
                if (string.Equals(entries[i].StableId, stableId, StringComparison.Ordinal))
                {
                    entries.RemoveAt(i);
                    return true;
                }
            }

            return false;
        }

        private void OnValidate()
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < entries.Count; i++)
            {
                var e = entries[i];
                if (e == null) continue;
                e.EnsureStableId(DomainName);
                if (!seen.Add(e.StableId))
                {
                    var unique = new AliveKeyEntry(string.Empty, e.DisplayName, e.KeyTypeId, e.Group, e.Description, e.Persistence);
                    unique.EnsureStableId(DomainName);
                    entries[i] = unique;
                    seen.Add(unique.StableId);
                }
            }
        }
    }
}
