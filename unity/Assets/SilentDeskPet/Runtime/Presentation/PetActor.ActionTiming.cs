using SilentDeskPet.Core;

namespace SilentDeskPet.Presentation
{
    public sealed partial class PetActor
    {
        static float ActionPlaybackRate(ActionDefinition entry)
        {
            // These two idle clips lean the head in opposite directions. Slow their
            // complete timelines so both the lean and the return retain their easing.
            return entry!=null && (entry.Id=="action.003" || entry.Id=="action.005") ? .5f : 1f;
        }
    }
}
