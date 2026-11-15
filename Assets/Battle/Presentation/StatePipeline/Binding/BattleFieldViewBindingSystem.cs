using System.Collections.Generic;
using Archeus.Battle.Components.Ownership;
using Archeus.Battle.Components.Presentation;
using Archeus.Battle.Presentation;
using Archeus.Battle.Presentation.Presenters;
using Archeus.Battle.Presentation.State;
using Unity.Entities;
using UnityEngine;

namespace Archeus.Battle.Systems.Presentation
{
    [DisableAutoCreation]
    [UpdateInGroup(typeof(BattlePresentationGroup), OrderLast = true)]
    [UpdateAfter(typeof(PresentationUpdateImportSystem))]
    [UpdateAfter(typeof(TimelinePresentationExecutorSystem))]
    public partial class BattleFieldViewBindingSystem : SystemBase
    {
        private struct DesiredOccupant
        {
            public uint RuntimeID;
            public uint DefinitionID;
        }

        private readonly Dictionary<(BattleSide, FieldPosition), BattleFieldSlotPresenter> slots =
            new();

        private readonly Dictionary<(BattleSide, FieldPosition), DesiredOccupant> desired = new();

        private readonly HashSet<uint> boundRuntimeIDs = new();

        private readonly HashSet<uint> seenDesiredRuntimeIDs = new();

        private CharacterPresenterFactory factory;
        private ulong expectedBattleID;
        private bool initialFieldReady;

        public string Error { get; private set; }

        protected override void OnCreate()
        {
            RequireForUpdate<BattlePresentationState>();
            RequireForUpdate<PresentationMirrorRevision>();
        }

        public void Configure(CharacterPresenterFactory presenterFactory, ulong battleID)
        {
            ClearBinding();

            factory = presenterFactory;
            expectedBattleID = battleID;
        }

        public bool IsInitialFieldReady(ulong battleID)
        {
            return factory != null
                && expectedBattleID == battleID
                && initialFieldReady
                && Error == null;
        }

        public void ClearBinding()
        {
            foreach (BattleFieldSlotPresenter slot in slots.Values)
            {
                if (slot != null)
                    slot.ClearOccupant();
            }

            factory = null;
            expectedBattleID = 0;
            initialFieldReady = false;
            Error = null;

            desired.Clear();
            boundRuntimeIDs.Clear();
            seenDesiredRuntimeIDs.Clear();
            slots.Clear();
        }

