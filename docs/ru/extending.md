<p align="right"><a href="../en/extending.md">English</a> · <b>Русский</b> · <a href="../../README.ru.md">Главная</a></p>

# Расширение Alive

Все встроенные узлы, условия, типы ключей, Utility-факторы, фильтры EQS и домены навигации в Alive работают через одни и те же публичные контракты. Вам никогда не придётся форкать пакеты или дописывать значения в закрытый центральный `enum`, чтобы добавить игровую логику.

В Unity уже есть генераторы шаблонов для всех частых расширений: **`Assets → Create → Alive → Scripts`**.

---

## 1. Свой узел действия (3 уровня сложности)

Выберите базовый класс под задачу:

### Уровень 1 — Мгновенное действие (1 тик)

Отлично подходит для выстрела, запуска эффекта, анимации или изменения параметра.

```csharp
#nullable enable
using System;
using Alive.Core;
using Alive.Unity;

[Serializable]
[AliveNode("Combat/Fire Weapon", Badge = "FIRE", AccentHex = "#E56B6F", Tooltip = "Делает выстрел из текущего оружия.")]
public sealed class FireWeaponNodeModel : AliveInstantActionNodeModel
{
    public FloatFactRef ammoFact = new FloatFactRef();

    protected override bool Execute(in AliveAgentContext agent, in TickContext tick)
    {
        var weapon = agent.Require<WeaponBridge>();
        if (!weapon.TryFire())
        {
            return false;
        }

        if (ammoFact.IsAssigned)
        {
            agent.Knowledge.BindWrite(ammoFact.ToFactKey()).Set(weapon.RemainingAmmo);
        }

        return true;
    }
}
```

### Уровень 2 — Многокадровое действие (простое)

Наследуйтесь от `AliveSimpleActionNodeModel`, если действие длится несколько кадров (перезарядка, каст способности, интеракция) и не требует сложной оптимизации памяти.

### Уровень 3 — Stateful-действие без GC-аллокаций

Наследуйтесь от `AliveActionNodeModel<TState>` со структурой `struct State`, если узел крутится на сотнях агентов каждый кадр. Alive один раз связывает Capabilities и дескрипторы фактов в `OnBind`, а затем переиспользует `TState` без выделений памяти в `OnEnter / OnTick / OnStop`.

---

## 2. Своё условие

Наследуйтесь от `ConditionNodeModel`, чтобы использовать условие в `Guard`, `While`, `BT Conditional` и переходах `FSM`:

```csharp
#nullable enable
using System;
using Alive.Composition;
using Alive.Core;
using Alive.Unity;
using Alive.Unity.Authoring;

[Serializable]
public sealed class LowAmmoConditionModel : ConditionNodeModel
{
    public FloatFactRef ammoFact = new FloatFactRef();
    public float threshold = 3f;

    public override IConditionDefinition Compile()
    {
        float limit = threshold;
        return Conditions.Fact(ammoFact.ToFactKey(), value => value <= limit);
    }

    public override string GetSummary() => $"{ammoFact.ShortLabel} <= {threshold:0.#}";
}
```

---

## 3. Свой тип факта и поддержка Key Library

Хотите хранить в `AliveKeyLibraryAsset` собственные структуры или ссылки (например, `DamageInfo` или `PatrolRouteRef`) и выбирать их в окне поиска Key Picker?

1. Создайте наследника `AliveKeyRefBase` с атрибутом `[AliveKeyType(...)]`.
2. Создайте парного наследника `AliveFactBinding`.

Оба класса подхватываются через `TypeCache` автоматически — они сразу появятся в `AliveKeyLibraryAsset`, `AliveAgentHost.InitialFacts`, узлах `Set Any Fact` / `Clear Any Fact` и в переопределениях `Sub-Blueprint`. Полный шаблон генерируется в один клик через **`Assets → Create → Alive → Scripts → Fact Type & Binding`**.

---

## 4. Своя Capability и автоисправление в инспекторе

Самый простой способ открыть свой игровой `MonoBehaviour` для ИИ — повесить атрибут **`[AliveCapability]`**. Компонент `AliveAgentHost` найдёт его автоматически на том же GameObject:

```csharp
#nullable enable
using Alive.Unity;
using UnityEngine;

[AliveCapability] // Или [AliveCapability(typeof(IWeaponCapability))] для регистрации по интерфейсу
public sealed class WeaponBridge : MonoBehaviour
{
    public int RemainingAmmo { get; private set; } = 30;
    public bool TryFire() { if (RemainingAmmo <= 0) return false; RemainingAmmo--; return true; }
}
```

Для более тонкой настройки (регистрации нескольких интерфейсов или добавления своих каналов в `IntentArbitrator`) реализуйте `IAliveCapabilityContributor`.

Если дизайнер поставит `FireWeaponNodeModel` агенту, у которого забыли добавить `WeaponBridge`, **Graph Studio** и **Project Validator** сразу предупредят об этом ещё до запуска игры. А реализовав `IAliveCapabilityAutoFix` в Editor-сборке, вы добавите в инспектор кнопку **Fix Automatically**, которая сама повесит `WeaponBridge` на объект.

---

## 5. Свой домен навигации или Smart Link

- **Свой домен навигации:** реализуйте `INavigationDomain` в чистом C# (или оберните его в наследника `AliveNavDomainProvider` в Unity). Переопределите `DrawGizmos(...)` и `DescribeStats(...)` — и Scene View, и инспектор `AliveNavigationWorldComponent` начнут отображать ваш домен автоматически.
- **Свой Smart Traversal Link:** реализуйте `INavigationLink` (или создайте заготовку через **`Assets → Create → Alive → Scripts → Smart Traversal Link`**) для зиплайнов, телепортов, лестниц или закрытых дверей, где сам переход выполняется как любая активность Alive, а стоимость динамически меняется под каждого агента.

---

## 6. Кастомные вьюхи, инспекторы и 3D-гизмо

Все расширения редактора автоматически находятся через `TypeCache`:
- `IAliveNodeDescriptor` — настройка внешнего вида карточки и портов узла в Graph Studio.
- `IAliveNodeInspectorRenderer` — свой UI Toolkit инспектор для узла (как `UtilityInspectorRenderer` с графиками кривых).
- `IAliveExternalAssetPortal` — кнопка **`Open Asset ↗`** и переход по двойному клику к любому внешнему ассету.
- `IAliveInstanceGizmoRenderer` — кастомные 3D-гизмо в Scene View (конусы зрения, тепловые карты EQS, зоны атаки) для активных узлов.
- `IAliveTraceFormatter` — красивое форматирование собственных записей трассы в Live Debugger и Visual Logger.
