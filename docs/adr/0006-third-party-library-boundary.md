---
status: accepted
---

# ADR-0006: Граница сторонних библиотек (`R3`, `Newtonsoft.Json`, `MemoryPack`, `UniTask`, `VContainer`)

Чтобы не писать велосипеды там, где в `.NET`/Unity-экосистеме уже есть зрелые индустриальные решения, мы разрешаем прямые зависимости на проверенные библиотеки, но строго по границе чистого `.NET` и Unity-слоя:
- **`R3`** (чистый `.NET Standard 2.1`) разрешён прямо в `Alive.Core` для ленивой реактивности `Knowledge`, `Signals` и `Trace`.
- **`Newtonsoft.Json`** и **`MemoryPack`** (чистый `.NET`) живут в отдельных заменяемых пакетах `Alive.Serialization.Json` и `Alive.Serialization.MemoryPack` за общими швами `IBlueprintSerializer` / `ISnapshotCodec`.
- **`UniTask`** и **`VContainer`** (Unity-специфичные) живут строго в отдельных адаптер-пакетах `Alive.Async.UniTask` и `Alive.DI.VContainer` поверх `Alive.Core`.

## Considered Options

- **Zero external dependencies во всех пакетах**: требует писать собственный реактивный слой, JSON/бинарные сериализаторы и async-обёртки.
- **Разрешить `UniTask` и `VContainer` прямо в `Alive.Core`**: прибивает ядро к `UnityEngine.PlayerLoop` и одному DI-контейнеру, лишая пользователей возможности запускать ядро на чистом `.NET` или заменить DI на `Zenject`/`Reflex`.

## Consequences

- `Alive.Core` сохраняет полную независимость от Unity и запускается в чистом `.NET` без эмуляции `PlayerLoop`.
- Любой сериализатор, DI-адаптер или async-слой в проекте можно удалить и заменить собственным без форка `Alive.Core`.
