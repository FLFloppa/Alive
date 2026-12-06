# Сквозные сценарии композиции (Simple → AAA + LLM)

Эти четыре сценария служат **проверкой контрактов на практике**: они показывают, как одна и та же архитектура `Alive` масштабируется от простейшего врага без лишних слоёв до AAA-ИИ с отрядным директором, расписанием дня, EQS, многоканальным телом и асинхронным LLM — и доказывают нулевые привилегии штатных модулей.

---

## Сценарий 1. «Ходить по кругу и постоянно бить» (Нулевой налог на простоту)

**Требования**: никакого Blackboard, никакого DI, никакого арбитра каналов, никакого Scheduler. Только `Alive.Core` + `Alive.Composition` + 2 узкие capability игры.

```csharp
// 1. Узкие порты, принадлежащие игре (Alive.Core о них ничего не знает)
public interface ICircleMover { void MoveAlongCircle(float angularSpeed, float deltaSeconds); }
public interface IMeleeStriker { bool TryStrike(); }

// 2. Две маленькие переиспользуемые частицы
public sealed class WalkCircleActivity : IActivityDefinition
{
    public NodeId Id { get; }
    private readonly float _speed;
    public WalkCircleActivity(NodeId id, float speed) => (Id, _speed) = (id, speed);

    public IActivityInstance Bind(IBindContext ctx)
    {
        var mover = ctx.Capabilities.Require<ICircleMover>(); // проверка 1 раз на Bind!
        return new Instance(ctx.CurrentPath, mover, _speed);
    }

    private sealed class Instance : ActivityInstanceBase
    {
        private readonly ICircleMover _mover;
        private readonly float _speed;
        public Instance(NodePath path, ICircleMover mover, float speed) : base(path)
            => (_mover, _speed) = (mover, speed);

        protected override ActivityStatus OnTick(in TickContext tick)
        {
            _mover.MoveAlongCircle(_speed, tick.Time.DeltaSeconds);
            return ActivityStatus.Running;
        }
    }
}

public sealed class PeriodicStrikeActivity : IActivityDefinition
{
    // ... биндит IMeleeStriker, бьёт и возвращает Succeeded
}

// 3. Композиция за 6 строк
var dummyBlueprint = AliveCompose.Parallel("root", ParallelCompletionPolicy.NeverComplete,
    new WalkCircleActivity("walk", angularSpeed: 1.5f),
    AliveCompose.RepeatForever("attack_loop",
        AliveCompose.Sequence("strike_cycle",
            new PeriodicStrikeActivity("strike"),
            AliveCompose.Delay("cooldown", seconds: 0.8f))));

// 4. Запуск (в MonoBehaviour.Update или в чистом .NET тесте)
var agent = AgentRuntime.Create(new AgentBuildOptions(dummyBlueprint)
    .WithCapability<ICircleMover>(enemyMover)
    .WithCapability<IMeleeStriker>(enemyWeapon));

agent.Step(new SimulationTime(elapsed, deltaTime, tickIndex));
```

**Что доказано**: простой ИИ не платит ни строкой кода за наличие в экосистеме Utility, GOAP, LLM, Intents или SmartObjects.

---

## Сценарий 2. Гетерогенная вложенность: Utility → HFSM → Behaviour Tree + Непрерываемый Commit

**Ситуация**: враг-охотник. Наверху **Utility AI** выбирает макро-режим (`Rest`, `Patrol`, `Hunt`). Внутри `Hunt` работает **HFSM** (`Investigate` → `Combat` → `Retreat`). Внутри состояния `Combat` работает **Behaviour Tree**, один из листьев которого — **прыжок-выпад (`LeapAttack`) с непрерываемым окном (`Commit`)**.

