---
status: accepted
---

# ADR-0005: Синхронное ядро с явным временем + `WakeHint` + потокобезопасный `AsyncInbox`

Горячий путь `Alive.Core` остаётся синхронным, детерминированным и zero-alloc: время (`SimulationTime`) и случайность (`IRandomSource`) передаются явно, а спящие агенты сообщают планировщику `WakeHint` (`Immediate`, `AtTime`, `UntilSignal`). Длительные асинхронные операции (LLM-запросы, сеть, фоновое планирование GOAP) никогда не блокируют тик и не мутируют агента из фонового потока — они работают с привязанным `CancellationToken` и приземляют результаты через lock-free `IAsyncInbox` в начале следующего шага `AgentRuntime.Step()`.

## Considered Options

- **Async-first ядро (`async ValueTask` / `UniTask` в контракте каждого узла)**: удобнее для линейных скриптов, но усложняет zero-GC hot path, детерминированный `TimeScale`, AI LOD, Save/Load-снапшоты и жёстко привязывает ядро к конкретной async-библиотеке.
- **Чисто синхронный `Tick(dt)` без `WakeHint` и `IAsyncInbox`**: заставляет каждый LLM/фоновый модуль изобретать собственную синхронизацию потоков и не позволяет планировщику пропускать спящих агентов.

## Consequences

- `AgentRuntime.Step()` гарантирует однопоточный доступ ко всему `KnowledgeScope` и дереву `ActivityInstance`, полностью исключая гонки данных при работе с LLM и фоновыми потоками.
- Любители `async/await` получают полноценный `UniTaskActivityInstance` в пакете `Alive.Async.UniTask` (или `Task`-адаптер в чистом `.NET`), работающий наравне со всеми остальными активностями.
