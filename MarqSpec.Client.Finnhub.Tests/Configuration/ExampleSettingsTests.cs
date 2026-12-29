using System.Reflection;
using FluentAssertions;
using MarqSpec.Client.Finnhub.Configuration;
using Microsoft.Extensions.Configuration;

namespace MarqSpec.Client.Finnhub.Tests.Configuration;

/// <summary>
/// The samples' <c>appsettings.example.json</c> is the copy-me template for a consumer's settings. These pin it to
/// <see cref="FinnhubOptions"/>: every key it shows must bind, its values must be the real defaults, and it must
/// never carry a key (R-8), so a renamed option or a pasted key fails the build instead of shipping in the docs.
/// </summary>
public sealed class ExampleSettingsTests
{
    private static string ExamplePath => Path.Combine(AppContext.BaseDirectory, "appsettings.example.json");

    private static IConfigurationSection FinnhubSection() =>
        new ConfigurationBuilder().AddJsonFile(ExamplePath, optional: false).Build().GetSection(FinnhubOptions.SectionName);

    private static FinnhubOptions Bind()
    {
        FinnhubOptions options = new();
        FinnhubSection().Bind(options, binder => binder.ErrorOnUnknownConfiguration = true);
        return options;
    }

    [Fact]
    public void Every_key_in_the_example_binds_to_an_option()
    {
        Action bind = () => Bind();

        bind.Should().NotThrow("a key the options do not have would be silently ignored by a consumer's host");
    }

    [Fact]
    public void The_example_shows_the_real_defaults()
    {
        Bind().Should().BeEquivalentTo(new FinnhubOptions(), o => o.Excluding(x => x.ApiKey));
    }

    [Fact]
    public void The_example_shows_every_option()
    {
        // Binding onto new FinnhubOptions() keeps the default for a key the example leaves out, so the defaults test
        // alone cannot see a missing or newly added option. Walk the options type instead.
        List<string> missing = [];
        CollectMissing(typeof(FinnhubOptions), FinnhubSection(), missing);

        missing.Should().BeEmpty("the example claims to show every option, so a new option needs a line in it");
    }

    [Fact]
    public void The_example_carries_no_api_key()
    {
        FinnhubSection()["ApiKey"].Should().BeEmpty("the key comes from FINNHUB_API_KEY or user secrets, never a file");
    }

    [Fact]
    public void The_example_validates_once_a_key_is_supplied()
    {
        FinnhubOptions options = Bind();
        options.ApiKey = "test-key";

        Action validate = options.Validate;

        validate.Should().NotThrow();
    }

    private static void CollectMissing(Type type, IConfigurationSection section, List<string> missing)
    {
        foreach (PropertyInfo property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (property.SetMethod is not { IsPublic: true })
            {
                continue;
            }

            IConfigurationSection child = section.GetSection(property.Name);
            bool nested = property.PropertyType.IsClass && property.PropertyType != typeof(string);
            if (nested)
            {
                CollectMissing(property.PropertyType, child, missing);
            }
            else if (child.Value is null)
            {
                missing.Add(child.Path);
            }
        }
    }
}
