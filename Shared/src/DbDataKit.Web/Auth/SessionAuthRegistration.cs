using DbDataKit.Operations;
using DbDataKit.State;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace DbDataKit.Web.Auth;

/// <summary>
/// The registrations every host that signs people in shares: the options, the current user, the passkeys, the account, session and invitation stores of the <c>identity</c> module over the host's
/// <see cref="StateDatabase"/>, the session scheme, and the two policies with the fallback that closes anything unmarked. The policies read role claims, which the host's <see cref="IHostRoles"/> gives a
/// session (none without one). A host that makes a first-run invitation registers <see cref="BootstrapInvite"/> itself.
/// </summary>
public static class SessionAuthRegistration
{
    /// <param name="services">The host's services.</param>
    /// <param name="product">Whose sign-in this is; every cookie, section and claim derives from it.</param>
    /// <param name="state">The host's state database (a product may register a type derived from <see cref="StateDatabase"/>, so it says how to get it).</param>
    /// <param name="passkeys">The passkey options, built from the host's own configuration and public address.</param>
    /// <returns>The authentication builder, with the session scheme added.</returns>
    public static AuthenticationBuilder AddSessionAuth(this IServiceCollection services, AuthProduct product, Func<IServiceProvider, StateDatabase> state, Func<IServiceProvider, PasskeyOptions> passkeys)
    {
        services.AddHttpContextAccessor();
        services.AddSingleton(sp => AuthOptions.FromConfiguration(sp.GetRequiredService<IConfiguration>(), product));
        // A singleton that reads IHttpContextAccessor per call: a scoped current user would make every singleton that records who did something fail to construct.
        services.AddSingleton<CurrentUser>();
        services.AddSingleton(passkeys);
        services.AddSingleton<PasskeyService>();
        // The people are the identity module's: a database without the module has none, and is refused by name rather than read as if it had no accounts
        services.AddSingleton<IUserAccounts>(sp => new IdentityUserStore(WithLayout(state(sp))));
        services.AddSingleton<ISessionStore>(sp => new IdentitySessionStore(WithLayout(state(sp)), sp.GetService<SessionSettings>()));
        services.AddSingleton<IInviteStore>(sp => new IdentityInviteStore(WithLayout(state(sp))));
        services.AddSingleton<IOneTimeValues>(sp => new IdentityOneTimeValues(WithLayout(state(sp))));
        // the users and invitations as operations, and the one path they are called through; a host that offers operations to agents registers its own pipeline (its rule stages, its audit) first
        services.AddSingleton<UserOperations>();
        services.TryAddSingleton(sp => new OperationPipeline(new OperationPipelineOptions { Audit = sp.GetService<IOperationAudit>() }));

        // One scheme for every request, so there is one answer to "who is this".
        var authentication = services
            .AddAuthentication(product.SchemeName)
            .AddScheme<AuthenticationSchemeOptions, SessionAuthenticationHandler>(product.SchemeName, _ => { });

        services.AddAuthorizationBuilder()
            .AddPolicy(Policies.Admin, policy => policy.RequireRole(OperationRoles.Admin))
            // An admin is a viewer too: the role claims carry what each role implies, so the policy asks for one name.
            .AddPolicy(Policies.Viewer, policy => policy.RequireRole(OperationRoles.Viewer))
            .AddPolicy(Policies.SignedIn, policy => policy.RequireAuthenticatedUser().RequireClaim(product.UserIdClaim))
            // Anything unmarked is closed: an endpoint added later is admin-only by omission rather than open by omission.
            .SetFallbackPolicy(new AuthorizationPolicyBuilder()
                .RequireAuthenticatedUser()
                .RequireRole(OperationRoles.Admin)
                .Build());
        return authentication;
    }

    private static StateDatabase WithLayout(StateDatabase database) =>
        database.Layout.Has(IdentityModule.Name) ? database
            : throw new InvalidOperationException($"Signing people in needs the state module '{IdentityModule.Name}'; this state database does not have it.");
}
