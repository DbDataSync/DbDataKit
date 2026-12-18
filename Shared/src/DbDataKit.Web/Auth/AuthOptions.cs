using Microsoft.Extensions.Configuration;

namespace DbDataKit.Web.Auth;

/// <summary>A recurring two-state config value, never a bare boolean in the file: a mode name says what it means where a person reads it, and leaves room for a third state.</summary>
public enum FeatureMode { Disabled, Enabled }

/// <summary>
/// How this deployment signs people in, read from the product's <c>Auth</c> configuration section (<see cref="AuthProduct.Section"/>). Nothing in it says who may do what: that is the host's
/// <see cref="IHostRoles"/>, which for the console is the identity home's role assignments and group mappings.
/// </summary>
public sealed class AuthOptions
{
    /// <summary>The product whose sign-in this is.</summary>
    public required AuthProduct Product { get; init; }

    /// <summary>The name of the session cookie (<see cref="AuthProduct.SessionCookie"/>).</summary>
    public string CookieName => Product.SessionCookie;

    /// <summary>
    /// The settings that used to give roles outside the identity home, with what replaced each: a Windows group named in the product's own settings, and a request trusted for the network it
    /// came from. A configuration that still sets one is refused at the start, naming it, so a role nobody assigned is never given silently.
    /// </summary>
    public static IReadOnlyList<(string Key, string Instead)> Removed { get; } =
    [
        ("Windows", "Windows groups give roles through the identity home's group mappings (identity map-group --source windows)."),
        ("Network", "A request is never trusted for the network it came from: sign in, or use a personal access token of the identity home."),
    ];

    public static AuthOptions FromConfiguration(IConfiguration configuration, AuthProduct product)
    {
        foreach (var (key, instead) in Removed)
        {
            var section = configuration.GetSection($"{product.Section}:{key}");
            if (section.Exists())
                throw new InvalidOperationException($"The setting {section.Path} is no longer read. {instead} Remove it from the configuration.");
        }
        return new AuthOptions { Product = product };
    }
}

/// <summary>Shared by every mode-string-backed setting, so <c>enabled</c>/<c>disabled</c> parse identically everywhere rather than each options class rolling its own.</summary>
public static class ConfigEnum
{
    public static TEnum Parse<TEnum>(string? value, TEnum fallback) where TEnum : struct, Enum =>
        Enum.TryParse<TEnum>(value, ignoreCase: true, out var parsed) ? parsed : fallback;
}
