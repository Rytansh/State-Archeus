# Simulation lifecycle and gameplay memory

## Execution order

An authorized action owns its VM and the operations it starts. Each operation resolves its modifiers, commits its result, and settles the work that belongs to it before the waiting VM resumes. Pre-resolution hooks and post-resolution hooks authored as `DuringSettlement` are part of that work. Interruption outcomes remain part of the interrupted operation's settlement. An operation can be interrupted while the authorized VM continues.

Use `DuringSettlement` on a committed result such as `DamageApplied` or `HealingApplied` when a behaviour contributes to the action's final state. The default post-resolution timing for these results is `AfterExecution`. The baker checks that a deferred trigger cannot access live `Action` memory. Direct operation stages, interruption outcomes, and death or revival decisions default to settlement. Priority orders otherwise eligible hooks within their scheduling boundary.

The VM runs through its remaining instructions even after a target reaches zero HP. Once its direct boundary settles, the drain resolves death candidates. It publishes the committed death notifications and then gives successful actions their `ActionCompleted` window. The original action ID, direct results, and settlement-time memory writes are available to completion hooks. These hooks can yield and resume, including when they initiate gameplay operations. Their new operations have independent execution metadata and do not contribute to the completed action's totals. Ordinary `AfterExecution` reactions run after the completion window. An unauthorized, interrupted-attempt, restricted, cancelled, or failed action publishes its own outcome instead.

The originating program can write the `Action` scope and completion observers can read it. Death events provide an explicit read-only `CausingAction` binding when the causing action has an authored scope. Action memory and operation results are reclaimed at drain settlement after their observers finish. Stage snapshots are captured at supported settled boundaries.

### Example action tally

Declare `Applied Float` in the attack program's **Action Memory**. On `DamageApplied`, author the contributing trigger as `DuringSettlement` and use this program.

```text
LoadMemory Action Applied Float
PushEventValue HealthLost
Add
StoreMemory Action Applied Float
End
```

On `ActionCompleted`, use `LoadMemory Action Applied Float` to read the tally. The generic `PushActionTotal` instruction also supports `Damage`, `HealthLost`, `HealingRequested`, `HealthRestored`, `TargetsHit`, and `TargetsAffected`. `PushActionTargetTotal` consumes a stable character reference and selects that target's totals. The affected-target count combines committed damage and healing targets.

## Source and provider attribution

A trigger sees the triggering event's `Source` and `Target`. Those fields remain available to relationship conditions, `PushRef Source`, `PushRef Target`, and existing source-stat instructions. An invocation's **Gameplay Source** selects who initiates its new damage, effect, healing or revival operation. The default is `Owner`. A trigger can explicitly select `EventSource`, `EventTarget`, or `InheritedSource`. Timing and owner lifecycle eligibility leave this selection intact. Automatic action controls still select the actor under their own rules.

New operation events use the selected `Source` and retain the causal source and causing execution separately. A modifier edits the existing event and leaves that event's source intact. Standard damage uses the selected source's attack and critical stats. For an inherited or stored amount, obtain the stat with `PushInheritedStat`, `PushTargetStat`, or named memory, then use `DealFlatDamage`. The damage calculation can therefore use a captured or inherited value while the event still credits its authored source. For example, a passive whose **Gameplay Source** is `Owner` can use `PushConst 10` followed by `Heal Flat` to credit the healer for a reaction to enemy damage.

The event's `Provider` identifies its subject when applicable. The `ExecutionProvider` identifies the skill or effect that granted the invocation. These can differ when one effect applies another. `PushRef Origin` reads the subject, `PushRef Grant` reads the grant, and `PushRef Effect` reads the validated effect instance on an effect result. These VM instructions return battle-local runtime IDs. Native provider handles also carry kind, owning card, and stable battle ID. A raw `BehaviourOrigin` tag describes registration provenance and carries no memory authority.

Operations and their committed results carry the producing behaviour definition, registration, and zero-based authored trigger index. `FromOwnBehaviour` matches the observing registration. `FromOwnTrigger` also matches the zero-based **Reference ID** in that definition's trigger list. `FromBehaviourDefinition` matches any registration of the authored **Origin Behaviour ID**. The corresponding `NotFromOwnBehaviour`, `NotFromOwnTrigger`, and `NotFromBehaviourDefinition` conditions exclude those producers. An operation initiated by an action program or native gameplay has empty behaviour provenance unless it carries an authored producer from its emission context.

