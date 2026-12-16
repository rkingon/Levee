using System.Globalization;

namespace Levee;

/// <summary>
/// A refusal Levee makes as an app runs, where no check at start could see it (a call's argument, what an operation did),
/// declared once as a static field with its message, so the run-time checks page is read from the code that refuses, as
/// <see cref="StartupCheck"/>'s page is. The message says what's wrong, then <c>Fix:</c> and the shape to write; its holes
/// (<c>{0}</c>) are what the check found.
/// </summary>
/// <param name="area">The guide the check belongs to, as the page groups them: "Postgres".</param>
/// <param name="message">A composite format: a brace it means is doubled.</param>
internal sealed class RunTimeCheck(string area, string message)
{
    public string Area { get; } = area;

    public string Message { get; } = message;

    public string Format(params object?[] found) => DevChecks.Formatted(this, string.Format(CultureInfo.InvariantCulture, Message, found));

    /// <summary>Text written into a message as it is: its braces doubled, so the format holds them.</summary>
    public static string Literal(string text) => StartupCheck.Literal(text);
}