```csharp
// Лист BT с непрерываемым окном прыжка (уважает RequestStop -> Stopping, но рвётся на ForceAbort)
public sealed class LeapAttackInstance : ActivityInstanceBase
{
    private bool _inMidAir;

    protected override ActivityStatus OnRequestStop(in TickContext tick, OutcomeTag reason)
    {
        // Если уже в воздухе — нельзя оборвать посреди прыжка (иначе зависнет над пропастью).
        // Переходим в Stopping, доигрываем приземление и чисто выходим.
        return _inMidAir ? ActivityStatus.Stopping : ActivityStatus.Completed(ActivityOutcome.Stopped(reason));
    }

    protected override ActivityStatus OnTick(in TickContext tick)
    {
        StepLeapPhysics(tick.Time.DeltaSeconds, out bool landed);
        if (landed)
        {
            _inMidAir = false;
            return Phase == ActivityPhase.Stopping
                ? ActivityStatus.Completed(ActivityOutcome.Stopped())
                : ActivityStatus.Completed(ActivityOutcome.Succeeded());
        }
        return Phase == ActivityPhase.Stopping ? ActivityStatus.Stopping : ActivityStatus.Running;
    }

    protected override void OnForceAbort(in TickContext tick, OutcomeTag reason)
    {
        // Смерть / стан в воздухе — немедленный обрыв, отмена анимации и передача в ragdoll
        _inMidAir = false;
        _animator.CancelLeapImmediately();
    }
}

// Сборка вложенных парадигм — ни одна парадигма не знает о типе соседа!
var combatBt = Bt.Selector("combat_bt",
    Bt.Sequence("leap_branch",
        Bt.Condition("in_leap_range", CombatFacts.DistanceToTarget, d => d is > 3f and < 8f),
        new LeapAttackDefinition("leap_attack")),
    Bt.Sequence("melee_branch",
        new MoveToTargetDefinition("chase"),
        new SwingWeaponDefinition("swing")));

var huntFsm = Fsm.Machine("hunt_fsm", initialState: "investigate")
    .State("investigate", new SearchLastKnownPosDefinition("search"))
    .State("combat", combatBt)                       // ← BT внутри состояния FSM!
    .State("retreat", new FleeToCoverDefinition("flee"))
    .Transition("investigate", "combat", OnSignal(PerceptionSignals.TargetSpotted))
    .Transition("combat", "retreat", WhenFact(AgentFacts.HealthRatio, hp => hp < 0.2f))
    .Transition("combat", "investigate", OnSignal(PerceptionSignals.TargetLost))
    .Build();

var hunterBrain = Utility.Selector("hunter_root")
    .Option("patrol", score: Constant(0.25f), activity: new PatrolRouteDefinition("patrol"))
    .Option("hunt",   score: ThreatConsideration(CombatFacts.ThreatLevel), inertia: 0.15f, activity: huntFsm) // ← FSM внутри Utility!
    .Option("rest",   score: FatigueConsideration(AgentFacts.Fatigue), activity: new RestDefinition("rest"))
    .Build();
```

**Что происходит в рантайме**:
1. Охотник в состоянии `Combat` начинает `LeapAttack` (`_inMidAir = true`).
2. В этот момент его HP падает до 18% — у `hunt_fsm` срабатывает переход `combat → retreat`.
3. `hunt_fsm` вызывает `combatBt.RequestStop()` → `combatBt` пробрасывает `RequestStop` в `LeapAttackInstance` → `LeapAttackInstance` возвращает `Stopping`.
4. `hunt_fsm` **не ломает анимацию**, ждёт 0.25с до приземления (`Completed(Stopped)`), и в тот же кадр чисто входит в `retreat`!
5. А если прямо в полёте охотника оглушает удар молота — внешний слой рефлексов зовёт `ForceAbort()`, и вся цепочка `hunterBrain → huntFsm → combatBt → LeapAttack` освобождает ресурсы мгновенно за 1 кадр!

---

## Сценарий 3. Полный AAA-агент: Расписание + Smart Objects + Отряд-директор + EQS + Многоканальное тело + Асинхронный LLM

### 3.1 Каналы тела и политики арбитрации (`Alive.Intents`)

