using Levee;

namespace Examples.Domain;

/// <summary>A team's own id: notes are keyed by a Guid too, so a team's id is a type of its own, and each names one root.</summary>
public readonly record struct TeamId(Guid Value);

// begin-snippet: team-root
/// <summary>
/// A team and its members, each a row of a table of its own, so the database holds what a team's member list can't hold
/// on the team's row: one membership per email (a unique index). A member is changed only through its team, whose version
/// covers every member.
/// </summary>
public sealed class Team : IAggregateRoot
{
    private readonly List<Member> _members = [];

    private Team(TeamId id, string tenant, string name)
    {
        Id = id;
        Tenant = tenant;
        Name = name;
    }

    public TeamId Id { get; private set; }

    public string Tenant { get; private set; }

    public string Name { get; private set; }

    public uint Version { get; private set; }

    public IReadOnlyList<Member> Members => _members.AsReadOnly();

    public static Team Form(TeamId id, string tenant, string name) => new(id, tenant, name);

    public void Rename(string name) => Name = name;

    public Result<Member> Add(Guid id, string email)
    {
        var address = email.Trim().ToLowerInvariant();
        if (_members.Any(m => m.Email == address))
        {
            return Error.Conflict("member.taken", "That email is already a member of the team.");
        }
        var member = new Member(id, Id, Tenant, address);
        _members.Add(member);
        return member;
    }

    /// <summary>Takes a member off the team; not the team's last lead (<see cref="StepDown"/>).</summary>
    public Result<Unit> Remove(Guid member)
    {
        if (_members.Find(m => m.Id == member) is not { } leaving)
        {
            return Unit.Value;
        }
        if (LastLead(leaving) is { } refused)
        {
            return refused;
        }
        _members.Remove(leaving);
        return Unit.Value;
    }

    public bool Promote(Guid member) => _members.Find(m => m.Id == member) is { } found && found.Promote();

    /// <summary>
    /// A team with a lead keeps one: a rule over several members' rows, held here because every change to any of them is a
    /// change of the team, so of two concurrent changes that would each leave the other the last lead, one is stale and,
    /// tried again, refused. Every way a lead leaves (stepping down, being removed) asks it.
    /// </summary>
    public Result<Unit> StepDown(Guid member)
    {
        if (_members.Find(m => m.Id == member) is not { Lead: true } lead)
        {
            return Unit.Value;
        }
        if (LastLead(lead) is { } refused)
        {
            return refused;
        }
        lead.StepDown();
        return Unit.Value;
    }

    private Error? LastLead(Member leaving) =>
        leaving.Lead && !_members.Any(m => m != leaving && m.Lead) ? Error.Conflict("team.lead", "A team keeps a lead.") : null;
}

// end-snippet

// begin-snippet: team-member
/// <summary>A member of a team: its scope is its team's, set as the team adds it.</summary>
public sealed class Member
{
    internal Member(Guid id, TeamId teamId, string tenant, string email)
    {
        Id = id;
        TeamId = teamId;
        Tenant = tenant;
        Email = email;
    }

    public Guid Id { get; private set; }

    public TeamId TeamId { get; private set; }

    public string Tenant { get; private set; }

    [Personal]
    public string Email { get; private set; }

    public bool Lead { get; private set; }

    /// <summary>A value on the member's own row: its columns, audited as each changes.</summary>
    public Standing Standing { get; private set; } = new("member");

    internal bool Promote()
    {
        Lead = true;
        Standing = new("lead");
        return true;
    }

    internal void StepDown()
    {
        Lead = false;
        Standing = new("member");
    }
}

public sealed record Standing(string Rank);
// end-snippet
