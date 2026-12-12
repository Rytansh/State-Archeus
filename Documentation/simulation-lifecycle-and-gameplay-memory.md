# Simulation lifecycle and gameplay memory

## Death and resurrection

Current HP can reach zero during execution. Battlefield queries use the enabled state of the character's `Dead` component and field membership. Hits that reach a zero-HP living character still resolve. Their actual HP loss is zero. Each damage fact carries its own HP before and after, and gameplay `DamageApplied` and `DamageReceived` events expose both `DamageFinal` and `HealthLost`.

The event drain records the hit that crossed zero and tracks a boundary for the originating execution. An authorized attack's boundary includes the whole VM, its effects and damage operations, and interruption outcomes that settle those operations. Standalone events get a boundary, and independent post-resolution programs get a boundary of their own. `ReactionTiming.DuringSettlement` keeps a post-resolution trigger inside the originating operation. `AfterExecution` runs one after the originating boundary and its deaths. Defaults treat damage and effect pipeline stages, death decisions, action attempts, resurrection decisions, and interruption outcomes as settlement. Other post-resolution triggers default to independent execution.

Ready death candidates form a batch ordered by stable card runtime ID. Each `DeathRequested` runs pre-resolution prevention and rechecks current HP. For example, an eligible prevention program can select the dying target and run `PushConst 1` followed by `Heal Flat`. `DeathResolved` revalidates and commits, removes the character from field and reserve zones, and clears the lead pointer when applicable. The engine then cancels the character's ordinary pending source events, behaviour requests, VM tails, queued actions, and personal scheduler controls. Frame and operation dependencies are released by the drain. The battle keeps committed facts, damage, and effects. Death cancellations consume any action points already reserved for canceled actions.

Once the batch settles, `EntityKilled` is published for each committed death. The lifecycle payload and the character's death component retain the last lethal crossing, stable victim and responsible-character IDs, original action and operation, granting instance when available, and the battle-wide death ordinal. The responsible character may be absent for environmental damage. A new lethal crossing after a heal supplies its own attribution.

`Revive Flat` and `Revive FractionOfMax` emit `RevivalRequested`. After `RevivalResolved` validates health and placement, the character regains positive HP capped at their current Max HP and emits `EntityRevived`. The original slot is used if available. A character killed outside the field can use the first free attacking-force slot. If the required slot is occupied, revival leaves the character dead. The same entity, stable card ID, last death, and memory survive. Canceled work stays canceled. Ordinary healing applies only to living characters.

The simulation supplies committed death and revival presentation facts plus the authoritative field and health state. Slot conflict alternatives, death-based effect expiration, Authority, and battle outcome policy remain content decisions.

## Behaviour registration and execution

A definition is an immutable baked list of triggers, declarations, and program references. A registration stores its definition index, origin kind and instance, activation state, memory scope, and monotonically assigned order. The owner's stable card ID and that order identify the instance across buffer compaction and snapshot restoration. Interception uses the existing effective Initiative ordering and stable owner, registration, and trigger tie-breaks.

`BehaviourRegistration.Register` returns an order for the new instance. `SetEnabled` retains its memory and changes its execution revision. `Unregister` releases a specific instance, and `UnregisterOrigin` removes grants from a specified provider. Queued requests and continuations resolve the current slot from the stable identity and revision. `Retire` keeps the instance available to the matching terminal trigger until the event drain settles. Effect expiry and the skill expiry API retire their grants and provider scopes together. Replacement instances initialize fresh state.

Set lifecycle eligibility per trigger. `Alive` is the default. `Dead` checks the current owner state at invocation. `Any` permits both. `OwnCommittedDeath` requires an `EntityKilled` event whose target is the owner. It remains eligible if an earlier reaction has revived the owner. Death-authorized invocations keep their permissions through a yield. Apply suppression where a particular reaction should stay dormant.

## Declaring and binding memory

Declare `Memory` on a behaviour, character, skill, or effect. Declare `InvocationMemory` or `ActionMemory` on an ability program. Choose a name, type, default and, for keyed fields, a positive key capacity up to 256. Each invocation supports up to 16 scalar variables. Integer values use signed 64-bit arithmetic. Character, turn, action, and operation identities use lossless IDs. Runtime IDs can use all 64 bits. `PushInt` accepts a signed 32-bit literal. `PushRef` reads stable event and battle identifiers. Numeric arithmetic requires matching types. `ToFloat` converts an integer explicitly. Overflow, division by zero, invalid binding/type, and exhausted capacity fail the instruction. Declared unset values return their defaults.

The baker hashes author-facing names into operands and checks declared local and instance variables against each program that uses them. Runtime bindings are checked against the actual scope schema. Character actions can use a character's `Character` binding. A skill uses its `Skill` binding, and a granted effect behaviour can use its `Effect` binding. `Origin` identifies the provider scope attached to an event, and `Action` is available with an authored action schema. `Instance` denotes the current behaviour's private state and `Local` the current VM invocation's scratch state. Use `GameplayMemoryStore.Create` and `Bind` for another explicit relationship, such as a transformation or a summon contributing to a shared owner tally. `Unbind` ends that relationship, while disposing a scope also removes its bindings.

Battle-owned ECS buffers store sparse overrides, declarations, scopes, and bindings. Missing keyed entries use the declaration default and do not allocate. Multiple keyed fields with the same character key form a record. `NextKey` visits identities in ascending unsigned order, with zero as the first cursor and end sentinel. Memory refers to cards by stable identity. `SelectReference` resolves that identity against the current battle, and subsequent gameplay instructions validate the target for their own operation. To preserve a historical stat, select the reference, read `PushTargetStat` with its `StatType` ordinal, and store the numeric result.

