using Sentinel.Contracts;
using Sentinel.Domain;
using Sentinel.Domain.Entities;

namespace Sentinel.UnitTests.Domain;

[Trait("Category", "Unit")]
public sealed class IncidentStateTests
{
    [Fact]
    public void IncidentState_Always_Has25States() => Enum.GetValues<IncidentState>().Length.ShouldBe(25);

    [Fact]
    public void IncidentTransitions_Always_Has37Allowed() => IncidentTransitions.Count.ShouldBe(37);

    [Fact]
    public void TransitionTo_NotAllowed_ThrowsInvalidTransition()
    {
        var incident = new Incident { State = IncidentState.Detected };
        Should.Throw<InvalidTransitionException>(() => incident.TransitionTo(IncidentState.Resolved));
    }

    [Fact]
    public void TransitionTo_Allowed_ChangesState()
    {
        var incident = new Incident { State = IncidentState.Detected };
        incident.TransitionTo(IncidentState.Investigating);
        incident.State.ShouldBe(IncidentState.Investigating);
    }

    [Fact]
    public void IncidentEventTypes_Always_Has18DistinctNames() => IncidentEventTypes.All.Distinct().Count().ShouldBe(18);
}
