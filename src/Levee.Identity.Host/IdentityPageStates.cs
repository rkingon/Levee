using Levee.Web;

namespace Levee.Identity;

// What each sign-in page says, as the app's component is given it. A message is Levee's sentence, the page's to show or
// say its own way; a form is a PostTarget whose visible fields are the app's to write, by the names each member gives.

/// <summary>Sign-in, offering the declared methods; a form is null where its method isn't declared.</summary>
public sealed class LoginState
{
    internal LoginState(string? error, string? linking, PostTarget? passkey, PostTarget? email, string? emailHint, PostTarget? phone, string? phoneHint,
        PostTarget? password, IReadOnlyList<ProviderForm> external, string? register) =>
        (Error, Linking, Passkey, Email, EmailHint, Phone, PhoneHint, Password, External, Register) =
        (error, linking, passkey, email, emailHint, phone, phoneHint, password, external, register);

    /// <summary>Why the last try didn't sign in; null otherwise.</summary>
    public string? Error { get; }

    /// <summary>The provider of a login this browser chose to add to the account it signs into, while one waits; null otherwise.</summary>
    public string? Linking { get; }

    /// <summary>
    /// Sign-in with a passkey: its button alone, with <see cref="PasskeyScript"/> on the page, which runs the browser's
    /// ceremony and posts the form with what it proved. Null where passkeys aren't declared.
    /// </summary>
    public PostTarget? Passkey { get; }

    /// <summary>A code by email: an input named <c>Address</c>.</summary>
    public PostTarget? Email { get; }

    /// <summary>The address the client hinted (<c>login_hint</c>), for <see cref="Email"/>'s field alone: a prefill, nothing else.</summary>
    public string? EmailHint { get; }

    /// <summary>A code by text message: an input named <c>Address</c>, the number with its country code.</summary>
    public PostTarget? Phone { get; }

    /// <inheritdoc cref="EmailHint"/>
    public string? PhoneHint { get; }

    /// <summary>
    /// A password: inputs named <c>Name</c> (an email or a phone number where <see cref="Email"/> or <see cref="Phone"/> is
    /// offered, else a username, either way a username too) and <c>Password</c>.
    /// </summary>
    public PostTarget? Password { get; }

    /// <summary>Each external provider offered, a button each.</summary>
    public IReadOnlyList<ProviderForm> External { get; }

    /// <summary>Where an account is made, where passwords or passkeys are declared; null otherwise.</summary>
    public string? Register { get; }
}

/// <summary>An external provider offered, and the form that goes to it.</summary>
public sealed class ProviderForm
{
    internal ProviderForm(string displayName, PostTarget form) => (DisplayName, Form) = (displayName, form);

    /// <summary>The provider's name as the app gave it.</summary>
    public string DisplayName { get; }

    /// <summary>The form, a button alone.</summary>
    public PostTarget Form { get; }
}

/// <summary>
/// A one-time code sent to an address: entered here, or sent again. With no form, the page offers <see cref="SignIn"/>:
/// <see cref="Refused"/>, the address can't sign in here (or this visitor has asked for its hour's codes); otherwise the code's
/// sign-in ended.
/// </summary>
public sealed class CodeState
{
    internal CodeState(string? address, int perHour, string? error, bool refused, bool authenticator, PostTarget? verify, PostTarget? sendAgain, bool sixDigits, string signIn) =>
        (Address, PerHour, Error, Refused, Authenticator, Verify, SendAgain, SixDigits, SignIn) = (address, perHour, error, refused, authenticator, verify, sendAgain, sixDigits, signIn);

    /// <summary>
    /// The code is one Levee made, six digits, so its input may say so; false where its form is its maker's: the app's vendor's
    /// (<c>o.SignIn.SmsCodes(send, check)</c>, at most 32 characters) or an authenticator's (<see cref="Authenticator"/>).
    /// </summary>
    public bool SixDigits { get; }

    /// <summary>
    /// The code asked for is the one the person's own authenticator app (the token provider a password's second factor names)
    /// shows: nothing was sent, so there's no <see cref="Address"/> and nothing to send again, and it may be longer than six
    /// digits where the app's provider takes more.
    /// </summary>
    public bool Authenticator { get; }

    /// <summary>
    /// The address a code was sent to if it can sign in here: said the same whether it has an account, so never "sent". Null
    /// where there's no code's sign-in.
    /// </summary>
    public string? Address { get; }