```csharp
public static class HumanoidChannels
{
    public static readonly ChannelKey<MoveIntent> Locomotion = new("humanoid.locomotion");
    public static readonly ChannelKey<AimIntent>  UpperBody  = new("humanoid.upper_body");
    public static readonly ChannelKey<LookIntent> Look       = new("humanoid.look");
    public static readonly ChannelKey<SpeechIntent> Speech   = new("humanoid.speech");
}

// При сборке агента каждый канал получает свою заменяемую политику:
var arbitrator = new IntentArbitratorBuilder()
    .Channel(HumanoidChannels.Locomotion, new ExclusiveLeaseOrPriorityPolicy<MoveIntent>(), navMeshActuator)
    .Channel(HumanoidChannels.UpperBody,  new HighestPriorityPolicy<AimIntent>(), weaponActuator)
    .Channel(HumanoidChannels.Look,       new WeightedBlendPolicy<LookIntent>(lookBlender), headIkActuator)
    .Channel(HumanoidChannels.Speech,     new QueueArbitrationPolicy<SpeechIntent>(), voiceActuator)
    .Build();
```

### 3.2 Виртуальный агент-командир отряда (`Alive.Coordination`)

```csharp
// Отряд — это такой же AgentRuntime без телесных Capabilities!
var squadScope = worldScope.CreateChild("squad_alpha");
var tokenPools = new TokenPoolSet()
    .Add(CombatTokens.MeleeAttack, capacity: 2)
    .Add(CombatTokens.Flank,       capacity: 1)
    .Add(CombatTokens.Grenade,     capacity: 1, cooldownSeconds: 8f);

var squadDirector = AgentRuntime.Create(new AgentBuildOptions(squadTacticsUtilityAndFsm)
    .WithKnowledgeScope(squadScope)
    .WithCapability(tokenPools)
    .WithCapability(squadMemberDirectory));
```

### 3.3 Многослойная сборка бойца (System 1 + System 2 + Smart Objects + EQS)

```csharp
var guardScope = squadScope.CreateChild("guard_07"); // наследует факты отряда и мира!

// Слой 1 (Сенсоры — параллельно, обновляют PerceptionMemory и KnowledgeScope)
var perceptionLayer = AliveCompose.Parallel("perception", ParallelCompletionPolicy.NeverComplete,
    new VisionSensorDefinition("vision"),
    new HearingSensorDefinition("hearing"));

// Слой 2 (Рефлексы — высший приоритет, перебивает Locomotion/UpperBody на 60 Гц)
var reflexLayer = AliveCompose.LayeredStack("reflexes",
    Layer.When(OnSignalOrFact(DangerFacts.IncomingGrenade), new DiveFromGrenadeDefinition("dive_grenade", priority: 100, lease: true)),
    Layer.When(FactTrue(CombatFacts.UnderSuppressiveFire),  new FlinchAndDuckDefinition("flinch", priority: 80)));

// Слой 3 (Основная деятельность: Расписание дня с SmartObjects <-> Тактический бой с EQS и Токенами)
var dailyRoutine = Utility.Selector("daily_routine")
    .Option("sleep",  score: NightAndFatigueCurve(), activity: new UseSmartObjectByTagDefinition("use_bed",   SmartTags.Bed))
    .Option("forge",  score: WorkHoursCurve(),       activity: new UseSmartObjectByTagDefinition("use_anvil", SmartTags.Workstation))
    .Option("patrol", score: DutyHoursCurve(),       activity: new PatrolRouteDefinition("city_patrol"))
    .Build();

var tacticalCombat = Bt.Selector("tactical_combat",
    // Фланкинг доступен только если удалось захватить токен Flank (Lease автоосвободится при выходе/смерти!)
    Bt.Sequence("flank_attack",
        new AcquireTokenScopeDefinition("claim_flank_token", CombatTokens.Flank,
            Bt.Sequence("execute_flank",
                new SpatialQueryDefinition<WorldPoint>("find_flank_spot",
                    generator: navMeshRingGenerator,
                    filters:   new[] { hasPathFilter, noGrenadesFilter },
                    scorers:   new[] { outOfTargetFovScorer, coverHeightScorer },
                    outputFact: TacticalFacts.SelectedMovePoint),
                new MoveToFactPointDefinition("move_flank", TacticalFacts.SelectedMovePoint, priority: 40),
                new FireAtTargetDefinition("shoot_flank", priority: 50)))),
    // Иначе — найти укрытие через EQS и подавлять огнём
    new TakeCoverAndSuppressDefinition("cover_suppress"));

var mainBehavior = AliveCompose.LayeredStack("main_behavior",
    Layer.When(FactPresent(CombatFacts.PrimaryTarget), tacticalCombat),
    Layer.Default(dailyRoutine));

// Слой 4 (System 2 — Асинхронный LLM-мозг, НЕ блокирующий 60 Гц бой!)
// Думает 1–3 секунды в фоне через IAsyncInbox + UniTask/Task, с CancellationToken на смерть/аборт.
// Имеет право менять тактическую директиву в Knowledge и ставить живые реплики в Speech Queue.
var llmCognitionLayer = new LlmCognitionDefinition("llm_mind",
    trigger: LlmTriggers.OnSignal(DialogueSignals.PlayerSpoke)
        .OrEverySeconds(6f, onlyWhen: FactChanged(CombatFacts.SquadSituationEpoch)),
    projector: new CompactGuardContextProjector(), // отдаёт только компактный JSON нужных фактов
    stalenessGuard: new EpochStalenessGuard(CombatFacts.InCombat),
    tools: new IAgentTool[]
    {
        new SayLineTool(HumanoidChannels.Speech),               // ставит реплику в Queue (не обрывает текущую)
        new SetTacticalDirectiveTool(TacticalFacts.LlmDirective), // например: "HoldPosition" / "CallReinforcements"
        new ProposeSurrenderActivityTool()                      // может запустить динамическую ActivityDefinition
    });

// Итоговый корень агента — всё в одном Parallel!
var guardRoot = AliveCompose.Parallel("guard_root", ParallelCompletionPolicy.NeverComplete,
    perceptionLayer,
    reflexLayer,
    mainBehavior,
    llmCognitionLayer);
```

