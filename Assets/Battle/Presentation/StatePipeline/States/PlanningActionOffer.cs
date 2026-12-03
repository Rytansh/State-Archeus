using System;
using Archeus.Battle.Data.Actions;
using Archeus.Battle.Scheduling;

namespace Archeus.Battle.Presentation.State
{
    // Immutable by convention, like the existing ActionOrderSnapshot arrays.
    // No ECS Entity handles or program indices cross the presentation boundary.
    public sealed class PlanningActionOffer
    {
        public uint SourceRuntimeID;
        public uint DefinitionID;
        public CharacterActionType ActionType;
        public ActionTargetMode TargetMode;
        public int EnergyCost;
        public bool Enabled;
        public uint[] EligibleTargets = Array.Empty<uint>();

        public bool RequiresPrimaryTarget => TargetMode == ActionTargetMode.SingleEnemy
            || TargetMode == ActionTargetMode.SingleAlly;

        public bool AllowsTarget(uint id) => id != 0 && Array.IndexOf(EligibleTargets, id) >= 0;
    }
}