    /// <summary>How many codes an address is sent in an hour at most.</summary>
    public int PerHour { get; }

    /// <summary>Why the code didn't sign in, why the address can't, or why no new code was sent; null otherwise.</summary>
    public string? Error { get; }

    /// <summary>
    /// The address can't sign in here, or no code was sent for this visitor's count and there's no earlier code to enter:
    /// <see cref="Error"/> says why, and <see cref="SignIn"/> is the way on.
    /// </summary>
    public bool Refused { get; }

    /// <summary>The code: an input named <c>Code</c>. Null where there's no code to enter.</summary>
    public PostTarget? Verify { get; }

    /// <summary>A new code to the same address, a button alone; null where none is sent from here (a second factor's).</summary>
    public PostTarget? SendAgain { get; }

    /// <summary>Back to sign-in, where the person was going.</summary>
    public string SignIn { get; }
}

/// <summary>What a password's name is, on a new account.</summary>
public enum AccountName
{
    /// <summary>An email, confirmed by a code before the account is kept.</summary>
    Email,

    /// <summary>A phone number with its country code, confirmed by a code before the account is kept.</summary>
    Phone,

    /// <summary>A username, no address.</summary>
    Username,
}

/// <summary>A new account, by the declared methods; a form is null where its method isn't declared.</summary>
public sealed class RegisterState
{
    internal RegisterState(string? error, PostTarget? passkeyByEmail, PostTarget? passkeyByPhone, PostTarget? passkey, PostTarget? password, AccountName name,
        string signIn) =>
        (Error, PasskeyByEmail, PasskeyByPhone, Passkey, Password, Name, SignIn) = (error, passkeyByEmail, passkeyByPhone, passkey, password, name, signIn);

    /// <summary>Why the account wasn't made; null otherwise.</summary>
    public string? Error { get; }

    /// <summary>
    /// A passkey's account, its email confirmed by a code first, the passkey made once it's signed in: an input named
    /// <c>Address</c>. Null unless passkeys and email codes are declared.
    /// </summary>
    public PostTarget? PasskeyByEmail { get; }

    /// <summary>As <see cref="PasskeyByEmail"/>, its phone number (with its country code) confirmed by a text message's code.</summary>
    public PostTarget? PasskeyByPhone { get; }

    /// <summary>
    /// A passkey's account where no code is declared: an input named <c>Name</c> (its username), with
    /// <see cref="PasskeyScript"/> on the page.
    /// </summary>
    public PostTarget? Passkey { get; }

    /// <summary>A password's account: inputs named <c>Name</c> (what <see cref="Name"/> says it is) and <c>Password</c>.</summary>
    public PostTarget? Password { get; }

    /// <summary>What <see cref="Password"/>'s <c>Name</c> is.</summary>
    public AccountName Name { get; }

    /// <summary>Sign-in, for someone who has an account.</summary>
    public string SignIn { get; }
}

/// <summary>The signed-in person's passkeys: added, listed, removed, never the last way they have to sign in.</summary>
public sealed class PasskeysState
{
    internal PasskeysState(string? error, bool adding, PostTarget? add, IReadOnlyList<PasskeyForm> passkeys, string? notNow, string? signInAgain) =>
        (Error, Adding, Add, Passkeys, NotNow, SignInAgain) = (error, adding, add, passkeys, notNow, signInAgain);

    /// <summary>Why the last change didn't happen; null otherwise.</summary>
    public string? Error { get; }

    /// <summary>Sent here to make one just after the account was made.</summary>
    public bool Adding { get; }

    /// <summary>A new passkey, a button alone, with <see cref="PasskeyScript"/> on the page. Null where <see cref="SignInAgain"/>.</summary>
    public PostTarget? Add { get; }

    /// <summary>The account's passkeys; none where <see cref="SignInAgain"/>.</summary>
    public IReadOnlyList<PasskeyForm> Passkeys { get; }

    /// <summary>Where the person goes on to without one, while <see cref="Adding"/>; null otherwise.</summary>
    public string? NotNow { get; }

    /// <summary>
    /// A registration's offer, opened after another account signed in on this browser: where the person signs in again to go
    /// on, the page's one way on, <see cref="Error"/> saying so, and nothing of the account signed in offered; null otherwise.
    /// </summary>
    public string? SignInAgain { get; }
}

