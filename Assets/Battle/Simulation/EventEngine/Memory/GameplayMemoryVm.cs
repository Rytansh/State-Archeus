using Archeus.Battle.Buffers.Actions;
using Archeus.Battle.Buffers.Events;
using Archeus.Battle.Components.Turns;
using Archeus.Battle.Components.Core;
using Archeus.Battle.Data.Events;
using Archeus.Battle.Data.VM;
using Archeus.Battle.Presentation.State;
using Archeus.Battle.Runtime;
using Archeus.Battle.Scheduling;
using Unity.Collections;
using Unity.Entities;

namespace Archeus.Battle.VM.Execution
{
    internal static class GameplayMemoryVm
    {
        internal static ulong ResolveScope(GameplayMemoryStore memory, DynamicBuffer<ActionExecutionState> actions,
            uint ownerID, int order, ulong instanceScope, uint alias, in BattleEvent evt)
        {
            if (alias == GameplayMemoryOperands.Instance)
                return instanceScope;
            if (alias == GameplayMemoryOperands.Action)
            {
                int index = ActionResolution.Find(actions, evt.ActionData.ActionExecutionID);
                return index >= 0 ? actions[index].MemoryScope : 0;
            }

            ulong id = alias == GameplayMemoryOperands.Origin ? evt.OriginInstanceID
                : memory.ResolveBinding(ownerID, order, alias);
            if (!memory.TryGetScope(id, out var scope))
                return 0;
            if (!scope.Retiring)
                return id;
            bool terminalEvent = evt.Type is BattleEventType.SkillExpired or BattleEventType.EffectExpired
                or BattleEventType.EffectRemoved or BattleEventType.BehaviourExpired;
            return evt.OriginInstanceID == id && terminalEvent ? id : 0;
        }

        public static bool Execute(in AbilityInstruction instruction, ref AbilityExecutionFrame frame,
            ref AbilityExecutionContext context, in BattleEvent evt)
        {
            uint name = unchecked((uint)instruction.A);
            uint binding = unchecked((uint)instruction.B);
            var type = (GameplayValueType)instruction.C;
            var opcode = instruction.Opcode;
            if (binding == GameplayMemoryOperands.Local)
                return Local(opcode, name, type, ref frame, ref context);

            bool keyed = GameplayMemoryOperands.IsKeyed(opcode);
            GameplayValue value = default;
            if (opcode is AbilityOpcode.StoreMemory or AbilityOpcode.StoreKeyed)
            {
                value = AbilityInterpreter.PopValue(ref frame);
                if (value.Type != type)
                    return false;
            }
            uint key = 0;
            if (keyed && opcode != AbilityOpcode.ClearKeys)
            {
                var reference = AbilityInterpreter.PopValue(ref frame);
                if (reference.Type != GameplayValueType.Character || (reference.ID == 0 && opcode != AbilityOpcode.NextKey))
                    return false;
                key = (uint)reference.ID;
            }
            if (frame.Faulted)
                return false;
            var memory = context.Memory;
            ulong scope = ResolveScope(memory, context.ActionExecutionStates, frame.ControlOwnerID,
                frame.ControlRegistration, context.InstanceMemoryScope, binding, in evt);

            switch (opcode)
            {
                case AbilityOpcode.LoadMemory:
                case AbilityOpcode.LoadKeyed:
                case AbilityOpcode.HasKey:
                    if (!memory.TryRead(scope, name, type, key, keyed, out value, out bool exists))
                        return false;
                    AbilityInterpreter.PushValue(ref frame, opcode == AbilityOpcode.HasKey ? GameplayValue.FromBoolean(exists) : value);
                    return true;
                case AbilityOpcode.StoreMemory:
                case AbilityOpcode.StoreKeyed:
                    return memory.TryWrite(scope, name, value, key, keyed);
                case AbilityOpcode.ResetMemory:
                case AbilityOpcode.RemoveKey:
                    return memory.Reset(scope, name, type, key, keyed);
                case AbilityOpcode.ClearKeys:
                    return memory.ClearKeys(scope, name, type);
                case AbilityOpcode.NextKey:
                    if (!memory.TryNextKey(scope, name, type, key, out uint next))
                        return false;
                    AbilityInterpreter.PushValue(ref frame, GameplayValue.FromID(GameplayValueType.Character, next));
                    return true;
                default:
                    return false;
            }
        }

        private static bool Local(AbilityOpcode opcode, uint name, GameplayValueType type,
            ref AbilityExecutionFrame frame, ref AbilityExecutionContext context)
        {
            ref var declarations = ref context.ContentRegistry.Value.AbilityPrograms[frame.ProgramIndex].InvocationMemory;
            for (int i = 0; i < declarations.Length; i++)
            {
                var declaration = declarations[i];
                if (declaration.NameID != name)
                    continue;
                if (declaration.Default.Type != type || i >= GameplayMemoryStore.MaximumLocals)
                    return false;
                switch (opcode)
                {
                    case AbilityOpcode.LoadMemory:
                        AbilityInterpreter.PushValue(ref frame,
                            i < frame.InvocationMemory.Length && frame.InvocationMemory[i].Type != GameplayValueType.Invalid
                                ? frame.InvocationMemory[i] : declaration.Default);
                        return true;
                    case AbilityOpcode.StoreMemory:
                        var value = AbilityInterpreter.PopValue(ref frame);
                        if (value.Type != type || !value.IsValid)
                            return false;
                        while (frame.InvocationMemory.Length <= i)
                            frame.InvocationMemory.Add(default);
                        frame.InvocationMemory[i] = value;
                        return true;
                    case AbilityOpcode.ResetMemory:
                        if (i < frame.InvocationMemory.Length)
                            frame.InvocationMemory[i] = default;
                        return true;
                    default:
                        return false;
                }
            }
            return false;
        }

