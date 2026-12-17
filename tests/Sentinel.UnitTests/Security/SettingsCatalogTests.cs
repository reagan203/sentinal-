using Microsoft.Extensions.Configuration;
using Sentinel.Agents.Llm;
using Sentinel.Infrastructure.Settings;

namespace Sentinel.UnitTests.Security;

/// <summary>PL-25: what the Settings page may change, and that it names the same things as the code that reads them.</summary>
[Trait("Category", "Unit")]
[Trait("Id", "PL-T45")]
public sealed class SettingsCatalogTests
{
    [Fact]
    public void Catalog_Always_ExcludesSecretsAndTheAddressesTheyAreSentTo()
    {
        string[] forbidden = ["key", "token", "secret", "password", "endpoint", "apibaseurl", "connectionstrings", "clonebaseurl", "repositoryurl"];

        SettingsCatalog.All.SelectMany(d => d.ConfigKeys.Concat(d.WriteKeys))
            .Where(k => forbidden.Any(f => k.Contains(f, StringComparison.OrdinalIgnoreCase)))
            .ShouldBeEmpty();
    }

    [Fact]
    public void Catalog_Always_HasUniqueKeysAndDefaultsItAccepts()
    {
        SettingsCatalog.All.Select(d => d.Key).ShouldBeUnique();
        foreach (var definition in SettingsCatalog.All)
        {
            definition.Normalise(definition.Default).ShouldBe((definition.Default, null), definition.Key);
        }
    }

    [Fact]
    public void Catalog_AiModel_MatchesTheProvidersInSentinelAgents()
    {
        SettingsCatalog.LlmProviders.ShouldBe(Enum.GetNames<LlmVendor>());
        SettingsCatalog.Find(SettingsCatalog.LlmProvider)!.ConfigKeys.ShouldBe([LlmHttpOptions.VendorKey]);
        foreach (var (key, section, options) in new (string, string, LlmHttpOptions)[]
                 {
                     ("llm.geminiModel", GeminiOptions.SectionName, new GeminiOptions()),
                     ("llm.anthropicModel", AnthropicOptions.SectionName, new AnthropicOptions()),
                     ("llm.openaiModel", OpenAiOptions.SectionName, new OpenAiOptions()),
                 })
        {
            var definition = SettingsCatalog.Find(key).ShouldNotBeNull();
            definition.Default.ShouldBe(options.cfgModel);
            definition.ConfigKeys.ShouldBe([$"{section}:{nameof(LlmHttpOptions.cfgModel)}"]);
        }
    }

    [Theory]
    [InlineData(null, "", "acme.test", "acme.test")] // an empty variable does not hide the list: that would open sign-up to everyone
    [InlineData(null, "one.test, two.test", null, "one.test, two.test")]
    [InlineData("", null, "acme.test", "")] // saved as "every domain"
    [InlineData("new.test", "one.test", "acme.test", "new.test")]
    [InlineData(null, null, null, "")]
    public void Read_EmailDomains_SavedThenOneValueThenList(string? saved, string? value, string? item, string expected)
    {
        const string key = "Sentinel:Auth:RegistrationEmailDomains";
        var values = new Dictionary<string, string?> { [SettingsCatalog.SavedListKey(key)] = saved, [key] = value, [$"{key}:0"] = item };
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values.Where(v => v.Value is not null)).Build();

        SettingsCatalog.Find(SettingsCatalog.RegistrationDomains)!.Read(configuration).ShouldBe(expected);
    }

    [Theory]
    [InlineData("sandbox.timeoutSeconds", "Sentinel:Sandbox:RunTimeout", "00:01:30", "90")]
    [InlineData("llm.mode", "Sentinel:Adapters:Llm", "real", "Real")]
    [InlineData("auth.registrationEnabled", "Sentinel:Auth:RegistrationEnabled", "False", "false")]
    [InlineData("github.repository", "Sentinel:GitHub:Repository", "acme/payments", "acme/payments")]
    public void Read_ConfiguredValue_InTheFormThePageUses(string key, string configKey, string configured, string expected)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection([new(configKey, configured)]).Build();

        SettingsCatalog.Find(key)!.Read(configuration).ShouldBe(expected);
    }

    [Fact]
    public void Secrets_IsSet_FalseForAPrivateKeyFileThatIsNotThere()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection([new("SENTINEL_GITHUB_PRIVATE_KEY_PATH", "/no/such/file"), new("Sentinel:Gemini:cfgApiKey", "x")]).Build();

        SettingsCatalog.Secrets.Single(s => s.Key == SettingsCatalog.GitHubKeySecret).IsSet(configuration).ShouldBeFalse();
        SettingsCatalog.Secrets.Single(s => s.Key == SettingsCatalog.LlmKeySecret("Gemini")).IsSet(configuration).ShouldBeTrue();
    }
}
