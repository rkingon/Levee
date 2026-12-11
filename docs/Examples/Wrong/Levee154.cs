// fires: LEVEE154
// role: Contracts
using Levee;

// begin-snippet: levee154-wrong
// Wrong: a line for a word no operation here declares; the notes' operations declare member.
[assembly: AccessWord("notes", "Read and change your notes.")]
// end-snippet

namespace Examples.Wrong.Levee154;

[Operation("notes.count", "member", Summary = "How many notes the tenant has.", Platform = true)]
public sealed record CountNotes : IOperation<int>;