        protected override void OnUpdate()
        {
            if (factory == null)
                return;

            initialFieldReady = false;
            Error = null;

            BattlePresentationState battle = SystemAPI.GetSingleton<BattlePresentationState>();

            PresentationMirrorRevision revision =
                SystemAPI.GetSingleton<PresentationMirrorRevision>();

            // Only work with the synchronized mirror for this battle.
            if (
                battle.BattleRuntimeID != expectedBattleID
                || revision.BattleRuntimeID != expectedBattleID
                || revision.Status != PresentationMirrorSyncStatus.Synchronized
            )
            {
                return;
            }

            if (!EnsureSlots())
                return;

            desired.Clear();
            boundRuntimeIDs.Clear();
            seenDesiredRuntimeIDs.Clear();

            bool sideALeadFound = false;
            bool sideBLeadFound = false;

            foreach (
                RefRO<CardPresentationState> projected in SystemAPI.Query<
                    RefRO<CardPresentationState>
                >()
            )
            {
                CardPresentationState card = projected.ValueRO;

                if (
                    card.CardType != RuntimeCardType.Character
                    || !card.Location.TryGetFieldPosition(out FieldPosition position)
                )
                {
                    continue;
                }

                if (!IsCharacterSlot(position))
                {
                    Error =
                        $"Character RuntimeID={card.RuntimeID} "
                        + $"occupies a non-character slot ({position}).";

                    return;
                }

                if (!seenDesiredRuntimeIDs.Add(card.RuntimeID))
                {
                    Error =
                        $"Character RuntimeID={card.RuntimeID} "
                        + "appears in multiple field slots.";

                    return;
                }

                var key = (card.Side, position);

                if (
                    !desired.TryAdd(
                        key,
                        new DesiredOccupant
                        {
                            RuntimeID = card.RuntimeID,
                            DefinitionID = card.DefinitionID,
                        }
                    )
                )
                {
                    Error = $"Multiple characters claim battlefield slot {key}.";
                    return;
                }

                if (!slots.ContainsKey(key))
                {
                    Error = $"No BattleFieldSlotPresenter was authored for {key}.";
                    return;
                }

                if (position == FieldPosition.Lead)
                {
                    if (card.Side == BattleSide.SideA)
                        sideALeadFound = true;

                    if (card.Side == BattleSide.SideB)
                        sideBLeadFound = true;
                }
            }

            // Clear old positions before assigning new ones.
            foreach (var pair in slots)
            {
                uint wanted = desired.TryGetValue(pair.Key, out DesiredOccupant occupant)
                    ? occupant.RuntimeID
                    : 0;

                if (pair.Value.OccupantRuntimeID != wanted)
                    pair.Value.ClearOccupant();
            }

            // Create missing instances, or retrieve cached ones.
            foreach (var pair in desired)
            {
                DesiredOccupant wanted = pair.Value;

                if (
                    !factory.TryGetOrCreate(
                        wanted.RuntimeID,
                        wanted.DefinitionID,
                        out _,
                        out string createError
                    )
                )
                {
                    Error = createError ?? $"Cannot create character {wanted.RuntimeID}.";

                    return;
                }

                if (!factory.TryGetPresenter(wanted.RuntimeID, out CharacterPresenter presenter))
                {
                    Error =
                        $"Character RuntimeID={wanted.RuntimeID} " + "was created but not cached.";

                    return;
                }

                BattleFieldSlotPresenter slot = slots[pair.Key];

                if (slot.Occupant != presenter)
                    slot.SetOccupant(presenter);

                boundRuntimeIDs.Add(wanted.RuntimeID);
            }

            // Hide characters that are no longer fielded.
            // Keep their GameObjects cached for redeployment.
            factory.HideExcept(boundRuntimeIDs);

            if (!sideALeadFound || !sideBLeadFound)
                return;

            var sideAKey = (BattleSide.SideA, FieldPosition.Lead);

            var sideBKey = (BattleSide.SideB, FieldPosition.Lead);

            initialFieldReady =
                desired.TryGetValue(sideAKey, out DesiredOccupant a)
                && desired.TryGetValue(sideBKey, out DesiredOccupant b)
                && slots.TryGetValue(sideAKey, out BattleFieldSlotPresenter aSlot)
                && slots.TryGetValue(sideBKey, out BattleFieldSlotPresenter bSlot)
                && aSlot.OccupantRuntimeID == a.RuntimeID
                && bSlot.OccupantRuntimeID == b.RuntimeID
                && aSlot.Occupant != null
                && aSlot.Occupant.gameObject.activeInHierarchy
                && bSlot.Occupant != null
                && bSlot.Occupant.gameObject.activeInHierarchy;
        }

        private bool EnsureSlots()
        {
            bool refresh = slots.Count == 0;

            if (!refresh)
            {
                foreach (BattleFieldSlotPresenter slot in slots.Values)
                {
                    if (slot == null)
                    {
                        refresh = true;
                        break;
                    }
                }
            }

            if (!refresh)
                return true;

            slots.Clear();

            BattleFieldSlotPresenter[] found = Object.FindObjectsByType<BattleFieldSlotPresenter>(
                FindObjectsInactive.Include,
                FindObjectsSortMode.None
            );

            foreach (BattleFieldSlotPresenter slot in found)
            {
                var key = (slot.Side, slot.Position);

                if (!slots.TryAdd(key, slot))
                {
                    Error = $"Duplicate scene-authored battlefield slot: {key}.";

                    slots.Clear();
                    return false;
                }
            }

            if (slots.Count == 0)
            {
                Error =
                    "No BattleFieldSlotPresenter objects exist " + "in the loaded battle scene.";

                return false;
            }

            return true;
        }

        private static bool IsCharacterSlot(FieldPosition position)
        {
            return position == FieldPosition.Lead
                || position == FieldPosition.AttackingForceSlot1
                || position == FieldPosition.AttackingForceSlot2
                || position == FieldPosition.AttackingForceSlot3;
        }

        protected override void OnDestroy()
        {
            ClearBinding();
        }
    }
}
