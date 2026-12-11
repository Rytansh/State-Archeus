# Event interception and replacement attempts

An `ActionAttemptStarted`, `DamageRequested`, or `EffectApplicationRequested` can be interrupted before its first ordinary behaviour runs. `InterceptionPolicy.Scope` opts event types into this boundary. Committed events such as `ActionPerformed`, `DamageApplied`, and `InterruptionOccurred` proceed directly to their ordinary phases.

## Authoring in the Unity Inspector

The example assets are registered in the `ContentDefinitionAuthoring` registry in `GameConfig`. To use the example, add `KarathosInterception` to the desired **Character Definition → Behaviour IDs**. Configure the character’s Supercharged Attack binding with energy cost **5**. The built-in Supercharged Attack also costs 5. The sample is available to the roster as an authored behaviour.

To author another passive, create a **Definition → Behaviour**, then create **Definition → Ability Program** assets for its triggers. Add the assets to the registry, enter each program’s ID in the corresponding trigger’s **VM Program ID**, and assign the behaviour ID to its owner. A behaviour with just the first trigger below can interrupt without scheduling another action. A second trigger can run any ordinary program in response to a successful interruption.

| Trigger in the example | Event, phase and owner | Conditions in the Inspector | VM program |
| --- | --- | --- | --- |
| 0. Attempt interruption | `ActionAttemptStarted`, `Interception`, `Any` | `SourceIsOtherAlly`. `ActionTypeEquals` with Reference ID 2. `EnergyAtLeast` with Target Self and Value 5. `CanAttemptAutomaticAction` with Reference ID 2. | `InterruptAttempt` |
| 1. Queue the winner’s attack | `InterruptionOccurred`, `PostResolution`, `Source` | `FromInterceptionTrigger` with Reference ID 0 | `InsertSuperchargedAttack` |
| 2. Grant Attention | `ActionAttemptStarted`, `PostResolution`, `Source` | `FromInterruptionResponse` with Reference ID 1. `ActionTypeEquals` with Reference ID 2. | `GainAttention` |

Trigger references are zero-based indices in the same behaviour registration. Update the references if you reorder its triggers. `SuperchargedAttack` has action type value 2. The winning behaviour and response identities travel with the queued action so another passive on the same character can independently request the same action type.

**InterruptAttempt** submits the exclusive decision for the scope selected by its trigger. A conditional branch to `End` can decline.

```text
TryInterrupt
End
```

**InsertSuperchargedAttack** uses the original target and the winner’s first authored binding for the requested type. The new action carries the interrupted source for `PushInheritedStat` and receives its own execution ID when dispatched.

```text
RequestActionControl InsertNext SuperchargedAttack
End
```

**GainAttention** selects Self and executes the three instructions below four times. `Attention` uses the existing `AddInstance` stacking rule. Each application produces a strength-1 stack with five remaining turns. Existing effect-duration processing expires the stacks.

```text
PushConst 5
PushConst 1
ApplyEffect Attention
```

| Result of the interaction | Ally energy spent | Winner energy spent | Attention gained |
| --- | ---: | ---: | ---: |
| Replacement performs | 0 | 5 | 4 stacks |
| Replacement is interrupted | 0 | 0 | 0 |
| A lead or automatic-action restriction prevents the replacement from performing | 0 | 0 | 4 stacks |
| Another character wins the original interruption | 0 | 0 from this passive | 0 from this passive |

A restricted replacement still enters the queue as an attempt. It can itself be interrupted. If it survives, authorization records `Restricted`, leaves energy intact, and allows its attempt’s PostResolution behaviours to settle. Only an authorized attack emits `ActionPerformed`. Invalid actors, missing bindings, insufficient energy and invalid targets fail ordinary validation.

## Simulation semantics

