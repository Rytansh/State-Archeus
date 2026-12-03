using System.Collections.Generic;
using Archeus.Battle.Buffers.Presentation;
using Archeus.Battle.Presentation.Facts;
using Archeus.Battle.Presentation.Plans;
using Archeus.Battle.Presentation.State;
using Archeus.Core.Debugging;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace Archeus.Battle.Presentation.Presenters
{
    public sealed class CharacterVisibleStateReconciliation
    {
        private const float HealthEpsilon = 0.001f;

        public int Reconcile(
            EntityManager entityManager,
            EntityQuery characterStateQuery,
            PresentationExecutionPlan plan
        )
        {
            var expectedHealth = CollectExpectedHealth(plan);

            using NativeArray<Entity> entities = characterStateQuery.ToEntityArray(Allocator.Temp);

            int correctedCount = 0;
            int checkedCount = 0;

            foreach (Entity entity in entities)
            {
                var characterState = entityManager.GetComponentData<CharacterPresentationState>(
                    entity
                );

                if (!expectedHealth.TryGetValue(characterState.RuntimeID, out var expected))
                {
                    continue;
                }

                checkedCount++;

                var visible = entityManager.GetComponentData<CharacterVisibleState>(entity);

                if (math.abs(visible.Health - expected.Health) <= HealthEpsilon)
                {
                    continue;
                }

                float previousHealth = visible.Health;

                visible.Health = expected.Health;

                entityManager.SetComponentData(entity, visible);

                correctedCount++;

                Logging.Warn(
                    LogCategory.Presentation,
                    $"[VISIBLE STATE RECONCILE] "
                        + $"Action={plan.ActionExecutionID} | "
                        + $"Character={characterState.RuntimeID} | "
                        + $"Sequence={expected.Sequence} | "
                        + $"Health={previousHealth} -> {visible.Health}"
                );
            }

            Logging.Info(
                LogCategory.Presentation,
                $"[VISIBLE STATE RECONCILE COMPLETE] "
                    + $"Action={plan.ActionExecutionID} | "
                    + $"Checked={checkedCount} | "
                    + $"Corrected={correctedCount}"
            );

            return correctedCount;
        }

        private static Dictionary<uint, (ulong Sequence, float Health)> CollectExpectedHealth(
            PresentationExecutionPlan plan
        )
        {
            var expectedHealth = new Dictionary<uint, (ulong Sequence, float Health)>();

            foreach (PresentationFact fact in plan.SourceFacts)
            {
                if (!TryReadHealthAfter(in fact, out float health))
                    continue;

                uint targetID = fact.FactMetadata.TargetRuntimeID;
                ulong sequence = fact.FactMetadata.Sequence;

                if (
                    expectedHealth.TryGetValue(targetID, out var previous)
                    && previous.Sequence >= sequence
                )
                {
                    continue;
                }

                expectedHealth[targetID] = (sequence, health);
            }

            return expectedHealth;
        }

        private static bool TryReadHealthAfter(in PresentationFact fact, out float health)
        {
            switch (fact.FactType)
            {
                case PresentationFactType.DamageApplied:
                    health = fact.FactPayload.HitPayload.HealthAfter;
                    return true;

                default:
                    health = default;
                    return false;
            }
        }
    }
}