/// <summary>One of the account's passkeys.</summary>
public sealed class PasskeyForm
{
    internal PasskeyForm(string? name, DateTimeOffset createdAt, PostTarget remove) => (Name, CreatedAt, Remove) = (name, createdAt, remove);

    /// <summary>Its name, where it has one.</summary>
    public string? Name { get; }

    /// <summary>When it was made.</summary>
    public DateTimeOffset CreatedAt { get; }

    /// <summary>Removes it, a button alone.</summary>
    public PostTarget Remove { get; }
}

/// <summary>The signed-in account's password, set or changed.</summary>
public sealed class PasswordState
{
    internal PasswordState(string? error, bool has, bool asksCurrent, bool saved, bool byCode, PostTarget save) =>
        (Error, Has, AsksCurrent, Saved, ByCode, Save) = (error, has, asksCurrent, saved, byCode, save);

    /// <summary>Why it wasn't saved; null otherwise.</summary>
    public string? Error { get; }

    /// <summary>The account has a password: it's changed here, else set.</summary>
    public bool Has { get; }

    /// <summary><see cref="Save"/> asks the current password too, an input named <c>Current</c>.</summary>
    public bool AsksCurrent { get; }

    /// <summary>Just saved.</summary>
    public bool Saved { get; }

    /// <summary>A forgotten one is set again here within ten minutes of signing in with a code.</summary>
    public bool ByCode { get; }

    /// <summary>The new password: an input named <c>Password</c>, and <c>Current</c> where <see cref="AsksCurrent"/>.</summary>
    public PostTarget Save { get; }
}

/// <summary>
/// Back from an external provider: a login no account holds, the person choosing where it goes (<see cref="New"/> or
/// <see cref="Link"/>); one waiting to be added to the account signed in (<see cref="Add"/> or <see cref="Decline"/>); or a
/// sign-in that didn't finish (<see cref="Error"/>).
/// </summary>
public sealed class ExternalLoginState
{
    internal ExternalLoginState(string? error, string? provider, string? account, PostTarget? add, PostTarget? decline, PostTarget? @new, PostTarget? link,
        string? @continue, string signIn, PostTarget? another = null) =>
        (Error, Provider, Account, Add, Decline, New, Link, Continue, SignIn, Another) = (error, provider, account, add, decline, @new, link, @continue, signIn, another);

    /// <summary>Why the sign-in or the login didn't go through; null otherwise.</summary>
    public string? Error { get; }

    /// <summary>The login's provider, while it waits; null otherwise.</summary>
    public string? Provider { get; }

    /// <summary>The name its provider gave the person, where it gave one and the login is to be added.</summary>
    public string? Account { get; }

    /// <summary>Adds the login to the account signed in, a button alone.</summary>
    public PostTarget? Add { get; }

    /// <summary>Doesn't add it, a button alone.</summary>
    public PostTarget? Decline { get; }

    /// <summary>A new account of the login's own, a button alone.</summary>
    public PostTarget? New { get; }

    /// <summary>Signs into the account the person has, to add the login to it there, a button alone.</summary>
    public PostTarget? Link { get; }

    /// <summary>Where a person signed in goes on to once a login added isn't a way in yet; null otherwise.</summary>
    public string? Continue { get; }

    /// <summary>Back to sign-in.</summary>
    public string SignIn { get; }

    /// <summary>
    /// Under invite-only, a sign-in no invitation admitted, so no account was made (<see cref="Error"/> says who it was): the same
    /// provider asked again to offer every account it holds, a button alone. Null otherwise.
    /// </summary>
    public PostTarget? Another { get; }
}

/// <summary>The signed-in person's external logins: one added only just after a sign-in, one removed only while another way in works.</summary>
public sealed class LoginsState
{
    internal LoginsState(string? error, IReadOnlyList<LoginForm> logins, IReadOnlyList<ProviderForm> add) => (Error, Logins, Add) = (error, logins, add);

    /// <summary>Why the last change didn't happen, or what a login added doesn't do yet; null otherwise.</summary>
    public string? Error { get; }

    /// <summary>The account's logins.</summary>
    public IReadOnlyList<LoginForm> Logins { get; }

    /// <summary>A provider whose login the account hasn't, each a button that adds one.</summary>
    public IReadOnlyList<ProviderForm> Add { get; }
}

/// <summary>One of the account's external logins.</summary>
public sealed class LoginForm
{
    internal LoginForm(string displayName, bool admitted, bool offered, PostTarget remove) =>
        (DisplayName, Admitted, Offered, Remove) = (displayName, admitted, offered, remove);