**Что происходит в один и тот же кадр**:
- Боец **бежит** к точке фланга (`HumanoidChannels.Locomotion`, prio 40), **стреляет** на ходу (`HumanoidChannels.UpperBody`, prio 50), **поглядывает** то на врага, то на шум (`HumanoidChannels.Look`, `WeightedBlend`) и **произносит** реплику, сгенерированную LLM секунду назад (`HumanoidChannels.Speech`, `Queue`).
- Внезапно рядом падает граната → `reflexLayer` за 1 кадр перехватывает `Locomotion` с `priority: 100, lease: true` → боец прыгает в сторону, не дожидаясь ответа очередного запроса LLM.
- Если бойца убивают → `agent.ForceAbort()` в одном кадре отменяет HTTP-запрос LLM (`CancellationToken`), мгновенно возвращает `CombatTokens.Flank` обратно в пул отряда и освобождает бронь `ReservationLease` у кровати/верстака!

---

## Сценарий 4. Zero-Privilege Test (Подключение принципиально новой парадигмы из пользовательского проекта)

Предположим, через год разработчик в своей игре хочет добавить **нейросетевой контроллер на ONNX (`RLPolicy`)** — парадигму, о которой авторы Alive вообще не думали:

1. В своём проекте он создаёт сборку `MyGame.Alive.Onnx` (ссылается только на `Alive.Core` и `Alive.Intents`).
2. Реализует:
   - `OnnxPolicyDefinition : IActivityDefinition` (хранит путь к модели и список `IFactKey` входных фич);
   - `OnnxPolicyInstance : ActivityInstanceBase, ISnapshotable, IDiagnosticInspectable`:
     - на `Bind` резолвит `FactReader<float>` и `IIntentWriter<MoveIntent>`;
     - в `Tick` запускает инференс в фоновом потоке и приземляет тензор через `IAsyncInbox`;
     - пишет `OnnxInferenceTracePayload : ITracePayload` в `ITraceSink`;
   - `OnnxModule : IAliveModule` — регистрирует `"mygame.onnx.policy"` в `IAliveCatalogBuilder` (теперь его можно сериализовать в JSON/Inspector, вставлять внутрь состояний `Alive.FSM`, веток `Alive.BehaviorTree` и опций `Alive.Utility`!).
3. **Количество изменённых файлов в `Alive.Core` и всех стандартных пакетах Alive**: **0**.