`PushRef Behaviour` returns the invoking registration as a `Runtime` value. `PushRef OriginatingBehaviour` returns the triggering event's producer registration, using zero for an empty producer. `PushRef OriginatingTrigger` returns its trigger index as an `Integer`, using −1 for an empty producer. These identities are separate from the operation ID and the source and provider fields. Terminal `BehaviourExpired` events address a specific registration. `InterruptionOccurred` carries the interrupted operation's producer alongside the winning interception metadata.

## Behaviour invocations and settlement

A definition contains the triggers, programs, and memory schema. Each registration is a runtime instance of that definition with its own activation revision and persistent `Instance` memory. Each time a trigger starts, it gets a VM frame with its own instruction pointer, operand stack, invocation locals, selected targets, and operation result. Yielding saves that frame together with the parent event and the operation it is waiting on.

Several invocations can be active for one registration. A `DuringSettlement` trigger can run while that registration is waiting for an operation, including when the new invocation uses the same trigger. A parent operation stays open while its result frame has pending work. If a child invocation yields on another operation, the operation results and VM tails settle from the innermost dependency outward. Requests on a single event retain their normal ordering. `AfterExecution` still waits for its boundary to finish, including relevant death resolution and the action completion window.

All invocations of a registration see its current persistent instance memory and legacy state. When a program yields, a nested invocation can update either store. Load again after the yield for the latest value. Keep a value in `Local` across the yield when the program needs the value it read earlier. Use live `MemoryCompare` and `MemoryKeyCompare` conditions to check availability at invocation start. Historical event facts remain tied to the event that was collected.

The engine validates each invocation's registration, revision, owner lifecycle, death ordinal, suppression, and causal scope. Removing or disabling a registration invalidates its stale work. Committed death discards existing ordinary work from the owner and leaves eligible new death reactions free to run. Cancellation releases the invocation's work accounting and preserves gameplay writes and facts that already committed. If a nested operation is interrupted, its eligible outcome reactions settle before its waiting VM resumes. The VM can read the failed operation result and continue when its enclosing scope is valid. Interception candidates remain read-only.

### Two interacting triggers

Declare `Absorbed Float` and `Observed Float` in one definition's **Instance Memory**. Author both triggers on `DamageReceived` with **Owner Type** `Target` and timing `DuringSettlement`. Give trigger 0 the `SourceIsEnemy` condition and this program to generate self-damage. Give trigger 1 the `FromOwnTrigger` condition with **Reference ID** 0.

```text
SelectTarget Self
PushConst 10
DealFlatDamage
LoadMemory Instance Absorbed Float
StoreMemory Instance Observed Float
End
```

Trigger 1 adds actual HP lost. Trigger 0 records the updated tally in `Observed` when it resumes.

```text
LoadMemory Instance Absorbed Float
PushEventValue HealthLost
Add
StoreMemory Instance Absorbed Float
End
```

## Death, prevention, and resurrection

The enablement of the `Dead` component controls lifecycle eligibility. A death candidate records the hit that crossed zero. A later healing and lethal crossing replaces its attribution. The drain resolves ready candidates in ascending stable card ID order. `DeathRequested` runs prevention before `DeathResolved` revalidates and commits. Death removes the character from field and reserve zones, clears the lead pointer if needed, and cancels existing pending ordinary work. The entity, memory, and history remain available. Killing blows retain the responsible character and card IDs, causal source, action, operation, granting provider, and death ordinal. Environmental damage may leave the responsible card and character IDs empty.

Pending requests carry the owner's death ordinal. A trigger authored as `Any` may collect work while dead. A request collected before the owner died is stale. An invocation started for a dead owner, or for its own committed death, can carry authorization tied to that owner and the current death ordinal. This authorization does not extend to other actors. Cancellation settles unstarted gates owned by canceled events and leaves committed gameplay facts and consequences intact. Pre-existing ordinary events, continuations, scheduler controls and queued work are removed or rejected before resurrection. Living observers of committed facts can initiate their own gameplay.

The drain publishes committed death events after the batch settles. Lethal damage generated during prevention is eligible for a following batch. The design leaves more specific simultaneous prevention, victory and defeat rules to gameplay.

