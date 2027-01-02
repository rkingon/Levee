namespace Levee;

/// <summary>
/// What the catalog refuses as it's made, before the first operation: LEVEE104, LEVEE105 and LEVEE116 again, from the wire's
/// own metadata, for whatever the build didn't see. The same language checks hold a process's step result at
/// run time, since a process's types aren't in the catalog. The contract language's own refusals (a choice's case, an enum,
/// a retired name) stay in <see cref="ContractLanguage"/>, which the analyzer compiles too.
/// </summary>
internal static class ContractChecks
{
    private const string Area = "Clients, catalog & MCP";

    private const string Language = " Fix: values, lists and dictionaries of them, plain positional records whose members are their parameters, and an "
        + "abstract record with no members whose [JsonDerivedType] subtypes are such records (LEVEE104).";

    public static readonly StartupCheck ReadAnswersSecret = new(Area,
        "{0} only reads, but its {1}'s {2} is a [Secret], which is shown once: a read answers it every time. "
        + "Fix: personal data is [property: Personal], kept out of the audit and outcomes but answered; a secret is answered only by the write "
        + "that makes it, in a result no read answers (LEVEE116).");

    public static readonly StartupCheck ExternalUnheld = new(Area,
        "{0} acts outside the platform (Effects.External) and declares Idempotency.{1}, but what it did there no rollback undoes, "
        + "and a request is retried, a job and a process run at least once. Fix: declare Idempotency.Idempotent: through Levee.Http each act at a "
        + "vendor is harmless to repeat by construction: an action that only reads, one idempotent by what it is, or one held by the vendor's "
        + "idempotency key taken from this operation's input (LEVEE105).");

    public static readonly StartupCheck NamedTwice = new(Area,
        "Two operations are named {0}: {1} and {2}, and a name is one operation's on every surface. "
        + "Fix: rename the app's own, its name what its clients already call kept by the other's; a module of Levee's own composed twice is referenced at one release (LEVEE103).");

    public static readonly StartupCheck ToolNamedTwice = new(Area,
        "{0} and {1} would both be the MCP tool {2} (each dot an underscore): {3} and {4}. "
        + "Fix: rename the app's own so the two differ apart from where a dot and an underscore stand (LEVEE103).");

    public static readonly StartupCheck ToolNameTooLong = new(Area,
        "{0} ({1}) is the MCP tool {2}, longer than the 64 characters a tool's name may be. Fix: a shorter name, at most 64 characters with each dot an underscore (LEVEE103).");

    public static readonly StartupCheck DestructiveUnfit = new(Area,
        "{0} declares Destructive and {1}. Fix: a destructive operation is a write a person approves call by call: Idempotency.Idempotent or Conflicts, no [Secret] in its input; "
        + "or take Destructive off a read (LEVEE260).");

    public static readonly StartupCheck ParentLevelActs = new(Area,
        "{0} runs at a parent's level (Level = ScopeLevel.Parent) and {1}. Fix: {2} (LEVEE124).");

    public static readonly StartupCheck JoinUnfit = new(Area,
        "{0} joins its caller to a partition (Joins = Join.{1}) and {2}. Fix: {3} (LEVEE129).");

    public static readonly StartupCheck EndUnfit = new(Area,
        "{0} ends its partition (EndsPartition = true) and {1}. Fix: {2} (LEVEE293).");

    public static readonly StartupCheck WordUnfit = new(Area,
        "The access word '{0}' is described by an [assembly: AccessWord] that can't be shown to a person consenting: {1}. "
        + "Fix: one line, written to them, [assembly: AccessWord(\"{0}\", \"<YourLine>\")] (LEVEE154).");

    public static readonly StartupCheck WordDescribedTwice = new(Area,
        "The access word '{0}' is described {1} times, and a person consenting reads one line for it. "
        + "Fix: keep one [assembly: AccessWord(\"{0}\", \"<YourLine>\")], in the project whose own operations declare it (LEVEE154).");

    public static readonly StartupCheck WordUndeclared = new(Area,
        "The access word '{0}' is described, and no operation of the catalog declares it, so its line describes nothing a caller can be granted. "
        + "Fix: remove the [assembly: AccessWord] describing '{0}', or name the word its operations declare (LEVEE154).");

    public static readonly StartupCheck NotInLanguage = new(Area, "{0} isn't in the contract language." + Language);

    public static readonly StartupCheck NotOwnRecord = new(Area, "{0} is {1}'s, not the contract's own." + Language
        + "; a record several Contracts projects carry is declared once, [SharedRecord], in a Contracts project they reference");

    public static readonly StartupCheck JsonAttribute = new(Area, "{0} carries [{1}]." + Language);

    public static readonly StartupCheck NotAChoice = new(Area,
        "{0} isn't a choice of shapes the wire reads: no members, no base, each subtype deriving from it with a discriminator." + Language);

    public static readonly StartupCheck RecordBase = new(Area, "{0} derives from {1}: a record's only base is the choice of shapes that names it." + Language);

    public static readonly StartupCheck NotPositional = new(Area,
        "{0} has a member or constructor besides its parameters, or a JSON attribute on one." + Language);

    public static readonly StartupCheck ManyDimensionalArray = new(Area, "{0} is a many-dimensional array. Fix: an array of arrays (LEVEE104).");

    public static readonly StartupCheck DictionaryKey = new(Area, "{0} is keyed by {1}. Fix: key it by a string, number, Guid, date or enum (LEVEE104).");

    public static readonly StartupCheck DefaultNull = new(Area,
        "{0}.{1} defaults to null, which the member doesn't take, so what a caller that leaves it out is read as can't be written back. "
        + "Fix: make it nullable, or default to a value (LEVEE104).");

    public static readonly StartupCheck DefaultChanged = new(Area,
        "{0}.{1} defaults to {2}, which the wire writes as {3} and reads back as something else. Fix: a default the wire writes as itself, or none (LEVEE104).");

    public static readonly StartupCheck DefaultUnwritable = new(Area,
        "{0}.{1} defaults to a value the wire can't write and read back ({2}). Fix: a default the wire writes as itself, or none (LEVEE104).");

    public static readonly RunTimeCheck UnsetValueObject = new("Value objects",
        "A {0} written to the wire is default({0}), never made by its own parse, and its converter wrote {1}, not the {2} its "
        + "[ValueObject] says it's written as. Fix: make every {0} through its parse (TryParse), never default or new {0}(); a member "
        + "that may have none is a {0}? left null.");

    public static readonly StartupCheck ValueObjectEnum = new(Area,
        "{0} is a value object written as the enum {1}, whose names the catalog doesn't show through it. Fix: make the member's "
        + "type {1} itself, or write the value object as a string, [ValueObject(typeof(string))] (LEVEE104).");
}