- **Arbitration.** The scheduler collects eligible triggers and snapshots effective Initiative through `StatResolver`, including active effect modifiers. Highest Initiative goes first. Ties use ascending card runtime ID, behaviour registration and trigger index. One trigger matching multiple targets of the same operation uses deterministic emission order. Ordinary pre/post behaviour priority retains its existing role.
- **Candidate execution.** The existing interpreter runs with an explicit opcode allowlist before operation, hit or result-group allocation. It can read state, read event values, select deterministic targets, calculate and branch. A decision returns synchronously to the scheduler. Only the first accepted request commits an interruption. Typed atomic replacement still validates the replacement before accepting. The baker promotes legacy attempt PreResolution programs containing an exclusive current-action control and validates them against the same allowlist.
- **Scope and settlement.** An action gate settles before any dependent state, damage, effects, queue mutations or child contexts can be produced. A multi-target VM instruction shares one operation ID. All its target requests arbitrate together before the first target commits. Cancellation releases a VM waiting on that operation and ends its dependent instruction tail. Separately scheduled operations in the enclosing action continue.
- **Committed outcome.** `InterruptionOccurred.Source` is the winner and `Target` is the interrupted event’s target. The payload retains the original event type and frame, original source, action source and target, operation and action metadata, and winning behaviour and trigger. `ParentFrameID` records what produced the outcome. Its validity parent and live action/operation metadata come from the enclosing scope. Responses can filter with `InterruptedEventTypeEquals` and the interrupted-source and target condition selectors.
- **Control requests.** Each event frame counts its deferred PostResolution requests and yields its place while they or their VM continuations are pending. Its controls flush once at the phase boundary. Frame-zero input controls retain their existing processing boundary. Armed interrupts use the same Initiative arbitration. Armed Extra Actions and Extra Turns require the original attempt to survive.
- **Suppression.** A `SuppressedReaction` buffer entry selects an owner, event type and ordinary phase through the buffer’s owning entity and its two fields. It suppresses that owner’s matching behaviour work. The originating resolver and other owners’ reactions remain eligible.
- **Limits and snapshots.** Candidates share the event execution budget and the VM step cap. Replacements use the existing control and dispatch limits. The action queue, provenance, control counters and suppression rules are ordinary snapshot data. Frame lists, cancelled-operation IDs and continuations live only during an event drain. Stage-boundary snapshot restoration rebuilds them on replay.

## Code and verification

| Subsystem | Implementation |
| --- | --- |
| Event lifecycle, arbitration and causal settlement | `EventFrame`, `InterceptionPolicy`, the two partial `BattleEventProcessingSystem` files, `BattleEventEmitter` and `InterruptionPayload` |
| Trigger selection, effective Initiative and restricted VM | `TriggerCollector`, `BehaviourConditionEvaluator`, `StatResolver`, `BehaviourExecutor`, `AbilityOpcodeSemantics` and `AbilityInterpreter` |
| Action validation, costs, lineage and presentation | `ActionQueueService`, `ActionControlVm`, `ActionControlProcessor`, `ActionExecutionSystem`, `ActionResolution` and `BattlePresentationAssemblySystem` |
| Inspector content and baking | `AbilityProgramCompiler`, `ContentDefinitionBaker`, `GameConfig.unity` and the example assets under `Assets/Content/Authoring` |
| Regression coverage | `InterceptionPolicyTests`, `EventInterruptionTests`, `InterceptionTestContent` and the existing scheduling and snapshot suites |

The standalone runner executes the compiler, opcode permissions, arbitration order, lifecycle policy, queue algorithms, snapshot-window and RNG tests. Run it with `dotnet run --project Tools/StageSnapshotValidation/StageSnapshotValidation.csproj`. The Unity Edit Mode suite exercises the actual registered example assets through the production compiler, blob writers, event system and scheduler. Use **Window → General → Test Runner** in an activated Unity **6000.0.23f1** editor to run the Edit Mode and Play Mode suites.

The current restriction policy covers the existing lead and action-eligibility rules. A future restriction can participate in `ActionQueueService.IsRestricted`. To support another interruptible event, select its scope in `InterceptionPolicy` and emit it before its first authoritative mutation. These are the extension points for future mechanics.
