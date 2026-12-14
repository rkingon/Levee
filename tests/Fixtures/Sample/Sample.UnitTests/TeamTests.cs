using Sample.Domain;

namespace Sample.UnitTests;

/// <summary>A team in memory: its members change only through its own methods.</summary>
public sealed class TeamTests
{
    [Fact]
    public void A_teams_members_are_a_view_no_caller_can_change()
    {
        var team = Team.Form(new TeamId(Guid.CreateVersion7()), "acme", "crew");
        Assert.True(team.Add(Guid.CreateVersion7(), "ada@example.com").IsSuccess);

        var members = Assert.IsAssignableFrom<ICollection<Sample.Domain.Member>>(team.Members);

        Assert.True(members.IsReadOnly);
        Assert.Throws<NotSupportedException>(members.Clear);
        Assert.Single(team.Members);
    }
}
