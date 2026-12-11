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
        private const int MAX_VM_STEPS = 256;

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
                    Logging.Warn(LogCategory.VM, "VM exceeded maximum instruction count.");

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
                            EventValueType.DamageMultiplier => evt.Payload.Damage.AttackMultiplier,
                            _ => 0f,
                        };

                        Push(ref frame, value);
                        break;
                    }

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

                    // MATH OPERATION OPCODES //
                    case AbilityOpcode.Add:
                    {
                        float b = Pop(ref frame);
                        float a = Pop(ref frame);

                        Push(ref frame, a + b);
                        break;
                    }

                    case AbilityOpcode.Sub:
                    {
                        float b = Pop(ref frame);
                        float a = Pop(ref frame);

                        Push(ref frame, a - b);
                        break;
                    }

                    case AbilityOpcode.Mul:
                    {
                        float b = Pop(ref frame);
                        float a = Pop(ref frame);

                        Push(ref frame, a * b);
                        break;
                    }

                    case AbilityOpcode.Div:
                    {
                        float b = Pop(ref frame);
                        float a = Pop(ref frame);

                        Push(ref frame, a / b);
                        break;
                    }

                    // COMPARISON OPCODES //
                    case AbilityOpcode.Equal:
                    {
                        float b = Pop(ref frame);
                        float a = Pop(ref frame);

                        Push(ref frame, a == b ? 1f : 0f);
                        break;
                    }

                    case AbilityOpcode.Greater:
                    {
                        float b = Pop(ref frame);
                        float a = Pop(ref frame);

                        Push(ref frame, a > b ? 1f : 0f);
                        break;
                    }

                    case AbilityOpcode.GreaterEqual:
                    {
                        float b = Pop(ref frame);
                        float a = Pop(ref frame);

                        float result = a >= b ? 1f : 0f;

                        Push(ref frame, result);
                        break;
                    }

                    case AbilityOpcode.Less:
                    {
                        float b = Pop(ref frame);
                        float a = Pop(ref frame);

                        Push(ref frame, a < b ? 1f : 0f);
                        break;
                    }

                    case AbilityOpcode.LessEqual:
                    {
                        float b = Pop(ref frame);
                        float a = Pop(ref frame);

                        Push(ref frame, a <= b ? 1f : 0f);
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

                    case AbilityOpcode.DealDamage:
                    {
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
                            BattleEventEmitter.EmitContinuationEvent(
                                new BattleEvent
                                {
                                    Type = BattleEventType.DamageRequested,
                                    Scope = BattleEventScope.Targeted,
                                    Source = frame.Source,
                                    Target = target,

                                    Payload = new EventPayload
                                    {
                                        Damage = new DamagePayload
                                        {
                                            AttackMultiplier = multiplier,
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
                            BattleEventEmitter.EmitContinuationEvent(
                                new BattleEvent
                                {
                                    Type = BattleEventType.EffectApplicationRequested,
                                    Scope = BattleEventScope.Targeted,
                                    Source = frame.Source,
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
                        float cond = Pop(ref frame);
                        if (cond == 0f)
                        {
                            frame.InstructionPointer = instruction.A;
                            continue;
                        }
                        break;
                    }

                    case AbilityOpcode.JumpIfTrue:
                    {
                        float cond = Pop(ref frame);

                        if (cond != 0f)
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

        private static void Push(ref AbilityExecutionFrame frame, float value)
        {
            if (
                frame.Stack.Length >= frame.Stack.Capacity
                || float.IsNaN(value)
                || float.IsInfinity(value)
            )
            {
                frame.Faulted = true;
                Logging.Warn(LogCategory.VM, "VM stack overflow.");
                return;
            }
            frame.Stack.Add(value);
        }

        private static float Pop(ref AbilityExecutionFrame frame)
        {
            if (frame.Stack.Length == 0)
            {
                frame.Faulted = true;
                Logging.Warn(LogCategory.VM, "VM stack underflow.");
                return 0;
            }

            int last = frame.Stack.Length - 1;
            float value = frame.Stack[last];
            frame.Stack.RemoveAt(last);

            return value;
        }

        private static float Peek(ref AbilityExecutionFrame frame)
        {
            if (frame.Stack.Length == 0)
            {
                frame.Faulted = true;
                Logging.Warn(LogCategory.VM, "VM stack underflow.");
                return 0;
            }

            return frame.Stack[frame.Stack.Length - 1];
        }
    }
}