    /// <summary>Its provider's name.</summary>
    public string DisplayName { get; }

    /// <summary>False while it waits to be admitted here: it doesn't sign the person in yet.</summary>
    public bool Admitted { get; }

    /// <summary>False where its provider isn't offered here now: it doesn't sign the person in.</summary>
    public bool Offered { get; }

    /// <summary>Removes it, a button alone.</summary>
    public PostTarget Remove { get; }
}

/// <summary>Signing out, asked first: a link another site sends signs no one out.</summary>
public sealed class LogoutState
{
    internal LogoutState(PostTarget signOut) => SignOut = signOut;

    /// <summary>Signs out, a button alone.</summary>
    public PostTarget SignOut { get; }
}

/// <summary>An account locked for a while after too many tries.</summary>
public sealed class LockoutState
{
    internal LockoutState()
    {
    }
}

/// <summary>A page the account signed in can't open.</summary>
public sealed class AccessDeniedState
{
    internal AccessDeniedState()
    {
    }
}

/// <summary>Where a sign-out that named nowhere to return lands: the person is signed out, and may close the page.</summary>
public sealed class SignedOutState
{
    internal SignedOutState()
    {
    }
}

/// <summary>
/// A member's answer to a third-party client: the client by the name it gave and the host it's known by (neither verified),
/// where it returns, what it would be allowed and where. <see cref="Refused"/> where the request isn't one waiting for them.
/// </summary>
public sealed class ConsentState
{
    internal ConsentState(string? refused, string clientName, string clientHost, string redirectHost, bool loopback, bool registered, string resourceName,
        IReadOnlyList<ConsentWord> words, IReadOnlyList<ConsentPartition> partitions, PostTarget? answer, string consents, bool staff = false, PostTarget? select = null,
        IReadOnlyList<ConsentWord>? omitted = null, PostTarget? choose = null, PostTarget? more = null, bool changed = false) =>
        (Refused, ClientName, ClientHost, RedirectHost, Loopback, Registered, ResourceName, Words, Partitions, Answer, Consents, Staff, Select, Omitted, Choose, More, Changed) =
        (refused, clientName, clientHost, redirectHost, loopback, registered, resourceName, words, partitions, answer, consents, staff, select, omitted ?? [], choose, more, changed);

    /// <summary>
    /// For a member, the words the client asked for that their roles at the chosen partition (<see cref="ConsentPartition.Chosen"/>)
    /// don't grant, there or through its parent: left out of what it's granted. <see cref="Words"/> holds the rest. Empty for staff.
    /// </summary>
    public IReadOnlyList<ConsentWord> Omitted { get; }

    /// <summary>
    /// A member choosing where without answering: a form posting a radio per partition named <see cref="PartitionField"/>,
    /// answered with this page again showing what the client would be granted at the one chosen, the consent still waiting.
    /// Null for staff, and where <see cref="Refused"/>.
    /// </summary>
    public PostTarget? Choose { get; }

    /// <summary>
    /// The member's next page of the partitions they reach through a parent alone: a button alone, answering nothing. Null where
    /// there's no more, for staff, and where <see cref="Refused"/>. A page offers 50 of those, each with its sub-scopes; every
    /// partition of the member's own, the client's earlier connection and the partition chosen are on every page.
    /// </summary>
    public PostTarget? More { get; }

    /// <summary>
    /// The member answered, and what the client would be granted at the partition they chose had changed since this page was shown
    /// (a role, a membership, a word that writes now), or wasn't the page's: nothing was granted, and this page shows it as it is now.
    /// </summary>
    public bool Changed { get; }

    /// <summary>
    /// Staff selecting without answering: a form posting the word boxes (<see cref="WordField"/>) and one <see cref="SelectField"/>
    /// valued <c>all</c>, <c>none</c>, <c>all:</c> or <c>none:</c> and a <see cref="ConsentWord.Group"/>, or <c>count</c>; answered
    /// with this page again, its boxes so, the consent still waiting. A write's box is kept only as this page showed it. Null for a
    /// member (<see cref="Choose"/> is theirs), and where <see cref="Refused"/>.
    /// </summary>
    public PostTarget? Select { get; }

    /// <summary>A selection's field.</summary>
    public const string SelectField = ThirdParty.SelectField;