`LoadMemory`, `StoreMemory`, and `ResetMemory` take a binding, name, and type. `LoadKeyed`, `StoreKeyed`, `HasKey`, `RemoveKey`, `NextKey`, and `ClearKeys` take the same operands. Push the character key before a keyed access. For a keyed store push the value after the key. `ClearKeys` clears a single declared keyed field. For a structured record, remove each field that participates in the record.

Memory comparisons and key-existence conditions read these same schemas. They are checked when collecting and again before execution, so two queued requests cannot both spend a synchronously consumed final charge. A program that yields while attempting an operation can use `PushOperationSucceeded` after resumption to decide whether to consume a charge. The result means at least one target of the last VM operation entered its commit path. Interception can read memory and evaluate typed values under the existing read-only opcode policy. It cannot write or insert records.

Settlement-safe snapshots capture alive/dead state, battlefield membership, stable registration and memory counters, scopes, values, and bindings. Invocation and action data settle before a stage snapshot. The snapshot encoder captures these types through the existing ECS catalog. Battle destruction disposes the battle-owned buffers. Runtime scans are linear within the battle's buffers. Capacity bounds memory per keyed field without requiring a fixed allocation for every registration.

## Authoring examples

### Once per turn and once per ally

For a once-per-turn passive, declare a boolean `Used` with a false default. A `TurnStarted` program runs `ResetMemory Instance Used Boolean`. Another trigger uses `MemoryCompare` to require false and stores true when it consumes the activation. Use `ActiveTurnIsAlly` for a reset on an ally's turn. The turn event carries the authoritative turn and side. An Extra Action does not produce another turn start.

For a per-ally limit, declare `DispelCount` as an integer keyed field, with zero as its default. Use `MemoryKeyCompare` on the target to require a count below the limit. The following increments the selected record.

```text
PushRef Target
PushRef Target
LoadKeyed Instance DispelCount Integer
PushInt 1
Add
StoreKeyed Instance DispelCount Integer
End
```

### Tallies and deferred records

On `DamageReceived`, use `PushEventValue HealthLost` to accumulate actual HP loss in a float. During `ActionCompleted`, `PushActionTotal HealthLost` reads the sum for the whole action. `PushActionTargetTotal HealthLost` consumes a character reference to read that target's share. `PushActionTotal TargetsHit` returns the count of unique targets. To spend a threshold while keeping overflow, subtract the threshold before storing. To clear the whole tally, use `ResetMemory`.

For a pending heal, declare keyed `PendingHealing Float` and `QueuedTurn Turn`. Store the amount and `PushRef Turn` under the affected character. A later matching action can look up its source key, apply the heal, and remove the record. For next-ally-turn activation, use `TurnStarted` with `ActiveTurnIsAlly`, iterate keys with `NextKey`, then consume entries whose queued turn is earlier than the incoming turn. `SelectReference` targets a remembered character. Extra Turns follow the engine's existing turn-flow events.

For a shared tally, declare `AttackTally` on a character and access `LoadMemory Character AttackTally Integer` from both its passive and its action. Give a related entity an explicit binding to that scope. For an expiring skill, declare a float tally on the skill. Collect contributions while applicable, then use `LoadMemory Origin Tally Float` and `DealFlatDamage` from the skill's `SkillExpired` trigger. Call `ExpireSkill` at the skill's end-of-lifetime decision. The skill gameplay system owns its zone transition. For a shield chain, record `PushRef Effect` from its specific application, compare it to the removal event's `Effect` reference, and keep the saved strength, wait turn, and chain count in the skill scope.

### On-death reaction and resurrection

Set the trigger to `EntityKilled`, `Target`, and `OwnCommittedDeath`. Read and consume the instance's accumulated state in that program. Another living character can react to the same event and revive its target with this program.

```text
SelectTarget PrimaryTarget
PushConst 0.25
Revive FractionOfMax
End
```

A self-revival uses `SelectTarget Self` and the same opcode. An authored once-per-battle flag persists across death and revival. Set it after `PushOperationSucceeded` reports a committed revival.

## Validation

Open the project in Unity **6000.0.23f1**. In **Window → General → Test Runner**, choose **EditMode → Run All**. The focused fixtures are `SimulationLifecycleTests`, `GameplayMemoryIntegrationTests`, and `GameplayValueTests`. Run the existing scheduling, snapshots, and presentation fixtures too. They cover the interruption and authorization paths that the new boundaries share. Run the Play Mode suite for presentation and world bootstrapping checks.

A licensed editor can run the same suites from the project root. Replace the editor path with the installed Unity executable. On Windows, use `Unity.exe`. On macOS the executable is inside the Unity app bundle.

```sh
"<Unity executable>" -batchmode -nographics -projectPath "$PWD" -runTests -testPlatform EditMode -testResults /tmp/archeus-editmode.xml -logFile /tmp/archeus-editmode.log
"<Unity executable>" -batchmode -nographics -projectPath "$PWD" -runTests -testPlatform PlayMode -testResults /tmp/archeus-playmode.xml -logFile /tmp/archeus-playmode.log
dotnet run --project Tools/StageSnapshotValidation/StageSnapshotValidation.csproj
dotnet run --project Tools/StageSnapshotValidation/StageSnapshotValidation.csproj -- --syntax-root "$PWD"
```

The standalone suite checks C# syntax and pure algorithms, including interception policy, typed arithmetic, and memory operand compilation. ECS scheduling, baking, rollback, and presentation require Unity integration tests. The task environment's Unity editor reported that it had no valid license.
