#nullable enable
using System;
using Alive.Coordination;
using Alive.GOAP;
using Alive.SmartObjects;

namespace Alive.Unity.Authoring
{
    /// <summary>
    /// Module-owned key references contributed on equal footing via [AliveKeyType] —
    /// com.alive.unity has zero knowledge of SmartObjects, Coordination, or GOAP!
    /// </summary>
    [Serializable]
    [AliveKeyType(TypeId, DisplayName = "Smart Tag", Badge = "TAG", Category = "World", AccentHex = "#F29447")]
    public sealed class SmartTagRef : AliveKeyRefBase
    {
        public const string TypeId = "smartobjects:tag";
        public override string ExpectedKeyTypeId => TypeId;
        public override Type? RuntimeKeyType => typeof(SmartTag);
        public SmartTag ToSmartTag() => new SmartTag(RequireKeyId("SmartTag"));
    }

    [Serializable]
    [AliveKeyType(TypeId, DisplayName = "Squad Token", Badge = "TOKEN", Category = "Coordination", AccentHex = "#4DE6C7")]
    public sealed class TokenRef : AliveKeyRefBase
    {
        public const string TypeId = "coordination:token";
        public override string ExpectedKeyTypeId => TypeId;
        public override Type? RuntimeKeyType => typeof(TokenKey);
        public TokenKey ToTokenKey() => new TokenKey(RequireKeyId("Token"));
    }

    [Serializable]
    [AliveKeyType(TypeId, DisplayName = "Squad Role", Badge = "ROLE", Category = "Coordination", AccentHex = "#73B3FF")]
    public sealed class RoleRef : AliveKeyRefBase
    {
        public const string TypeId = "coordination:role";
        public override string ExpectedKeyTypeId => TypeId;
        public override Type? RuntimeKeyType => typeof(RoleKey);
        public RoleKey ToRoleKey() => new RoleKey(RequireKeyId("Role"));
    }

    [Serializable]
    [AliveKeyType(TypeId, DisplayName = "GOAP World Atom", Badge = "ATOM", Category = "Planning", AccentHex = "#FFB859")]
    public sealed class WorldAtomRef : AliveKeyRefBase
    {
        public const string TypeId = "goap:atom";
        public override string ExpectedKeyTypeId => TypeId;
        public override Type? RuntimeKeyType => typeof(WorldAtomKey);
        public WorldAtomKey ToWorldAtomKey() => new WorldAtomKey(RequireKeyId("WorldAtom"));
    }
}