    /// <summary>
    /// Staff connect it, for themselves, in no partition: each word is a checkbox named <see cref="WordField"/>, valued the word,
    /// checked where <see cref="ConsentWord.Selected"/>; what's checked is all it's granted. <see cref="Partitions"/> is empty.
    /// A write is granted only from the page that showed it as one: <see cref="Answer"/> carries what this page shows.
    /// </summary>
    public bool Staff { get; }

    /// <summary>A word's field, one per word staff select.</summary>
    public const string WordField = ThirdParty.WordField;

    /// <summary>Why there's nothing to answer; null otherwise.</summary>
    public string? Refused { get; }

    /// <summary>The name the client gave.</summary>
    public string ClientName { get; }

    /// <summary>The host its metadata document is at, or that it registered itself here.</summary>
    public string ClientHost { get; }

    /// <summary>Where it sends the member back to.</summary>
    public string RedirectHost { get; }

    /// <summary>It returns to this device alone: allowed only if the member started this from an app on it.</summary>
    public bool Loopback { get; }

    /// <summary>It registered itself here, rather than being known by its metadata document.</summary>
    public bool Registered { get; }

    /// <summary>The resource it would act on.</summary>
    public string ResourceName { get; }

    /// <summary>
    /// What it would be allowed: each access word, by its line. For a member, those their roles at the chosen partition grant, there
    /// or through its parent (<see cref="Omitted"/> holds the rest): exactly what Allow grants. Empty where they grant none, which
    /// Allow refuses, and where no partition is chosen yet (<see cref="Partitions"/>).
    /// </summary>
    public IReadOnlyList<ConsentWord> Words { get; }

    /// <summary>
    /// Where it could act, one to choose: a radio named <see cref="PartitionField"/>, valued its key. For a member, the partitions they
    /// reach, by a membership of their own or through their parent's, each with the sub-scopes the app offers; the chosen one
    /// first, whose words the page shows. Where the Host takes whole parents (<c>t.ParentConnections()</c>), none is chosen until the
    /// member picks one, but for one they connected this client to before: <see cref="Words"/> and <see cref="Omitted"/> are
    /// empty, and <see cref="Choose"/> shows what a choice gets; an Allow is that choice's words shown, nothing granted.
    /// </summary>
    public IReadOnlyList<ConsentPartition> Partitions { get; }

    /// <summary>
    /// The answer: a radio per partition named <see cref="PartitionField"/>, and two buttons named <see cref="DecisionField"/>,
    /// valued <see cref="Allow"/> and <see cref="Deny"/>. Null where <see cref="Refused"/>. A member's Allow grants what the page
    /// showed: where the partition posted would grant other words than <see cref="Words"/>, nothing is granted and the page
    /// comes back with that partition chosen (<see cref="Changed"/>).
    /// </summary>
    public PostTarget? Answer { get; }

    /// <summary>The member's consents, where one is revoked.</summary>
    public string Consents { get; }

    /// <summary>The partition's field.</summary>
    public const string PartitionField = ThirdParty.PartitionField;

    /// <summary>The decision's field.</summary>
    public const string DecisionField = ThirdParty.DecisionField;

    /// <summary>The decision that allows it.</summary>
    public const string Allow = "allow";

    /// <summary>The decision that doesn't.</summary>
    public const string Deny = "deny";
}

/// <summary>An access word a consent would allow, and what it lets the client do.</summary>
public sealed class ConsentWord
{
    internal ConsentWord(string word, string line, bool mutates, bool selected, bool isNew) =>
        (Word, Line, Mutates, Selected, New) = (word, line, mutates, selected, isNew);

    /// <summary>The word.</summary>
    public string Word { get; }

    /// <summary>What it lets a caller do, in the app's one line.</summary>
    public string Line { get; }

    /// <summary>An operation declaring it writes: shown as changing data.</summary>
    public bool Mutates { get; }

    /// <summary>
    /// Whether its checkbox starts checked, for staff: on a first connection, a word that only reads; connecting the same client
    /// again, a word they granted it last time, a write among them only if it was one then too. Always true for a member, whose
    /// consent grants every word.
    /// </summary>
    public bool Selected { get; }

    /// <summary>
    /// Staff connecting the same client again: a word they didn't grant it last time (one it didn't ask for then, or one they
    /// left unticked), never selected for them. False on a first connection, and for a member.
    /// </summary>
    public bool New { get; }

    /// <summary>Its group on the page: what's before its first dot (<c>orders</c> for <c>orders.read</c>), the word itself where there's none.</summary>
    public string Group => GroupOf(Word);

