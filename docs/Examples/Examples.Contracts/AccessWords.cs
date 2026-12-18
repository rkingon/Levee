using Levee;

// begin-snippet: access-word
// What a member lets a connected app do with each word a resource offers: the one line the consent page shows them.
[assembly: AccessWord("member", "Act as you in your tenant: anything a member can do there, its notes, bills, keys and connected services included.")]
// end-snippet

// What staff let a client they connect do: the platform's own work, which a member's consent never reaches.
[assembly: AccessWord("platform-admin", "Run the platform as staff: list tenants, set their plans, flags and retention, replay texts and grant staff.")]

// The top role's own word, which staff hold to found an organization or make an owner of one.
[assembly: AccessWord("owner", "Act as an owner: invite, register clients and run what only a tenant's or an organization's owner can.")]
