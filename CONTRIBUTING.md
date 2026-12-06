# Contributing to Alive

Thanks for your interest in contributing to Alive! Whether you're fixing a bug, improving documentation, or proposing a new module, here's how to get set up smoothly.

## Repository Layout

- `packages/com.alive.*` — 24 modular UPM packages (17 pure C# `netstandard2.1` packages + 7 Unity/Editor packages).
- `dotnet/` & `Alive.sln` — .NET solution referencing the exact same `.cs` files under `packages/` for fast compilation and headless testing.
- `SandboxUnity/` — Unity `6000.6+` sandbox project containing interactive samples and Unity EditMode/PlayMode test suites.
- `docs/en/` & `docs/ru/` — Bilingual user and developer documentation.

## Running Tests

### Pure .NET tests

```bash
dotnet test Alive.sln -c Release
```

### Unity EditMode & PlayMode tests

Open `SandboxUnity/` in Unity `6000.6+` and run **Test Runner** (`Window → General → Test Runner`) for both:
- `Alive.Unity.EditMode.Tests`
- `Alive.Unity.PlayMode.Tests`

## Coding Conventions

1. **Keep `com.alive.core` pure C# (`netstandard2.1`, C# 9.0)** with zero `UnityEngine` references and no allocations on the hot tick path (`Enter / Tick / Stop`).
2. **Start every `.cs` file with `#nullable enable`** so Unity and .NET compile cleanly without nullable context warnings.
3. **Preserve open extensibility.** Never grant `InternalsVisibleTo` from `Alive.Core` to feature packages, avoid global static registries, and prefer open typed identifiers or polymorphic `[SerializeReference]` / `TypeCache` contracts over closed enums for open domains.
4. **Never break serialization.** If you rename a serialized `[SerializeReference]` authoring class or namespace, keep a Unity `[MovedFrom]` attribute so existing Blueprints stay intact.
5. **Keep docs in sync.** When adding user-facing features, update both `docs/en/` and `docs/ru/`.

## Submitting a Pull Request

1. Fork the repository and create a focused branch.
2. Run `dotnet test Alive.sln -c Release` and, for Unity changes, verify zero compile warnings plus EditMode/PlayMode tests.
3. Keep PR descriptions concise: explain *what* changed, *why*, and how you tested it.