    internal static string GroupOf(string word) => word.IndexOf('.', StringComparison.Ordinal) is > 0 and var dot ? word[..dot] : word;
}

/// <summary>A scope key a consent could be given at: a partition, or one of its sub-scopes the app offers.</summary>
public sealed class ConsentPartition
{
    internal ConsentPartition(string key, string name, bool direct = true, string? parent = null, bool chosen = false, ScopeLevel level = ScopeLevel.Partition) =>
        (Key, Name, Direct, Parent, Chosen, Level) = (key, name, direct, parent, chosen, level);

    /// <summary>
    /// What a consent here acts at: a partition, or one of its sub-scopes (<see cref="ScopeLevel.Partition"/>); or, where the Host
    /// takes them (<c>t.ParentConnections()</c>), a whole parent (<see cref="ScopeLevel.Parent"/>), every partition under it, those
    /// made later included, and its own level: <see cref="Parent"/> is that parent, <see cref="Name"/> what the app calls it, and
    /// <see cref="Key"/> a value sealed to this consent, never the parent's key. Never chosen for the member, but where they connected this client to it before.
    /// </summary>
    public ScopeLevel Level { get; }

    /// <summary>The member holds a membership of their own in it.</summary>
    public bool Direct { get; }

    /// <summary>
    /// The parent whose membership reaches it, its key, where the member is one of that parent's members (beside a membership of
    /// their own or without one); for a whole parent's choice, that parent; null otherwise. Data for the app's page; Levee's shows
    /// no parent's key.
    /// </summary>
    public string? Parent { get; }

    /// <summary>The partition whose words the page shows, and the radio checked.</summary>
    public bool Chosen { get; }

    /// <summary>What's posted: a partition's key; a whole parent's, a value sealed to this consent.</summary>
    public string Key { get; }

    /// <summary>
    /// What it's called, its key where the app names none; a sub-scope by its partition's name, <c>Acme (live)</c>; a whole parent by
    /// the app's name for it, or "An organization you belong to", never its key.
    /// </summary>
    public string Name { get; }
}

/// <summary>The destructive calls waiting for the signed-in staff member's approval, each approved once, then run when it's sent again.</summary>
public sealed class ApprovalsState
{
    internal ApprovalsState(IReadOnlyList<ApprovalForm> approvals, string? answered) => (Approvals, Answered) = (approvals, answered);

    /// <summary>The calls waiting, newest first.</summary>
    public IReadOnlyList<ApprovalForm> Approvals { get; }

    /// <summary>What happened to the approval just given; null otherwise.</summary>
    public string? Answered { get; }
}

/// <summary>One call waiting for approval, as it was kept when it was asked.</summary>
public sealed class ApprovalForm
{
    internal ApprovalForm(string receipt, string operation, string summary, string client, string where, string input, DateTimeOffset askedAt, PostTarget approve) =>
        (Receipt, Operation, Summary, Client, Where, Input, AskedAt, Approve) = (receipt, operation, summary, client, where, input, askedAt, approve);

    /// <summary>The receipt the refused call carried, which its caller was told.</summary>
    public string Receipt { get; }

    /// <summary>The operation's name.</summary>
    public string Operation { get; }

    /// <summary>What it does, its operation's summary; empty where it has none.</summary>
    public string Summary { get; }

    /// <summary>Who asked: a client by its name and id, or a session of the staff member's own.</summary>
    public string Client { get; }

    /// <summary>Where it runs: a partition, an organization, no one's scope, or the platform.</summary>
    public string Where { get; }

    /// <summary>Its whole input, as the call carried it.</summary>
    public string Input { get; }

    /// <summary>When it was asked.</summary>
    public DateTimeOffset AskedAt { get; }

    /// <summary>Approves it, a button alone.</summary>
    public PostTarget Approve { get; }
}

/// <summary>The credentials waiting for the signed-in staff member to take, and the one just taken, its secret shown once.</summary>
public sealed class CredentialsState
{
    internal CredentialsState(IReadOnlyList<CredentialForm> pending, Levee.Admin.CredentialTaken? taken, string? refused) =>
        (Pending, Taken, Refused) = (pending, taken, refused);

    /// <summary>The credentials asked for and not yet taken.</summary>
    public IReadOnlyList<CredentialForm> Pending { get; }

    /// <summary>The credential just taken, its secret on this answer alone; null otherwise.</summary>
    public Levee.Admin.CredentialTaken? Taken { get; }