`Revive Flat` and `Revive FractionOfMax` require a dead target and positive HP. Revival uses the saved formation slot if free. An off-field death may use the first free attacking-force slot. An occupied required slot leaves the target dead. The original entity and card ID, intrinsic memory, and historical death persist after revival. Already reserved action points are spent on death cancellation under the isolated provisional refund policy.

### Example on-death behaviour

Set the trigger to `EntityKilled`, **Owner Type** `Target`, and **Owner Lifecycle** `OwnCommittedDeath`. The program may read a private tally and select a living target for its final operation. Its historical eligibility survives an earlier reaction resurrecting the owner. To revive the event target from an ally's reaction, use `SelectTarget PrimaryTarget`, `PushConst 0.25`, and `Revive FractionOfMax`. Self-revival selects `Self`.

## Committed healing and activation limits

`HealingRequested` uses the normal operation pipeline. A valid request updates health and publishes `HealingApplied` with source, target, requested amount, HP before and after, Max HP, actual restoration, and unapplied healing. A full-health recipient produces a result with zero restoration. A dead character rejects ordinary healing. During death prevention, an eligible zero-HP living character can receive `Heal Flat` and avert the transition.

Use a `HealingApplied` trigger with **Owner Type** `Source` for healing performed or `Target` for healing received. The following accumulates actual restoration into an instance float named `Restored`.

```text
LoadMemory Instance Restored Float
PushEventValue HealthRestored
Add
StoreMemory Instance Restored Float
End
```

`PushOperationSucceeded` reports that the last VM operation committed a result on at least one target. Full-health healing and an effect refresh are committed results. Rejection and interruption produce no commit. The target-specific form `PushOperationTargetSucceeded` consumes a character reference. `PushOperationHealthRestored` and `PushOperationTargetHealthRestored` expose the actual HP restored by the operation, including revival. A charge requiring a positive heal can test the amount. A charge conditional on application can branch on `PushOperationSucceeded` before updating its counter.

### Finite recursion and a turn allowance

Declare `Charges Integer` with default 3, then give a `DamageReceived` trigger **Owner Type** `Target`, timing `DuringSettlement`, and a `MemoryCompare` condition requiring `Charges` to be greater than zero. This program spends a charge before emitting self-damage, so each reentrant invocation sees one fewer charge. It stops when the condition fails.

```text
LoadMemory Instance Charges Integer
PushInt 1
Sub
StoreMemory Instance Charges Integer
SelectTarget Self
PushConst 2
DealFlatDamage
End
```

For once-per-turn behavior, give `Charges` a default of 1. Author a separate `TurnStarted` trigger with the relevant turn condition, such as `ActiveTurnIsAlly`. Run `ResetMemory Instance Charges Integer` followed by `End` to replenish the allowance. Each additional request in that turn sees zero once the first invocation spends the charge.

### Reserve a charge until an operation commits

Declare `Remaining Integer` with default 1 and use a `MemoryCompare` guard for `Remaining > 0`. Decrement before the yielding instruction so another invocation finds the charge held. The program refunds it if the operation fails or is interrupted. Other eligible triggers can still read or update the registration's state.

```text
LoadMemory Instance Remaining Integer
PushInt 1
Sub
StoreMemory Instance Remaining Integer
SelectTarget Self
PushConst 5
Heal Flat
PushOperationSucceeded
JumpIfTrue done
LoadMemory Instance Remaining Integer
PushInt 1
Add
StoreMemory Instance Remaining Integer
done:
End
```

The reservation is an immediate gameplay write. The refund depends on the VM reaching the instructions after the yield. Invalidation of the whole invocation discards its remaining instructions and leaves the reservation write committed. Any cancellation-specific recovery belongs in an eligible authored or native lifecycle hook.

### A nonterminating trigger

A `HealingApplied` trigger with **Owner Type** `Target`, timing `DuringSettlement`, and the program below creates a cycle. Accepted healing at full HP still emits a result. The drain stops after 10,000 execution steps with `SchedulerFailure.EventExecutionLimit`. The editor log identifies the event, operation and producer. The failed drain publishes no successful action completion. An individual VM also has an independent 8,192-instruction limit across its resumes.

```text
PushConst 1
Heal Flat
End
```

## Registration and memory ownership

