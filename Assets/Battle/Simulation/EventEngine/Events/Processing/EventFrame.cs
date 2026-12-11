using Archeus.Battle.Buffers.Events;
using Archeus.Battle.Data.Events;

namespace Archeus.Battle.Events.Context
{
    public struct EventFrame
    {
        public uint ID;
        public BattleEvent Event;
        public BattleEventPhase Phase;
        public bool PhaseStarted;
        public ushort PendingVMContinuations;
        public int PendingPostRequests;
        public EventResolutionOutcome Outcome;
        public bool Completed;

        public bool Invalidated => Outcome is EventResolutionOutcome.Interrupted or EventResolutionOutcome.Cancelled;
        public bool Runnable => !Completed && PendingVMContinuations == 0 && PendingPostRequests == 0;

        public static EventFrame Start(uint id, BattleEvent evt) => new EventFrame
        {
            ID = id,
            Event = evt,
            Phase = InterceptionPolicy.Scope(evt.Type) == InterruptionScope.None
                ? BattleEventPhase.PreResolution : BattleEventPhase.Interception,
        };
    }
}
