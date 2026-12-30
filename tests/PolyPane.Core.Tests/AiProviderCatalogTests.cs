using PolyPane.Core.Traceability;
using Xunit;

namespace PolyPane.Core.Tests;

public sealed class AiProviderCatalogTests
{
    [Fact]
    public void Provider_ids_are_unique()
    {
        var ids = AiProviderCatalog.All.Select(provider => provider.Id).ToList();

        Assert.Equal(ids.Count, ids.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public void Every_provider_is_reachable_through_its_id()
    {
        foreach (var provider in AiProviderCatalog.All)
        {
            Assert.Same(provider, AiProviderCatalog.Find(provider.Id));
        }

        Assert.Null(AiProviderCatalog.Find("nope"));
        Assert.Null(AiProviderCatalog.Find(null));
    }

    [Fact]
    public void Catalogue_endpoints_are_absolute_http_urls()
    {
        foreach (var provider in AiProviderCatalog.All.Where(provider => !provider.RequiresEndpoint))
        {
            Assert.True(
                Uri.TryCreate(provider.BaseUrl, UriKind.Absolute, out var uri) &&
                (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp),
                $"{provider.Id} has a base URL that is not an absolute http(s) URL: '{provider.BaseUrl}'");
        }
    }

    [Fact]
    public void Providers_that_ask_for_an_endpoint_carry_a_note()
    {
        foreach (var provider in AiProviderCatalog.All.Where(provider => provider.RequiresEndpoint))
        {
            Assert.False(string.IsNullOrWhiteSpace(provider.Note), $"{provider.Id} needs a note explaining the placeholder.");
        }
    }

    [Fact]
    public void Every_provider_has_a_default_model_except_the_custom_one()
    {
        foreach (var provider in AiProviderCatalog.All.Where(provider => provider.Id != "custom"))
        {
            Assert.NotEmpty(provider.Models);
        }
    }

    [Fact]
    public void Groups_are_the_three_expected_buckets()
    {
        var groups = AiProviderCatalog.All.Select(provider => provider.Group).Distinct().ToList();

        Assert.Equal(
            [AiProviderCatalog.InternationalGroup, AiProviderCatalog.ChinaGroup, AiProviderCatalog.LocalGroup],
            groups);
    }

    [Fact]
    public void A_stored_configuration_matches_back_to_its_provider()
    {
        Assert.Equal("deepseek", AiProviderCatalog.Match("deepseek", null)?.Id);
        Assert.Equal("moonshot", AiProviderCatalog.Match(null, "https://api.moonshot.cn/v1/")?.Id);
        Assert.Equal("openai", AiProviderCatalog.Match("unknown", "https://api.openai.com/v1")?.Id);
        Assert.Null(AiProviderCatalog.Match(null, "https://private.example.com/v1"));
        Assert.Null(AiProviderCatalog.Match(null, null));
    }
}