A behaviour definition is immutable baked content. A registration has a stable order, identity, origin, activation revision, and optional private scope. The owner's card ID and monotonically increasing registration order identify the registration. An invocation holds the resolved registration, event context, VM stack, and invocation memory. Dynamic removal never redirects a queued request to a different registration. Suppression retains instance state and invalidates old revisions. Retirement retains final state for the matching terminal trigger until the drain settles.

Declare `Memory` on a behaviour, character, skill or effect. Declare `InvocationMemory` or `ActionMemory` on an ability program. A declaration specifies a name, type, default, and a key capacity for keyed fields. Integers use signed 64-bit arithmetic. Character, turn, action, operation and runtime IDs retain their bits. Runtime references default to zero in baked content. Scalar record fields use a declared default until written. `PushInt` accepts a signed 32-bit literal. The VM checks types, numeric bounds, binding validity and capacity, and reports invalid accesses with the program ID and instruction. An aborted program does not report successful completion.

- `Instance` is private to the current registration. `Local` belongs to the current invocation and survives a yield.
- `Character`, `Skill`, and `Effect` are engine-bound where the definition owns an applicable scope. Native gameplay can explicitly `Bind` another alias with a read-only or read-write permission and an optional expected kind. Duplicate aliases must match their existing binding. Use `Unbind` to replace a binding.
- `Origin` reads the verified subject provider only when it also granted the observing behaviour. Use `Effect` or another explicit writable alias for active provider updates. Retiring provider memory is read-only and reserved for matching terminal grants. Observing an effect event or registering an arbitrary tag with the same numeric ID does not grant access.
- `Action` and `CausingAction` have the execution lifetimes described above. Native contexts own their own scope and can explicitly dispose it. Effect duration and `ExpireSkill` own effect and skill retirement. Effect refresh retains identity and memory. The gameplay layer owns skill placement, automatic expiration and zone transitions.

The compiler and registry baker check exact authored spellings before storing stable numeric operands. They detect collisions and incompatible types, distinguish scalar and keyed declarations, and validate known schemas for program reuse. Dynamic shared aliases are checked against the actual scope on access. Existing numeric `LoadState` and `StoreState` remain supported for legacy assets with their compatibility buffer. New authored state should use names and types.

### Per-ally and deferred records

Use `MemoryKeyCompare` to require a per-ally count below its limit. The following updates the target's declared `Uses Integer` field.

```text
PushRef Target
PushRef Target
LoadKeyed Instance Uses Integer
PushInt 1
Add
StoreKeyed Instance Uses Integer
End
```

For deferred healing, key `Pending Float` and `QueuedTurn Turn` by the intended ally. Store the threshold or amount and `PushRef Turn` during collection. In an eligible `TurnStarted` trigger with `ActiveTurnIsAlly`, use `NextKey` to visit records whose stored turn is older, select the character via `SelectReference`, then heal and remove the consumed fields. The turn event carries the authoritative battle turn and side. Extra actions follow their existing context semantics. Use a default-zero local `Character` to initialize and test the iteration cursor. Keyed fields are flat columns with a shared character key. Native code can use `TryWriteRecord` to validate all columns and capacities before applying one logical record.

A character passive and an action can share `Character AttackTally Integer`. A related summon or other card can be given an explicit alias to the same scope. An effect grant can write a tally via `Effect` and read `LoadMemory Origin Tally Float` at its matching `EffectExpired`. A placed skill can use the same pattern at `SkillExpired`. Shield-chain authoring can store the specific `PushRef Effect` value and compare it on the matching removal event.

## Storage and scaling

The original store scanned battle-wide scopes, declarations, bindings, and values on frequent reads and updates. Counts and next-key selection scanned all stored values. The refined store sorts scopes by ID, dynamic declarations by scope and variable, entries by scope, variable, and character key, and alias bindings by accessor, registration, and alias. Existing scalar rows update in place. Baked declarations are shared through a definition index rather than copied per runtime scope. The buffers themselves are authoritative and deterministic. Retirement releases contiguous owned ranges. Native memory uses ECS buffer capacity and can reuse it in later insertions. No persisted row contains a native pointer.

