#nullable enable
using System.Runtime.CompilerServices;

// Extensible Extensibility Invariant:
// ONLY Alive.Core.Tests may access internals of Alive.Core.
// Official ecosystem modules (Composition, FSM, BehaviorTree, Utility, GOAP, LLM, Intents, Unity)
// MUST strictly use public contracts on equal terms with user code.
[assembly: InternalsVisibleTo("Alive.Core.Tests")]
