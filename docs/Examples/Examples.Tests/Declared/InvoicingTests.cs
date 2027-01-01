using System.Net;
using Examples.Application;
using Examples.Composition;
using Levee;
using Microsoft.Extensions.DependencyInjection;

namespace Examples.Tests.Declared;

// The app's own invoicing port sent through the pipeline, which holds what its adapter answers to what's declared here.
[Operation("test.invoices.raise", "member", Effects = Effects.Write | Effects.External, Idempotency = Idempotency.Idempotent, Errors = ["invoicing.no_account"])]
public sealed record RaiseInvoice(string Tenant, Guid Id, string Customer, long Cents, Guid SendId) : IOperation<bool>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

internal sealed class RaiseInvoiceHandler(IInvoicing invoicing) : IOperationHandler<RaiseInvoice, bool>
{
    public async Task<Result<bool>> HandleAsync(RaiseInvoice operation, OperationContext context, CancellationToken ct) =>
        (await invoicing.RaiseAsync(operation.Id, operation.Customer, operation.Cents, operation.SendId, ct)).Map(raised => raised.Paid);
}

/// <summary>Another Levee platform called through the app's port: its refusals reach the app's caller in the app's codes, or as the provider's.</summary>
[Collection(PipelineFixture.Shared)]
public sealed class InvoicingTests(PipelineFixture pipeline)
{
    private static string Problem(int status, string code, string kind) =>
        $$"""{"title":"t","status":{{status}},"detail":"It said so.","code":"{{code}}","kind":"{{kind}}","transient":false,"trace":"abc","errors":null}""";

    [Fact]
    public async Task What_the_platform_refuses_with_is_answered_in_the_apps_codes_or_as_the_providers()
    {
        var ada = new Member("ada", $"acme-{Guid.NewGuid():N}");
        var dispatcher = pipeline.Host.Services.GetRequiredService<Dispatcher>();
        var sendId = Guid.CreateVersion7();
        Task<Result<bool>> Raise(Guid id) => dispatcher.SendAsync(new RaiseInvoice(ada.Tenant, Guid.CreateVersion7(), "c-1", 500, id), ada, TestContext.Current.CancellationToken);
        pipeline.BillingTokens.AnswersJson(HttpStatusCode.OK, """{"access_token":"token-1","token_type":"Bearer","expires_in":3600}""");
        pipeline.Billing
            .AnswersJson(HttpStatusCode.OK, """{"id":"3f2c0000-0000-0000-0000-000000000001","customer":"c-1","amount":500,"currency":"USD","state":"paid","paidBy":null}""")
            .AnswersJson(HttpStatusCode.NotFound, Problem(404, "customer.unknown", "notFound"))
            .AnswersJson(HttpStatusCode.Conflict, Problem(409, "invoice.id_taken", "conflict"));

        var raised = await Raise(sendId);
        var unknown = await Raise(Guid.CreateVersion7());
        var unmapped = await Raise(Guid.CreateVersion7());

        Assert.True(raised.IsSuccess, raised.Error?.Message);
        Assert.Equal(("invoices.raise", sendId.ToString()), (pipeline.Billing.Sent[0].Path, pipeline.Billing.Sent[0].SendId));
        Assert.Equal("invoicing.no_account", unknown.Error?.Code);
        Assert.Equal(LeveeErrors.ProviderUnexpectedResponse, unmapped.Error?.Code);
    }
}
