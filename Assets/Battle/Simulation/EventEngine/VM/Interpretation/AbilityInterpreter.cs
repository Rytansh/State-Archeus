using Archeus.Battle.Buffers.Events;
using Archeus.Battle.Components.Ownership;
using Archeus.Battle.Components.Stats;
using Archeus.Battle.Data.Events;
using Archeus.Battle.Data.VM;
using Archeus.Battle.Events.Context;
using Archeus.Battle.Events.Factory;
using Archeus.Battle.Events.Payloads;
using Archeus.Battle.Runtime;
using Archeus.Core.Debugging;
using Unity.Collections;
using Unity.Entities;

namespace Archeus.Battle.VM.Execution
{
    public static class AbilityInterpreter
    {
        // One pass over 256 authored keys can take about 20 instructions per record.
        // The independent event-drain budget still limits chains of gameplay operations.
        private const int MAX_VM_STEPS = 8192;

        public static AbilityExecutionResult Execute(
            ref AbilityExecutionFrame frame,
            ref AbilityExecutionContext context,
            ref BattleEvent evt
        )
        {
            if (frame.Phase != BattleEventPhase.Interception &&
                CausalValidity.State(context.Entities, context.Battle, context.EmissionContext.Validity) != ValidityState.Valid)
                return AbilityExecutionResult.Completed;
            ref var program = ref context.ContentRegistry.Value.AbilityPrograms[frame.ProgramIndex];

            while (frame.InstructionPointer < program.Instructions.Length)
            {
                if (frame.InstructionPointer < 0 || frame.Faulted)
                    return AbilityExecutionResult.Aborted;
                if (++frame.StepsExecuted > MAX_VM_STEPS)
                {
                    var source = context.EmissionContext.OriginatingBehaviour;
                    Logging.Warn(LogCategory.VM, $"VM instruction limit ({MAX_VM_STEPS}) exceeded. "
                        + $"Program={program.ID:X8}, instruction={frame.InstructionPointer + 1}, "
                        + $"owner={frame.ControlOwnerID}, behaviour={source.DefinitionID:X8}, "
                        + $"trigger={(source.IsSet ? source.TriggerIndex : -1)}, event={evt.Type}, "
                        + $"action={evt.ActionData.ActionExecutionID}, operation={evt.ExecutionData.OperationID}.");

                    return AbilityExecutionResult.Aborted;
                }

                ref var instruction = ref program.Instructions[frame.InstructionPointer];

                // Check the opcode before flags, allocators, event writes or persistent VM state.
                bool candidate = frame.Phase == BattleEventPhase.Interception;
                if (candidate)
                {
                    if (!AbilityOpcodeSemantics.AllowsInterception(instruction.Opcode, instruction.A))
                        return AbilityExecutionResult.Completed;
                    if (instruction.Opcode is AbilityOpcode.TryInterrupt or AbilityOpcode.RequestActionControl)
                        return AbilityExecutionResult.RequestInterception(instruction);
                }
                EventEmissionContext instructionEmissionContext = default;
                uint operationID = 0;
                bool beganGameplayOperation = !candidate && AbilityInterpreterTooling.TryBeginGameplayOperation(
                    in instruction,
                    ref frame,
                    ref context,
                    out instructionEmissionContext,
                    out operationID
                );

                if (frame.Faulted) return AbilityExecutionResult.Aborted;
                if ((instruction.Flags & AbilityInstructionFlags.GameplayOperation) != 0)
                    frame.LastOperationID = operationID;

                switch (instruction.Opcode)
                {
                    // VALUE INTRODUCTION OPCODES //
                    case AbilityOpcode.PushConst:
                    {
                        float value = VMEncoding.DecodeFloat(instruction.A);
                        Push(ref frame, value);
                        break;
                    }
                    case AbilityOpcode.PushStat:
                    {
                        if (!context.CharacterStatsLookup.HasComponent(frame.Source))
                            return AbilityExecutionResult.Aborted;
                        var stats = context.CharacterStatsLookup[frame.Source];
                        float value = instruction.A switch
                        {
                            0 => stats.Attack,
                            1 => stats.Defense,
                            2 => stats.MaxHealth,
                            _ => 0,
                        };
                        Push(ref frame, value);
                        break;
                    }
                    case AbilityOpcode.PushEventValue:
                    {
                        var type = (EventValueType)instruction.A;

                        float value = type switch
                        {
                            EventValueType.DamageBase => evt.Payload.Damage.BaseDamage,
                            EventValueType.DamageFinal => evt.Payload.Damage.FinalDamage,
                            EventValueType.HealthLost => evt.Payload.Damage.HealthLost,
                            EventValueType.HealingRequested => evt.Payload.Healing.Requested,
                            EventValueType.HealthRestored => evt.Payload.Healing.Restored,
                            EventValueType.HealingUnapplied => evt.Payload.Healing.Unapplied,
                            EventValueType.HealingHealthBefore => evt.Payload.Healing.HealthBefore,
                            EventValueType.HealingHealthAfter => evt.Payload.Healing.HealthAfter,
                            EventValueType.HealingMaxHealth => evt.Payload.Healing.MaxHealth,
                            EventValueType.DamageMultiplier => evt.Payload.Damage.AttackMultiplier,
                            _ => 0f,
                        };

                        Push(ref frame, value);
                        break;
                    }

                    case AbilityOpcode.PushInt:
                        PushValue(ref frame, GameplayValue.FromInteger(instruction.A));
                        break;
                    case AbilityOpcode.PushBool:
                        PushValue(ref frame, GameplayValue.FromBoolean(instruction.A != 0));
                        break;
                    case AbilityOpcode.PushRef:
                        PushValue(ref frame, GameplayMemoryVm.ReadReference((GameplayReference)instruction.A, in frame, ref context, in evt));
                        break;
                    case AbilityOpcode.ToFloat:
                    {
                        var value = PopValue(ref frame);
                        if (value.Type != GameplayValueType.Integer)
                            return AbilityExecutionResult.Aborted;
                        Push(ref frame, value.Integer);
                        break;
                    }
                    case AbilityOpcode.SelectReference:
                    {
                        var reference = PopValue(ref frame);
                        if (!GameplayMemoryVm.SelectReference(ref frame, ref context, reference))
                            return AbilityExecutionResult.Aborted;
                        break;
                    }
                    case AbilityOpcode.PushActionTotal:
                    case AbilityOpcode.PushActionTargetTotal:
                        PushValue(ref frame, GameplayMemoryVm.ReadActionTotal((ActionTotal)instruction.A,
                            instruction.Opcode == AbilityOpcode.PushActionTargetTotal, in evt, ref frame, ref context));
                        break;
                    case AbilityOpcode.LoadMemory:
                    case AbilityOpcode.StoreMemory:
                    case AbilityOpcode.ResetMemory:
                    case AbilityOpcode.LoadKeyed:
                    case AbilityOpcode.StoreKeyed:
                    case AbilityOpcode.HasKey:
                    case AbilityOpcode.RemoveKey:
                    case AbilityOpcode.NextKey:
                    case AbilityOpcode.ClearKeys:
                        if (!GameplayMemoryVm.Execute(in instruction, ref frame, ref context, in evt))
                        {
                            Logging.Warn(LogCategory.VM, $"Invalid memory access in program {program.ID:X8}, instruction {frame.InstructionPointer + 1}.");
                            return AbilityExecutionResult.Aborted;
                        }
                        break;

                    case AbilityOpcode.LoadState:
                    {
                        int index = instruction.A;

                        var memory =
                            context.StateIndex < 0
                                ? frame.LocalMemory
                                : context.StateBuffer[context.StateIndex].Memory;
                        float value = (index >= 0 && index < memory.Length) ? memory[index] : 0f;

                        Push(ref frame, value);
                        break;
                    }

                    case AbilityOpcode.StoreState:
                    {
                        int index = instruction.A;
                        float value = Pop(ref frame);

                        var memory =
                            context.StateIndex < 0
                                ? frame.LocalMemory
                                : context.StateBuffer[context.StateIndex].Memory;
                        if (index < 0 || index >= memory.Capacity)
                            return AbilityExecutionResult.Aborted;
                        while (memory.Length <= index)
                        {
                            memory.Add(0f);
                        }
                        memory[index] = value;
                        if (context.StateIndex < 0)
                            frame.LocalMemory = memory;
                        else
                            context.StateBuffer[context.StateIndex] = new BehaviourRuntimeState
                            {
                                Memory = memory,
                            };

                        break;
                    }

                    case AbilityOpcode.ModifyEventValue:
                    {
                        var type = (EventValueType)instruction.A;

                        float value = Pop(ref frame);

                        switch (type)
                        {
                            case EventValueType.DamageFinal:
                                evt.Payload.Damage.FinalDamage = value;
                                break;

                            case EventValueType.DamageBase:
                                evt.Payload.Damage.BaseDamage = value;
                                break;

                            case EventValueType.DamageMultiplier:
                                evt.Payload.Damage.AttackMultiplier = value;
                                break;
                        }

                        break;
                    }

                    case AbilityOpcode.SelectTarget:
                    {
                        TargetSelectionType type = (TargetSelectionType)instruction.A;

                        AbilityInterpreterTooling.SelectTargets(ref frame, ref context, type);

                        break;
                    }

                    case AbilityOpcode.Add:
                    case AbilityOpcode.Sub:
                    case AbilityOpcode.Mul:
                    case AbilityOpcode.Div:
                    {
                        var b = PopValue(ref frame);
                        var a = PopValue(ref frame);
                        if (!GameplayValue.TryArithmetic(instruction.Opcode, a, b, out var value))
                            return AbilityExecutionResult.Aborted;
                        PushValue(ref frame, value);
                        break;
                    }

                    case AbilityOpcode.Equal:
                    case AbilityOpcode.NotEqual:
                    case AbilityOpcode.Greater:
                    case AbilityOpcode.GreaterEqual:
                    case AbilityOpcode.Less:
                    case AbilityOpcode.LessEqual:
                    {
                        var b = PopValue(ref frame);
                        var a = PopValue(ref frame);
                        var comparison = instruction.Opcode == AbilityOpcode.NotEqual ? MemoryComparison.NotEqual
                            : (MemoryComparison)(instruction.Opcode - AbilityOpcode.Equal);
                        if (!a.TryCompare(b, comparison, out bool matched))
                            return AbilityExecutionResult.Aborted;
                        PushValue(ref frame, GameplayValue.FromBoolean(matched));
                        break;
                    }

                    // GAMEPLAY OPCODES //

                    case AbilityOpcode.TryInterrupt:
                        return AbilityExecutionResult.Aborted; // Invalid outside candidate evaluation.
                    case AbilityOpcode.RequestActionControl:
                    {
                        Archeus.Battle.Scheduling.ActionControlVm.Emit(
                            in instruction,
                            ref frame,
                            ref context,
                            in evt
                        );
                        break;
                    }
                    case AbilityOpcode.PushOperationSucceeded:
                    case AbilityOpcode.PushOperationTargetSucceeded:
                    case AbilityOpcode.PushOperationHealthRestored:
                    case AbilityOpcode.PushOperationTargetHealthRestored:
                    {
                        uint targetID = 0;
                        if (instruction.Opcode is AbilityOpcode.PushOperationTargetSucceeded or AbilityOpcode.PushOperationTargetHealthRestored)
                        {
                            var target = PopValue(ref frame);
                            if (target.Type != GameplayValueType.Character || target.ID == 0)
                                return AbilityExecutionResult.Aborted;
                            targetID = (uint)target.ID;
                        }
                        bool committed = context.OperationResults.TryRead(frame.LastOperationID, targetID, out var result);
                        if (instruction.Opcode is AbilityOpcode.PushOperationSucceeded or AbilityOpcode.PushOperationTargetSucceeded)
                            PushValue(ref frame, GameplayValue.FromBoolean(committed));
                        else
                            Push(ref frame, result.HealthRestored);
                        break;
                    }
                    case AbilityOpcode.PushTargetStat:
                    {
                        float value = 0f;
                        if (frame.Targets.Length != 0 && context.CharacterStatsLookup.HasComponent(frame.Targets[0]))
                        {
                            var stats = new BattleContext
                            {
                                StatsLookup = context.CharacterStatsLookup,
                                EffectLookup = context.EffectLookup,
                                BattleRegistryReference = context.ContentRegistry,
                            };
                            value = Archeus.Battle.Stats.StatResolver.Resolve(frame.Targets[0],
                                (Archeus.Battle.Data.Effects.StatType)instruction.A, ref stats);
                        }
                        Push(ref frame, value);
                        break;
                    }
                    case AbilityOpcode.PushInheritedStat:
                    {
                        float value = 0;
                        if (context.CharacterStatsLookup.HasComponent(frame.InheritedSource))
                        {
                            var inherited = context.CharacterStatsLookup[frame.InheritedSource];
                            value =
                                instruction.A == 0 ? inherited.Attack
                                : instruction.A == 1 ? inherited.Defense
                                : inherited.MaxHealth;
                        }
                        Push(ref frame, value);
                        break;
                    }

                    case AbilityOpcode.Heal:
                    case AbilityOpcode.Revive:
                    {
                        float amount = Pop(ref frame);
                        if (frame.Faulted || amount <= 0 || instruction.A is < 0 or > (int)HealthAmount.FractionOfMax)
                            return AbilityExecutionResult.Aborted;
                        foreach (Entity target in frame.Targets)
                        {
                            if (!AbilityInterpreterTooling.CanAffectTarget(in context, target, instruction.Opcode))
                                continue;
                            BattleEventEmitter.EmitContinuationEvent(new BattleEvent
                            {
                                Type = instruction.Opcode == AbilityOpcode.Heal
                                    ? BattleEventType.HealingRequested : BattleEventType.RevivalRequested,
                                Scope = BattleEventScope.Targeted,
                                Source = frame.GameplaySource,
                                Target = target,
                                Payload = new EventPayload
                                {
                                    Lifecycle = new LifecyclePayload
                                    {
                                        Health = amount,
                                        HealthIsFraction = instruction.A == (int)HealthAmount.FractionOfMax,
                                    },
                                },
                            }, ref context.ChainedEventQueue, in instructionEmissionContext);
                        }
                        break;
                    }

                    case AbilityOpcode.DealDamage:
                    case AbilityOpcode.DealFlatDamage:
                    {
                        bool flat = instruction.Opcode == AbilityOpcode.DealFlatDamage;
                        float multiplier = Pop(ref frame);
                        if (
                            frame.Faulted
                            || float.IsNaN(multiplier)
                            || float.IsInfinity(multiplier)
                            || multiplier < 0
                        )
                            return AbilityExecutionResult.Aborted;

                        foreach (Entity target in frame.Targets)
                        {
                            if (!AbilityInterpreterTooling.CanAffectTarget(in context, target, instruction.Opcode))
                                continue;
                            BattleEventEmitter.EmitContinuationEvent(
                                new BattleEvent
                                {
                                    Type = BattleEventType.DamageRequested,
                                    Scope = BattleEventScope.Targeted,
                                    Source = frame.GameplaySource,
                                    Target = target,

                                    Payload = new EventPayload
                                    {
                                        Damage = new DamagePayload
                                        {
                                            AttackMultiplier = flat ? 1 : multiplier,
                                            BaseDamage = flat ? multiplier : 0,
                                            IsFlat = flat,
                                        },
                                    },
                                },
                                ref context.ChainedEventQueue,
                                in instructionEmissionContext
                            );
                        }

                        break;
                    }

                    case AbilityOpcode.ApplyEffect:
                    {
                        int effectIndex = instruction.A;

                        bool isPermanent = false;

                        float strength = Pop(ref frame);
                        int duration = (int)Pop(ref frame);

                        if (duration == -1)
                        {
                            isPermanent = true;
                        }

                        foreach (Entity target in frame.Targets)
                        {
                            if (!AbilityInterpreterTooling.CanAffectTarget(in context, target, instruction.Opcode))
                                continue;
                            BattleEventEmitter.EmitContinuationEvent(
                                new BattleEvent
                                {
                                    Type = BattleEventType.EffectApplicationRequested,
                                    Scope = BattleEventScope.Targeted,
                                    Source = frame.GameplaySource,
                                    Target = target,
                                    Payload = new EventPayload
                                    {
                                        Effect = new EffectPayload
                                        {
                                            EffectIndex = effectIndex,
                                            Strength = strength,
                                            Duration = duration,
                                            IsPermanent = isPermanent,
                                        },
                                    },
                                },
                                ref context.ChainedEventQueue,
                                in instructionEmissionContext
                            );
                        }
                        break;
                    }

                    case AbilityOpcode.CheckTargetHP:
                    {
                        foreach (Entity target in frame.Targets)
                        {
                            if (target == Entity.Null)
                            {
                                Logging.Warn(
                                    LogCategory.Combat,
                                    "[CheckTargetHP] Target is Entity.Null."
                                );

                                break;
                            }

                            if (!context.CurrentHealthLookup.HasComponent(target))
                            {
                                Logging.Warn(
                                    LogCategory.Combat,
                                    $"[CheckTargetHP] Entity {target.Index} has no CurrentHealth component."
                                );

                                break;
                            }

                            float currentHP = context.CurrentHealthLookup[target].Value;

                            Logging.Info(
                                LogCategory.Combat,
                                $"[CheckTargetHP] Entity={target.Index} | CurrentHP={currentHP}"
                            );
                        }

                        break;
                    }

                    // VM FLOW OPCODES //
                    case AbilityOpcode.Jump:
                    {
                        frame.InstructionPointer = instruction.A;
                        continue;
                    }

                    case AbilityOpcode.JumpIfFalse:
                    {
                        bool cond = PopCondition(ref frame);
                        if (frame.Faulted) return AbilityExecutionResult.Aborted;
                        if (!cond)
                        {
                            frame.InstructionPointer = instruction.A;
                            continue;
                        }
                        break;
                    }

                    case AbilityOpcode.JumpIfTrue:
                    {
                        bool cond = PopCondition(ref frame);

                        if (frame.Faulted) return AbilityExecutionResult.Aborted;
                        if (cond)
                        {
                            frame.InstructionPointer = instruction.A;
                            continue;
                        }

                        break;
                    }

                    case AbilityOpcode.End:
                    {
                        return AbilityExecutionResult.Completed;
                    }

                    // DEFAULT
                    default:
                    {
                        Logging.Warn(
                            LogCategory.VM,
                            $"Unknown opcode {instruction.Opcode}. Cancelling execution."
                        );

                        return AbilityExecutionResult.Aborted;
                    }
                }

                if (frame.Faulted)
                    return AbilityExecutionResult.Aborted;
                frame.InstructionPointer++;

                if (beganGameplayOperation)
                {
                    Logging.Info(
                        LogCategory.VM,
                        $"[VM YIELD] "
                            + $"Program={frame.ProgramIndex} | "
                            + $"ResumeIP={frame.InstructionPointer} | "
                            + $"Operation={operationID}"
                    );

                    return AbilityExecutionResult.Yielded(operationID);
                }
            }
            return AbilityExecutionResult.Completed;
        }

