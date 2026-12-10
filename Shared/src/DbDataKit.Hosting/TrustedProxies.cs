using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.HttpOverrides;

namespace DbDataKit.Hosting;

/// <summary>
/// The proxies in front of a listener whose forwarded headers are believed. A request from a listed proxy takes the client's address from
/// <c>X-Forwarded-For</c>, the scheme from <c>X-Forwarded-Proto</c> and the host name from <c>X-Forwarded-Host</c>, so everything after this step
/// sees the request as the browser sent it. A request from any other address has every <c>X-Forwarded-*</c> header removed, so nothing after this
/// step can be told another name, scheme, address or path prefix by a client.
/// </summary>
public static class TrustedProxies
{
    /// <summary>The headers removed from a request that did not come from a listed proxy.</summary>
    public static readonly string[] ForwardedHeaderNames = ["X-Forwarded-For", "X-Forwarded-Proto", "X-Forwarded-Host", "X-Forwarded-Prefix"];

    /// <summary>
    /// Adds the step to the pipeline. Call it first, before anything that reads the host name, the scheme or the client's address. <c>X-Forwarded-Prefix</c>
    /// from a listed proxy is left on the request for the parts that read it; the step does not change the path.
    /// </summary>
    public static IApplicationBuilder UseTrustedProxies(this IApplicationBuilder app, ForwardedHeadersPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(policy);
        app.Use((context, next) =>
        {
            if (!policy.Trusts(context.Connection.RemoteIpAddress))
                foreach (var name in ForwardedHeaderNames) context.Request.Headers.Remove(name);
            return next(context);
        });
        if (!policy.Enabled) return app;
        var options = new ForwardedHeadersOptions();
        DbDataHostExtensions.ApplyForwardedHeaders(policy, options);
        options.ForwardedHeaders |= ForwardedHeaders.XForwardedHost;
        return app.UseForwardedHeaders(options);
    }
}
