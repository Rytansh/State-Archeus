using Archeus.Battle.Buffers.Actions;
using Archeus.Battle.Buffers.Events;
using Archeus.Battle.Components.Turns;
using Archeus.Battle.Components.Core;
using Archeus.Battle.Components.Stats;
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
            uint ownerID, int order, in BehaviourReference instance, uint alias, in BattleEvent evt,
            bool writing = false, bool useLiveAction = true)
        {
            if (alias == GameplayMemoryOperands.Instance)
            {
                return order >= 0 && memory.TryGetScope(instance.MemoryScope, out var owned)
                    && owned.Kind == GameplayMemoryScopeKind.Behaviour && owned.OwnerID == ownerID
                    && owned.OriginID == BehaviourRegistration.Identity(ownerID, order) ? owned.ID : 0;
            }

            if (alias == GameplayMemoryOperands.Action || alias == GameplayMemoryOperands.CausingAction)
            {
                bool completion = evt.Type == BattleEventType.ActionCompleted;
                if (alias == GameplayMemoryOperands.Action && (useLiveAction || completion) && (!writing || !completion))
                    return FindActionScope(actions, evt.ActionData.ActionExecutionID);
                if (alias == GameplayMemoryOperands.CausingAction && !writing && IsDeathEvent(evt.Type))
                    return FindActionScope(actions, CausingAction(in evt));
                return 0;
            }

            GameplayMemoryScope scope;
            if (alias == GameplayMemoryOperands.Origin)
            {
                if (writing || !MatchesProvider(memory, in instance, in evt)
                    || !memory.TryGetScope(evt.Provider.ID, out scope))
                    return 0;
            }
            else if (!memory.TryResolveBinding(ownerID, order, alias, writing, out scope))
                return 0;

            if (!scope.Retiring)
                return scope.ID;
            bool terminal = evt.Type is BattleEventType.SkillExpired or BattleEventType.EffectExpired
                or BattleEventType.EffectRemoved or BattleEventType.BehaviourExpired;
            return !writing && terminal && scope.ID == evt.Provider.ID && MatchesProvider(memory, in instance, in evt)
                ? scope.ID : 0;
        }

        private static bool MatchesProvider(GameplayMemoryStore memory, in BehaviourReference instance, in BattleEvent evt) =>
            evt.Provider.IsSet && evt.Provider.Equals(instance.Provider)
            && memory.TryGetProvider(evt.Provider.ID, evt.Provider.Kind, out var verified) && verified.Equals(evt.Provider);

        private static ulong FindActionScope(DynamicBuffer<ActionExecutionState> actions, uint actionID)
        {
            if (!actions.IsCreated || actionID == 0)
                return 0;
            int index = ActionResolution.Find(actions, actionID);
            return index >= 0 ? actions[index].MemoryScope : 0;
        }

        private static bool IsDeathEvent(BattleEventType type) =>
            type is BattleEventType.DeathRequested or BattleEventType.DeathResolved or BattleEventType.EntityKilled;

        private static uint CausingAction(in BattleEvent evt)
        {
            var action = evt.Payload.Lifecycle.CausingAction;
            return action.HasActionContext ? action.ActionExecutionID : action.CausingExecutionID;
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
                frame.ControlRegistration, in context.MemoryInstance, binding, in evt,
                GameplayMemoryOperands.IsWrite(opcode), context.EmissionContext.ActionData.HasActionContext);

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
                case GameplayReference.GameplaySource: return Character(em, frame.GameplaySource);
                case GameplayReference.CausalSource: return Character(em, evt.CausalSource);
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
                    return GameplayValue.FromID(GameplayValueType.Action, CausingAction(in evt));
                case GameplayReference.CausingOperation:
                    return GameplayValue.FromID(GameplayValueType.Operation, evt.Payload.Lifecycle.CausingOperationID);
                case GameplayReference.Operation:
                    return GameplayValue.FromID(GameplayValueType.Operation, evt.ExecutionData.OperationID);
                case GameplayReference.InterruptedOperation:
                    return GameplayValue.FromID(GameplayValueType.Operation, evt.Payload.Interruption.OperationID);
                case GameplayReference.Behaviour:
                    return GameplayValue.FromID(GameplayValueType.Runtime, context.EmissionContext.OriginatingBehaviour.InstanceID);
                case GameplayReference.OriginatingBehaviour:
                    return GameplayValue.FromID(GameplayValueType.Runtime, evt.OriginatingBehaviour.InstanceID);
                case GameplayReference.OriginatingTrigger:
                    return GameplayValue.FromInteger(evt.OriginatingBehaviour.IsSet ? evt.OriginatingBehaviour.TriggerIndex : -1);
                case GameplayReference.Origin:
                    return GameplayValue.FromID(GameplayValueType.Runtime, evt.Provider.ID);
                case GameplayReference.Grant:
                    return GameplayValue.FromID(GameplayValueType.Runtime, context.EmissionContext.ExecutionProvider.ID);
                case GameplayReference.Effect:
                    return GameplayValue.FromID(GameplayValueType.Runtime,
                        evt.Provider.Kind == GameplayMemoryScopeKind.Effect && evt.Provider.ID == evt.Payload.Effect.InstanceID
                            ? evt.Provider.ID : 0);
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
            uint id = (uint)reference.ID;
            var character = context.CharacterReferences.IsCreated
                ? context.CharacterReferences.TryGetValue(id, out var cached) ? cached : Entity.Null
                : BattlefieldQueries.ResolveCharacter(context.Entities, context.Battle, id);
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
            if (context.ActionTotals.IsCreated && evt.ActionData.ActionExecutionID != 0)
                foreach (var total in context.ActionTotals)
                {
                    if (total.ActionID != evt.ActionData.ActionExecutionID || (byTarget && target != total.TargetID))
                        continue;
                    if (kind != ActionTotal.TargetsHit || total.WasHit)
                        count++;
                    sum += kind switch
                    {
                        ActionTotal.Damage => total.Damage,
                        ActionTotal.HealthLost => total.HealthLost,
                        ActionTotal.HealingRequested => total.HealingRequested,
                        ActionTotal.HealthRestored => total.HealthRestored,
                        _ => 0f,
                    };
                }
            return kind is ActionTotal.TargetsHit or ActionTotal.TargetsAffected ? GameplayValue.FromInteger(count) : GameplayValue.FromFloat(sum);
        }
    }
}
