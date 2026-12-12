using Archeus.Battle.Buffers.Events;
using Archeus.Battle.Components.Combat;
using Archeus.Battle.Scheduling;
using Archeus.Battle.Components.Ownership;
using Archeus.Battle.Components.Stats;
using Archeus.Battle.Components.Tags;
using Archeus.Content.Blobs;
using Unity.Entities;
using Archeus.Battle.VM.Execution;

public static class CardEntityBuilder
{
    public static Entity CreateCharacterEntity(
        EntityCommandBuffer ecb,
        in CardEntityComponents components,
        ref CharacterDefinitionBlob definition
    )
    {
        Entity character = ecb.CreateEntity();

        AddCommonComponentsToCardEntity(ecb, character, components);

        ecb.AddComponent<CharacterTag>(character);
        ecb.AddComponent<Dead>(character);
        ecb.SetComponentEnabled<Dead>(character, false);

        ecb.AddComponent(
            character,
            new CharacterRuntimeStatBaseline
            {
                Attack = definition.CharacterBlobBaseStats.Attack,
                Defense = definition.CharacterBlobBaseStats.Defense,
                MaxHealth = definition.CharacterBlobBaseStats.MaxHealth,

                CritRATE = definition.CharacterBlobBaseStats.CritRATE,
                CritDMG = definition.CharacterBlobBaseStats.CritDMG,

                DOTDMGBonus = definition.CharacterBlobBaseStats.DOTDMGBonus,
                Authority = definition.CharacterBlobBaseStats.Authority,
                Initiative = definition.CharacterBlobBaseStats.Initiative,
                Stability = definition.CharacterBlobBaseStats.Stability,
                Observation = definition.CharacterBlobBaseStats.Observation,
                Reactivity = definition.CharacterBlobBaseStats.Reactivity,

                ALLDMGBonus = definition.CharacterBlobBaseStats.ALLDMGBonus,
            }
        );

        ecb.AddComponent(
            character,
            new CurrentHealth { Value = definition.CharacterBlobBaseStats.MaxHealth }
        );

        AddBehaviourData(ecb, character, ref definition.BehaviourIndices, default);
        ecb.AddBuffer<ActiveEffect>(character);
        var actions = ecb.AddBuffer<ActionProgramBinding>(character);
        for (int i = 0; i < definition.Actions.Length; i++)
            actions.Add(definition.Actions[i]);

        return character;
    }

    public static Entity CreateSkillEntity(
        EntityCommandBuffer ecb,
        in CardEntityComponents components,
        ref SkillDefinitionBlob definition
    )
    {
        Entity skill = ecb.CreateEntity();

        AddCommonComponentsToCardEntity(ecb, skill, components);

        ecb.AddComponent<SkillTag>(skill);
        AddBehaviourData(ecb, skill, ref definition.BehaviourIndices,
            new BehaviourOrigin { Kind = BehaviourOriginKind.Skill, InstanceID = components.RuntimeID });

        ecb.AddComponent(
            skill,
            new SkillRuntimeStatBaseline
            {
                Attack = definition.SkillBlobBaseStats.Attack,
                Defense = definition.SkillBlobBaseStats.Defense,
                Health = definition.SkillBlobBaseStats.Health,
            }
        );

        return skill;
    }

    private static void AddBehaviourData(EntityCommandBuffer ecb, Entity card, ref BlobArray<int> definitions, BehaviourOrigin origin)
    {
        ecb.AddComponent(card, new BehaviourRegistrationCounter { LastID = definitions.Length });
        var behaviours = ecb.AddBuffer<BehaviourReference>(card);
        var states = ecb.AddBuffer<BehaviourRuntimeState>(card);
        for (int i = 0; i < definitions.Length; i++)
        {
            behaviours.Add(new BehaviourReference
            {
                BehaviourIndex = definitions[i], RegistrationID = i + 1, Origin = origin,
            });
            states.Add(default);
        }
    }

    private static void AddCommonComponentsToCardEntity(
        EntityCommandBuffer ecb,
        Entity card,
        in CardEntityComponents components
    )
    {
        ecb.AddComponent(card, new CardDefinitionID { Value = components.DefinitionID });
        ecb.AddComponent(card, new CardRuntimeID { Value = components.RuntimeID });
        ecb.AddComponent(card, new CardOwner { Player = components.Owner });
        ecb.AddComponent(card, new OwnedBattle { Battle = components.Battle });
        ecb.AddComponent(card, components.SideAssignment);
        ecb.AddComponent<CardMemoryScope>(card);
    }
}