    /// <summary>Why nothing was taken or declined; null otherwise.</summary>
    public string? Refused { get; }
}

/// <summary>One credential waiting to be taken.</summary>
public sealed class CredentialForm
{
    internal CredentialForm(Levee.Admin.CredentialPending pending, string askedBy, PostTarget take, PostTarget decline) =>
        (Pending, AskedBy, Take, Decline) = (pending, askedBy, take, decline);

    /// <summary>What it is, where it's bound, its words, the client that asked and when it lapses.</summary>
    public Levee.Admin.CredentialPending Pending { get; }

    /// <summary>Who asked: a client by the name it gave and its id, or "you".</summary>
    public string AskedBy { get; }

    /// <summary>Takes it, its secret shown once: a button alone.</summary>
    public PostTarget Take { get; }

    /// <summary>Declines it: a button alone.</summary>
    public PostTarget Decline { get; }
}

/// <summary>The signed-in member's consents to third-party clients, each revoked at once with every token issued under it.</summary>
public sealed class ConsentsState
{
    internal ConsentsState(IReadOnlyList<ConsentForm> consents) => Consents = consents;

    /// <summary>The member's consents.</summary>
    public IReadOnlyList<ConsentForm> Consents { get; }
}

/// <summary>One of the member's consents.</summary>
public sealed class ConsentForm
{
    internal ConsentForm(Consent consent, string where, PostTarget revoke) => (Consent, Where, Revoke) = (consent, where, revoke);

    /// <summary>The client, the resource, the words and when it was given.</summary>
    public Consent Consent { get; }

    /// <summary>
    /// What its scope key is called, its key where the app names none; a sub-scope by its partition's name, <c>Acme (live)</c>; one
    /// across a whole parent (<see cref="Consent.Parent"/>) by the parent's name, never its key.
    /// </summary>
    public string Where { get; }

    /// <summary>Revokes it, a button alone.</summary>
    public PostTarget Revoke { get; }
}

/// <summary>
/// A device's approval: the code it shows entered (<see cref="Enter"/>), then the device allowed or not
/// (<see cref="Approve"/>), then the outcome (<see cref="Answered"/>).
/// </summary>
public sealed class DeviceState
{
    internal DeviceState(string? answered, string? client, string? userCode, string? unanswered, string? refused, PostTarget? approve, string enter) =>
        (Answered, Client, UserCode, Unanswered, Refused, Approve, Enter) = (answered, client, userCode, unanswered, refused, approve, enter);

    /// <summary>The approval's outcome; null until there is one.</summary>
    public string? Answered { get; }

    /// <summary>The device's name, once its code is one pending approval.</summary>
    public string? Client { get; }

    /// <summary>The code, as the device shows it, for the person to compare.</summary>
    public string? UserCode { get; }

    /// <summary>Why allowing didn't go through this time, the code still pending; null otherwise.</summary>
    public string? Unanswered { get; }

    /// <summary>Why a code entered isn't one to approve, said alike for every reason; null otherwise.</summary>
    public string? Refused { get; }

    /// <summary>
    /// The answer, while <see cref="Client"/> waits: two buttons named <see cref="DecisionField"/>, valued <see cref="Allow"/>
    /// and <see cref="Deny"/>. Null otherwise.
    /// </summary>
    public PostTarget? Approve { get; }

    /// <summary>Where the code is entered: a form of method <c>get</c> to it, an input named <see cref="CodeField"/>.</summary>
    public string Enter { get; }

    /// <summary>The code's field.</summary>
    public const string CodeField = "user_code";

    /// <summary>The decision's field.</summary>
    public const string DecisionField = "approve";

    /// <summary>The decision that allows it.</summary>
    public const string Allow = "yes";

    /// <summary>The decision that doesn't.</summary>
    public const string Deny = "no";
}

/// <summary>An error at the authorization or end-session endpoint that can't go back to its client, so there's nowhere to send the person.</summary>
public sealed class ProviderErrorState
{
    internal ProviderErrorState(string error, string? description, string traceId) => (Error, Description, TraceId) = (error, description, traceId);

    /// <summary>OpenIddict's error code.</summary>
    public string Error { get; }

    /// <summary>What it says of it, where it says anything.</summary>
    public string? Description { get; }

    /// <summary>The request's trace id, as the log has it.</summary>
    public string TraceId { get; }
}
