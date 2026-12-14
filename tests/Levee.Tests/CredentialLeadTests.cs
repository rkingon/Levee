namespace Levee.Tests;

/// <summary>The app's credential leads: each one's shape, none another's start, and what each kind of credential is read under.</summary>
public sealed class CredentialLeadTests
{
    private static readonly CredentialLeads Acme = new()
    {
        RegisteredClients = new("acme_", "old_"),
        ThirdPartyClients = new("acmec_"),
        ApiKeys = new("acmek_", "oldk_"),
    };

    [Fact]
    public void The_apps_leads_are_declared_and_none_by_default()
    {
        var options = new LeveeOptions();
        Assert.Empty(options.Leads.Kinds);
        Assert.Same(options, options.CredentialLeads(Acme));
        Assert.Equal(["api_key", "registered_client", "third_party_client"], options.Leads.Kinds.Select(k => k.Kind));
        Assert.Contains(("registered_client", "old_", false), options.Leads.Rows);
        Assert.Contains(("registered_client", "acme_", true), options.Leads.Rows);
    }

    [Theory]
    [InlineData("acme")]
    [InlineData("a_")]
    [InlineData("Acme_")]
    [InlineData("1acme_")]
    [InlineData("acme-")]
    [InlineData("ac-me_")]
    [InlineData("acme_\n")]
    [InlineData("abcdefghijklmnop_")]
    public void A_lead_not_shaped_as_one_is_refused_with_its_fix(string lead)
    {
        var refused = Assert.Throws<ArgumentException>(() => new LeveeOptions().CredentialLeads(new CredentialLeads { ApiKeys = new(lead) }));
        Assert.Contains("isn't one", refused.Message, StringComparison.Ordinal);
        Assert.Contains("Fix:", refused.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("acm_")]
    [InlineData("abcdefghijklmno_")]
    [InlineData("a_b_")]
    public void A_lead_of_three_to_sixteen_is_taken(string lead) =>
        Assert.Null(new CredentialLeads { ApiKeys = new(lead) }.Problem());

    [Theory]
    [InlineData("acme_", "acme_")]
    [InlineData("acme_", "acme_live_")]
    [InlineData("acme_live_", "acme_")]
    public void Two_leads_one_starting_the_other_are_refused_across_kinds_and_retired_alike(string one, string other)
    {
        Assert.Contains("one starts the other", new CredentialLeads { ApiKeys = new(one), RegisteredClients = new(other) }.Problem(), StringComparison.Ordinal);
        Assert.Contains("one starts the other", new CredentialLeads { ApiKeys = new("key_", one), RegisteredClients = new(other) }.Problem(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_retired_list_the_app_changes_after_is_not_what_was_judged()
    {
        var retired = new List<string> { "old_" };
        var lead = new CredentialLead("acme_", retired);
        retired.Add("acme_");
        Assert.Equal(["old_"], lead.Retired);
    }

    [Fact]
    public void The_leads_a_Fix_shows_keep_what_was_issued_under_unlisted_ones_beside_the_apps_own()
    {
        (string, string)[] legacy = [(CredentialLeads.RegisteredClient, "lvs_"), (CredentialLeads.ApiKey, "lvk_")];
        var none = new CredentialLeads();

        Assert.Equal("new CredentialLeads { RegisteredClients = new(\"<your-lead>_\", \"lvs_\"), ApiKeys = new(\"<your-lead>k_\", \"lvk_\") }",
            CredentialLeads.Keeping(none, none, legacy).Declared());
        // The Host's own first, the database's for a kind it doesn't declare.
        Assert.Equal("new CredentialLeads { RegisteredClients = new(\"acme_\", \"lvs_\"), ApiKeys = new(\"dbk_\", \"lvk_\") }",
            CredentialLeads.Keeping(new CredentialLeads { RegisteredClients = new("acme_") }, new CredentialLeads { ApiKeys = new("dbk_") }, legacy).Declared());
        // One of the app's that a kept lead starts can't be listed beside it: the app chooses another.
        Assert.Equal("new CredentialLeads { RegisteredClients = new(\"<your-lead>_\", \"lvs_\"), ApiKeys = new(\"acmek_\", \"lvk_\") }",
            CredentialLeads.Keeping(new CredentialLeads { RegisteredClients = new("lvs_app_"), ApiKeys = new("acmek_") }, none, legacy).Declared());
        // The database's own stay retired behind the Host's; the same lead as a kept one's, of another kind, can't be listed.
        Assert.Equal("new CredentialLeads { RegisteredClients = new(\"new_\", \"acme_\", \"lvs_\"), ThirdPartyClients = new(\"<your-lead>c_\"), ApiKeys = new(\"<your-lead>k_\", \"lvk_\") }",
            CredentialLeads.Keeping(new CredentialLeads { RegisteredClients = new("new_"), ThirdPartyClients = new("lvk_") },
                new CredentialLeads { RegisteredClients = new("acme_") }, legacy).Declared());
        Assert.Equal("new CredentialLeads { RegisteredClients = new(\"<your-lead>_\", \"lvs_\"), ApiKeys = new(\"acmek_\", \"lvk_\") }",
            CredentialLeads.Keeping(new CredentialLeads { RegisteredClients = new("lvk_"), ApiKeys = new("acmek_") }, none, legacy).Declared());
        // Across kinds, and retired ones too.
        Assert.Equal("new CredentialLeads { RegisteredClients = new(\"acme_\", \"lvs_\"), ThirdPartyClients = new(\"<your-lead>c_\"), ApiKeys = new(\"<your-lead>k_\", \"lvk_\") }",
            CredentialLeads.Keeping(new CredentialLeads { RegisteredClients = new("acme_", "lvs_old_"), ThirdPartyClients = new("lvk_app_") }, none, legacy).Declared());
    }

    [Fact]
    public void A_key_is_read_under_its_kinds_current_or_retired_lead_alone()
    {
        var (prefix, key, _) = ApiKeyText.Make("acmek_");
        Assert.StartsWith("acmek_" + prefix + "_", key, StringComparison.Ordinal);
        Assert.True(ApiKeyText.TryRead(key, Acme.ApiKeys, out var lead, out var read, out _));
        Assert.Equal(("acmek_", prefix), (lead, read));
        // Read under a retired lead, and named by it, so the key's row says whether it was issued there.
        Assert.True(ApiKeyText.TryRead("oldk_" + key["acmek_".Length..], Acme.ApiKeys, out lead, out _, out _));
        Assert.Equal("oldk_", lead);
        Assert.False(ApiKeyText.TryRead("acme_" + key["acmek_".Length..], Acme.ApiKeys, out _, out _, out _));
        Assert.False(ApiKeyText.TryRead(key, null, out _, out _, out _));
    }

    [Fact]
    public void A_clients_id_and_secret_carry_its_lead_and_only_its_shape_is_read_as_one_levee_made()
    {
        var (id, secret, hash) = ClientText.Make("acme_");
        Assert.StartsWith("acme_", id, StringComparison.Ordinal);
        Assert.StartsWith("acme_", secret, StringComparison.Ordinal);
        Assert.Equal(ApiKeyText.Hash(secret), hash);
        Assert.True(ClientText.Shaped(id, Acme.RegisteredClients));
        Assert.True(ClientText.Shaped("old_" + id["acme_".Length..], Acme.RegisteredClients));
        Assert.False(ClientText.Shaped("acme_billing", Acme.RegisteredClients));
        Assert.False(ClientText.Shaped(id, null));
    }

    [Theory]
    [InlineData("acme_billing")]
    [InlineData("acmek_x")]
    [InlineData("acmec_x")]
    [InlineData("old_sync")]
    [InlineData("lvs/billing")]
    public void An_adopted_id_never_starts_with_a_lead_of_the_apps(string clientId) =>
        Assert.NotNull(ClientText.Unadoptable(clientId, Acme.All));

    [Theory]
    [InlineData("billing-sync")]
    [InlineData("lvs_billing")]
    public void An_adopted_id_of_the_apps_own_is_taken(string clientId) =>
        Assert.Null(ClientText.Unadoptable(clientId, Acme.All));

    [Fact]
    public void A_clients_subject_is_its_rows_never_its_spelling()
    {
        Assert.Equal("acme_abc", StoredClient.Subject("acme_abc", adopted: false));
        Assert.Equal("lvs/acme_abc", StoredClient.Subject("acme_abc", adopted: true));
    }
}
