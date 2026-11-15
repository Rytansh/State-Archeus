using System;
using System.Collections.Generic;
using Archeus.Battle.Buffers.Presentation;
using Archeus.Battle.Presentation.State;

namespace Archeus.Game.Bootstrap
{
    public sealed class BattlePresentationBridge
    {
        private readonly Queue<PresentationFact> pendingFacts = new();
        private readonly Queue<ulong> pendingReversions = new();
        private PresentationStateSnapshot latestStateSnapshot;
        private readonly Queue<PresentationStateUpdate> pendingStateUpdates = new();
        private readonly Queue<ulong> pendingStateRecoveryRequests = new();
        private readonly HashSet<ulong> queuedStateRecoveryRequests = new();

        public int PendingFactCount => pendingFacts.Count;
        public int PendingStateUpdateCount => pendingStateUpdates.Count;
        public int PendingStateRecoveryRequestCount => pendingStateRecoveryRequests.Count;

        public void InvalidateProvisionalPresentation(ulong battleID)
        {
            Filter(pendingFacts, fact => fact.FactMetadata.BattleRuntimeID != battleID);
            Filter(pendingStateUpdates, update => update.BattleRuntimeID != battleID);
            if (
                latestStateSnapshot != null
                && latestStateSnapshot.Battle.BattleRuntimeID == battleID
            )
                latestStateSnapshot = null;
            pendingReversions.Enqueue(battleID);
            RequestStateRecovery(battleID);
        }

        /// <summary>Discard transport data for one terminated battle, including recovery/reversion.</summary>
        public void ClearBattle(ulong battleID)
        {
            Filter(pendingFacts, fact => fact.FactMetadata.BattleRuntimeID != battleID);
            Filter(pendingStateUpdates, update => update.BattleRuntimeID != battleID);
            Filter(pendingReversions, id => id != battleID);
            Filter(pendingStateRecoveryRequests, id => id != battleID);
            queuedStateRecoveryRequests.Remove(battleID);
            if (
                latestStateSnapshot != null
                && latestStateSnapshot.Battle.BattleRuntimeID == battleID
            )
                latestStateSnapshot = null;
        }

        private static void Filter<T>(Queue<T> queue, Func<T, bool> keep)
        {
            int count = queue.Count;
            for (int i = 0; i < count; i++)
            {
                T item = queue.Dequeue();
                if (keep(item))
                    queue.Enqueue(item);
            }
        }

        public bool TryTakeReversion(out ulong battleID)
        {
            if (pendingReversions.Count == 0)
            {
                battleID = default;
                return false;
            }
            battleID = pendingReversions.Dequeue();
            return true;
        }

        public void Publish(in PresentationFact fact) => pendingFacts.Enqueue(fact);

        public bool TryConsume(out PresentationFact fact)
        {
            if (pendingFacts.Count > 0)
            {
                fact = pendingFacts.Dequeue();
                return true;
            }
            fact = default;
            return false;
        }

        public void PublishStateSnapshot(PresentationStateSnapshot snapshot)
        {
            if (snapshot == null)
                throw new ArgumentNullException(nameof(snapshot));
            latestStateSnapshot = snapshot;
        }

        public bool TryTakeLatestStateSnapshot(out PresentationStateSnapshot snapshot)
        {
            snapshot = latestStateSnapshot;
            if (snapshot == null)
                return false;
            latestStateSnapshot = null;
            return true;
        }

        public bool TryConsumeStateUpdate(out PresentationStateUpdate update)
        {
            if (pendingStateUpdates.Count > 0)
            {
                update = pendingStateUpdates.Dequeue();
                return true;
            }
            update = null;
            return false;
        }

        public void RequestStateRecovery(ulong battleRuntimeID)
        {
            if (queuedStateRecoveryRequests.Add(battleRuntimeID))
                pendingStateRecoveryRequests.Enqueue(battleRuntimeID);
        }

        public bool TryTakeStateRecoveryRequest(out ulong battleRuntimeID)
        {
            if (pendingStateRecoveryRequests.Count == 0)
            {
                battleRuntimeID = default;
                return false;
            }
            battleRuntimeID = pendingStateRecoveryRequests.Dequeue();
            queuedStateRecoveryRequests.Remove(battleRuntimeID);
            return true;
        }

        public void RequeueStateRecoveryRequest(ulong battleRuntimeID) =>
            RequestStateRecovery(battleRuntimeID);

        public void PublishRecoveryStateSnapshot(PresentationStateSnapshot snapshot)
        {
            if (snapshot == null)
                throw new ArgumentNullException(nameof(snapshot));
            pendingStateUpdates.Clear();
            latestStateSnapshot = snapshot;
        }

        public void PublishActionOrderStateUpdate(
            ulong battleID,
            ulong revision,
            ActionOrderSnapshot state
        ) => pendingStateUpdates.Enqueue(new ActionOrderStateUpdate(battleID, revision, state));

        public void PublishBattleStateUpdate(
            ulong battleRuntimeID,
            ulong revision,
            in BattlePresentationState state
        ) =>
            pendingStateUpdates.Enqueue(
                new BattlePresentationStateUpdate(battleRuntimeID, revision, in state)
            );

        public void PublishCharacterStateUpdate(
            ulong battleRuntimeID,
            ulong revision,
            in CharacterPresentationState state
        ) =>
            pendingStateUpdates.Enqueue(
                new CharacterPresentationStateUpdate(battleRuntimeID, revision, in state)
            );

        public void PublishCardStateUpdate(
            ulong battleRuntimeID,
            ulong revision,
            in CardPresentationState state
        ) =>
            pendingStateUpdates.Enqueue(
                new CardPresentationStateUpdate(battleRuntimeID, revision, in state)
            );

        public void PublishHandStateUpdate(
            ulong battleRuntimeID,
            ulong revision,
            in HandPresentationState state
        ) =>
            pendingStateUpdates.Enqueue(
                new HandPresentationStateUpdate(battleRuntimeID, revision, in state)
            );

        public void PublishPlayerStateUpdate(
            ulong battleRuntimeID,
            ulong revision,
            in PlayerPresentationState state
        ) =>
            pendingStateUpdates.Enqueue(
                new PlayerPresentationStateUpdate(battleRuntimeID, revision, in state)
            );

        public void Clear()
        {
            pendingFacts.Clear();
            pendingReversions.Clear();
            latestStateSnapshot = null;
            pendingStateUpdates.Clear();
            pendingStateRecoveryRequests.Clear();
            queuedStateRecoveryRequests.Clear();
        }
    }
}
