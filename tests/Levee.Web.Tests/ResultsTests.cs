using System.Text.Json;

namespace Levee.Web.Tests;

public sealed class ResultsTests
{
    [Theory]
    [InlineData(ErrorKind.Forbidden, 403)]
    [InlineData(ErrorKind.NotFound, 404)]
    [InlineData(ErrorKind.Conflict, 409)]
    [InlineData(ErrorKind.Validation, 400)]
    [InlineData(ErrorKind.Unavailable, 503)]
    public async Task A_failure_answers_htmx_with_its_problem_at_its_kinds_status(ErrorKind kind, int status)
    {
        var http = Http.Context(htmx: true);

        await LeveeResults.Failure(Error.Of(kind, "notes.locked", "The note is locked.")).ExecuteAsync(http);

        Assert.Equal(status, http.Response.StatusCode);
        Assert.Equal("application/problem+json", http.Response.ContentType);
        var problem = JsonDocument.Parse(Http.Body(http)).RootElement;
        Assert.Equal("notes.locked", problem.GetProperty("code").GetString());
        Assert.Equal("The note is locked.", problem.GetProperty("detail").GetString());
        Assert.False(http.Response.Headers.ContainsKey("HX-Refresh"));
    }

    [Fact]
    public async Task A_caller_signed_out_reloads_the_page_so_the_sign_in_takes_over()
    {
        var http = Http.Context(htmx: true);

        await LeveeResults.Failure(Error.Unauthenticated("Sign in first.")).ExecuteAsync(http);

        Assert.Equal(401, http.Response.StatusCode);
        Assert.Equal("true", http.Response.Headers["HX-Refresh"]);
    }

    [Fact]
    public async Task A_failure_answers_a_whole_page_with_its_status_alone_for_the_apps_status_pages()
    {
        var http = Http.Context();

        await LeveeResults.Failure(Error.Unavailable(LeveeErrors.Unreachable, "Down.", TimeSpan.FromSeconds(3))).ExecuteAsync(http);

        Assert.Equal(503, http.Response.StatusCode);
        Assert.Equal("3", http.Response.Headers.RetryAfter);
        Assert.Equal("", Http.Body(http));
    }

    [Fact]
    public void An_answer_sends_a_validation_failure_to_its_form_and_any_other_to_failure()
    {
        var ok = Results(Result<int>.Success(2));
        var invalid = Results(Error.Validation("text.blank", "Write something."));
        var refused = Results(Error.Forbidden("notes.locked", "Locked."));

        Assert.Equal("ok 2", ok);
        Assert.Equal("form text.blank", invalid);
        Assert.Equal("failure", refused);

        static string Results(Result<int> result) => LeveeResults.Answer(result,
            value => new Said($"ok {value}"), error => new Said($"form {error.Code}")) is Said said ? said.Text : "failure";
    }

    private sealed record Said(string Text) : Microsoft.AspNetCore.Http.IResult
    {
        public Task ExecuteAsync(Microsoft.AspNetCore.Http.HttpContext httpContext) => Task.CompletedTask;
    }
}