        private static void Push(ref AbilityExecutionFrame frame, float value) =>
            PushValue(ref frame, GameplayValue.FromFloat(value));

        internal static void PushValue(ref AbilityExecutionFrame frame, GameplayValue value)
        {
            if (frame.Stack.Length >= frame.Stack.Capacity || !value.IsValid)
            {
                frame.Faulted = true;
                Logging.Warn(LogCategory.VM, "VM stack overflow or invalid value.");
                return;
            }
            frame.Stack.Add(value);
        }

        internal static GameplayValue PopValue(ref AbilityExecutionFrame frame)
        {
            if (frame.Stack.Length == 0)
            {
                frame.Faulted = true;
                Logging.Warn(LogCategory.VM, "VM stack underflow.");
                return default;
            }
            int last = frame.Stack.Length - 1;
            var value = frame.Stack[last];
            frame.Stack.RemoveAt(last);
            return value;
        }

        private static float Pop(ref AbilityExecutionFrame frame)
        {
            var value = PopValue(ref frame);
            if (value.Type == GameplayValueType.Float)
                return value.Float;
            // Existing float slots and programs can still consume comparison results.
            if (value.Type == GameplayValueType.Boolean)
                return value.ID != 0 ? 1f : 0f;
            frame.Faulted = true;
            return 0;
        }

        private static bool PopCondition(ref AbilityExecutionFrame frame)
        {
            var value = PopValue(ref frame);
            if (value.Type == GameplayValueType.Boolean)
                return value.ID != 0;
            if (value.Type == GameplayValueType.Float)
                return value.Float != 0;
            if (value.Type == GameplayValueType.Integer)
                return value.Integer != 0;
            frame.Faulted = true;
            return false;
        }
    }
}