        public static GameplayValue ReadReference(GameplayReference reference, in AbilityExecutionFrame frame,
            ref AbilityExecutionContext context, in BattleEvent evt)
        {
            EntityManager em = context.Entities;
            switch (reference)
            {
                case GameplayReference.Owner: return Character(em, frame.BehaviourOwner);
                case GameplayReference.Source: return Character(em, evt.Source);
                case GameplayReference.Target: return Character(em, evt.Target);
                case GameplayReference.ResponsibleCharacter:
                    return GameplayValue.FromID(GameplayValueType.Character, evt.Payload.Lifecycle.ResponsibleCharacterID);
                case GameplayReference.Turn:
                    uint turn = evt.Payload.Flow.HasTurn ? (uint)evt.Payload.Flow.Turn
                        : em.HasComponent<TurnCounter>(context.Battle) ? (uint)em.GetComponentData<TurnCounter>(context.Battle).CurrentTurn : 0;
                    return GameplayValue.FromID(GameplayValueType.Turn, turn);
                case GameplayReference.Phase:
                    return GameplayValue.FromInteger(em.HasComponent<BattleState>(context.Battle)
                        ? (long)em.GetComponentData<BattleState>(context.Battle).Phase : 0);
                case GameplayReference.Action:
                    return GameplayValue.FromID(GameplayValueType.Action, evt.ActionData.ActionExecutionID);
                case GameplayReference.CausingAction:
                    return GameplayValue.FromID(GameplayValueType.Action, evt.Payload.Lifecycle.CausingAction.ActionExecutionID);
                case GameplayReference.CausingOperation:
                    return GameplayValue.FromID(GameplayValueType.Operation, evt.Payload.Lifecycle.CausingOperationID);
                case GameplayReference.Operation:
                    return GameplayValue.FromID(GameplayValueType.Operation, evt.ExecutionData.OperationID);
                case GameplayReference.InterruptedOperation:
                    return GameplayValue.FromID(GameplayValueType.Operation, evt.Payload.Interruption.OperationID);
                case GameplayReference.Behaviour:
                    return GameplayValue.FromID(GameplayValueType.Runtime, context.EmissionContext.BehaviourInstanceID);
                case GameplayReference.Origin:
                    return GameplayValue.FromID(GameplayValueType.Runtime, evt.OriginInstanceID);
                case GameplayReference.Grant:
                    return GameplayValue.FromID(GameplayValueType.Runtime, context.EmissionContext.OriginInstanceID);
                case GameplayReference.Effect:
                    return GameplayValue.FromID(GameplayValueType.Runtime, evt.Payload.Effect.InstanceID);
                case GameplayReference.DeathOrdinal:
                    return GameplayValue.FromInteger(evt.Payload.Lifecycle.DeathOrdinal);
                default:
                    return default;
            }
        }

        private static GameplayValue Character(EntityManager entities, Entity entity) =>
            GameplayValue.FromID(GameplayValueType.Character,
                entities.HasComponent<Components.Tags.CharacterTag>(entity)
                    ? ActionOrderPublication.RuntimeID(entities, entity) : 0);

        public static bool SelectReference(ref AbilityExecutionFrame frame, ref AbilityExecutionContext context, GameplayValue reference)
        {
            if (reference.Type != GameplayValueType.Character || !reference.IsValid)
                return false;
            frame.Targets.Clear();
            if (reference.ID == 0)
                return true;
            var character = BattlefieldQueries.ResolveCharacter(context.Entities, context.Battle, (uint)reference.ID);
            if (character != Entity.Null)
                frame.Targets.Add(character);
            return true;
        }

        public static GameplayValue ReadActionTotal(ActionTotal kind, bool byTarget, in BattleEvent evt,
            ref AbilityExecutionFrame frame, ref AbilityExecutionContext context)
        {
            uint target = 0;
            if (byTarget)
            {
                var key = AbilityInterpreter.PopValue(ref frame);
                if (key.Type != GameplayValueType.Character)
                    return default;
                target = (uint)key.ID;
            }
            int count = 0;
            float sum = 0;
            if (context.ActionDamage.IsCreated && evt.ActionData.ActionExecutionID != 0)
                foreach (var total in context.ActionDamage)
                {
                    if (total.ActionID != evt.ActionData.ActionExecutionID || (byTarget && target != total.TargetID))
                        continue;
                    count++;
                    sum += kind == ActionTotal.HealthLost ? total.HealthLost : total.Damage;
                }
            return kind == ActionTotal.TargetsHit ? GameplayValue.FromInteger(count) : GameplayValue.FromFloat(sum);
        }
    }
}