| Operation | Original | Refined |
| --- | --- | --- |
| Resolve scope or binding | Linear in battle scope or alias count | Binary search in the relevant ordered buffer |
| Read or update a stored scalar | Linear in declarations and stored values | Binary search for scope, schema and value |
| Keyed count, lookup, next key | Linear in all stored values for each query | Binary field range or row search |
| Insert or remove a value | Search plus array movement | Binary search plus contiguous array movement |
| Retire a scope | Scan all values, declarations, and bindings | Locate owned ranges by binary search. Explicit shared-scope disposal compacts bindings, and drain retirement batches the alias sweep |
| Find a behaviour registration | Linear in the owner's registrations | Binary search by stable order |
| Find boundary or operation work | Repeated scans of frames and pending queues | Drain-local work counts and indexed frame IDs |

Inserting into the middle of an ordered buffer still moves the suffix. Scope and binding changes are comparatively infrequent. This design keeps storage snapshot-friendly and avoids maintaining a second authoritative index. Per-target action summaries still scan the small result table. The scheduler still scans candidate frames and requests for generation and priority ordering, and sweeps pending work when a death actually commits.

Targeted triggers collect only from their two participants. Global triggers still query battle registrations, but each baked definition indexes matching event and phase, preserving authored trigger IDs and Initiative arbitration. Character reference resolution uses a drain-local lookup. The VM packs its 15 operand values into 160 bytes and resumes suspended frames by reference. Invocation locals remain bounded to 16 and each keyed field to 256. The instruction limit of 8,192 supports a bounded pass over a keyed field, and the scheduler retains its independent execution safety limit.

At snapshot boundaries, the snapshot codec captures scopes, registrations, bindings, keyed values, allocator counters, lifecycle state, and battlefield membership. Invocation continuations, frame work counts, operation results, and character lookup are disposable derived state built inside a drain.

## Validation and local reproduction

Use Unity **6000.0.23f1** and **Window → General → Test Runner → EditMode → Run All**. `BehaviourReentrancyTests` covers nested VM state, finite recursion, provenance, a Garrell-inspired defensive tally and deferred retaliation, reaction timing, death cancellation, interruption, and the production drain limit. `ExecutionRefinementTests` exercises successful reservation consumption and an authored refund after interruption. The previous charge regression expected a nested invocation to be skipped while the registration was suspended. The revised test expects the nested observer to run and the authored charge guard to reject a second spender.

Run the existing lifecycle, interception, scheduling, gameplay memory, snapshot and presentation fixtures alongside them. The memory stress fixture builds 10, 100, and 1,000 scopes with ten records each, checks updates, deterministic traversal and cleanup, and logs timing and operand stack size. To measure Unity runtime behavior, record the fixture in **Window → Analysis → Profiler** and inspect CPU time and GC allocations for the scripted workload. The test has no wall-clock assertions.

```sh
"<Unity executable>" -batchmode -nographics -projectPath "$PWD" -runTests -testPlatform EditMode -testResults /tmp/archeus-editmode.xml -logFile /tmp/archeus-editmode.log
"<Unity executable>" -batchmode -nographics -projectPath "$PWD" -runTests -testPlatform PlayMode -testResults /tmp/archeus-playmode.xml -logFile /tmp/archeus-playmode.log
dotnet run -c Release --project Tools/StageSnapshotValidation/StageSnapshotValidation.csproj
dotnet run -c Release --project Tools/StageSnapshotValidation/StageSnapshotValidation.csproj -- --syntax-root "$PWD"
DOTNET_TieredCompilation=0 dotnet run -c Release --project Tools/StageSnapshotValidation/StageSnapshotValidation.csproj -- --memory-benchmark
```

For Windows, use `Unity.exe` and writable local result and log paths. The standalone suite passed 74 tests in the task workspace. C# syntax and snapshot catalog validation passed. A source-based compile audit used the Entities source generator and isolated stand-ins for unrelated Unity services. Unity itself stopped before compilation because the workspace lacks a valid editor license.

The standalone benchmark used 20,000 seeded lookup queries, one warmup, and seven measured runs for each implementation. Median times were approximately 1.84 ms linear and 0.79 ms indexed at 100 rows, 15.07 ms and 1.19 ms at 1,000 rows, and 143.31 ms and 1.76 ms at 10,000 rows. This measures linear search and the production binary-search algorithm on array keys. Unity ECS allocation, frame throughput, and snapshot size still require local measurement.
