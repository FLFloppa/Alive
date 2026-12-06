---
status: accepted
---

# ADR-0001: Чистое C#-ядро (`Alive.Core`) и Unity как равноправный адаптер

Мы выносим `Alive.Core` и все платформенно-независимые модули ИИ в чистый `.NET Standard 2.1` (C# 9.0) без зависимости от `UnityEngine`, а интеграцию с Unity (`MonoBehaviour`, `ScriptableObject`, `NavMesh`, `Physics`, `Inspector`, `Gizmos`) строим в отдельных адаптер-пакетах (`Alive.Unity.*`) исключительно поверх публичных контрактов ядра. Это позволяет тестировать сложные ИИ-сценарии в чистом `.NET` за миллисекунды, запускать тот же ИИ на выделенных серверах и с первого дня гарантирует, что даже сам движок не обладает скрытыми привилегиями внутри ядра.

## Considered Options

- **Unity-native Core** (прямая опора ядра на `ScriptableObject`, `UnityEngine.Vector3`, `MonoBehaviour`): короче путь к Inspector на старте, но жёстко привязывает всю логику ИИ к жизненному циклу Unity, замедляет тесты и мешает серверному/headless использованию.
- **DOTS / Burst-first архитектура**: даёт максимальный масштаб толпы (десятки тысяч агентов), но ломает свободную полиморфную композицию парадигм, пользовательские C#-модули и асинхронную интеграцию с LLM.

## Consequences

- `Alive.Core` не содержит типов пространства (`Vector3`, `Transform`) — пространственные модули вроде `Alive.SpatialQuery` остаются дженериками (`TPoint`), а Unity-адаптеры подключают `UnityEngine.Vector3`.
- Для Unity Inspector требуется тонкий слой DTO-обёрток (`AliveBlueprintAsset` с `[SerializeReference]`), который компилируется в те же неизменяемые `IActivityDefinition`.
