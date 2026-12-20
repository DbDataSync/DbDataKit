using System.Net;
using System.Security.Cryptography;
using DbDataKit.Secrets.Store;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace DbDataKit.Hosting;

/// <summary>
/// The keys a service checks the Windows front's header with: the key derived from the service's own key, which the service asks its host for, and,
/// while the host's master key is being rotated, the one derived from the other key the host gives. The keys are asked for when the first header
/// arrives, and again (at most once a minute) when a header does not check, so a service that runs through a rotation of the master key takes the
/// new key without a restart.
/// Design: docs/host-service.md#the-windows-front
/// </summary>
public sealed class HostFrontKeys
{
    private static readonly Lazy<HostFrontKeys?> FromHost = new(() =>
        Environment.GetEnvironmentVariable(HostApiProtocol.VariableName) is { Length: > 0 } endpoint
            ? new HostFrontKeys(() => Ask(endpoint))
            : null);

    private readonly Func<IReadOnlyList<byte[]>> _load;
    private readonly TimeProvider _clock;
    private readonly object _gate = new();
    private IReadOnlyList<byte[]>? _keys;
    private DateTimeOffset _loaded = DateTimeOffset.MinValue;

    /// <summary>Keys from <paramref name="load"/>, asked for once and again when a header does not check.</summary>
    public HostFrontKeys(Func<IReadOnlyList<byte[]>> load, TimeProvider? clock = null)
    {
        _load = load;
        _clock = clock ?? TimeProvider.System;
    }

    /// <summary>The keys of a service whose host set <see cref="HostApiProtocol.VariableName"/>; null for a service that runs without a host service.</summary>
    public static HostFrontKeys? Host => FromHost.Value;

    /// <summary>The keys as they were last asked for.</summary>
    public IReadOnlyList<byte[]> Current
    {
        get
        {
            lock (_gate)
            {
                if (_keys is null) Load();
                return _keys!;
            }
        }
    }

    /// <summary>Asks for the keys again unless they were asked for within the last minute; true when it did.</summary>
    public bool Refresh()
    {
        lock (_gate)
        {
            if (_clock.GetUtcNow() - _loaded < TimeSpan.FromMinutes(1)) return false;
            Load();
            return true;
        }
    }

    private void Load()
    {
        _loaded = _clock.GetUtcNow();
        _keys = _load();
    }

    private static IReadOnlyList<byte[]> Ask(string endpoint)
    {
        var keys = HostApiProtocol.GetKeys(endpoint, null, TimeSpan.FromSeconds(30));
        try
        {
            return keys.Other is { } other ? [HostFrontHeader.KeyFrom(keys.Key), HostFrontHeader.KeyFrom(other)] : [HostFrontHeader.KeyFrom(keys.Key)];
        }
        finally
        {
            CryptographicOperations.ZeroMemory(keys.Key);
            if (keys.Other is { } other) CryptographicOperations.ZeroMemory(other);
        }
    }
}

/// <summary>
/// The first step of a service's pipeline behind the host service's Windows front. The front forwards each request to the service's container over
/// the machine's loopback (or to the host's VM), so the service would see the front as the client: the front's signed header
/// (<see cref="HostFrontHeader"/>) names the client and, after a Windows sign-in, the person. This step believes the header only when it checks
/// with the service's key: it then makes the request's client address the one the header names, so the audit, the throttles and
/// <c>trustedProxies</c> see the client, and sets <see cref="HostFrontRequest"/> as a feature of the request. A header that does not check is
/// removed and written to the log, and the request goes on as one that did not come through the front: nobody is signed in by it. A service
/// that runs without a host service removes any such header.
/// Design: docs/host-service.md#the-windows-front
/// </summary>
public static class HostFront
{
    /// <summary>Adds the step. Call it first, before anything that reads the client's address or signs anyone in.</summary>
    /// <param name="app">The service's pipeline.</param>
    /// <param name="keys">The keys the header is checked with; by default the ones the service's host gives (<see cref="HostFrontKeys.Host"/>).</param>
    /// <param name="clock">The clock the header's age is checked against.</param>
    public static IApplicationBuilder UseHostFront(this IApplicationBuilder app, HostFrontKeys? keys = null, TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(app);
        var checkWith = keys ?? HostFrontKeys.Host;
        var time = clock ?? TimeProvider.System;
        var log = app.ApplicationServices.GetService<ILoggerFactory>()?.CreateLogger(typeof(HostFront).FullName!) ?? NullLogger.Instance;
        app.Use((context, next) =>
        {
            var header = context.Request.Headers[HostFrontHeader.Name].ToString();
            if (header.Length == 0) return next(context);
            context.Request.Headers.Remove(HostFrontHeader.Name);
            if (checkWith is null)
            {
                log.LogWarning("A request from {Client} carried the header of the host service's front, and this service runs without a host service; the header was removed.", context.Connection.RemoteIpAddress);
                return next(context);
            }
            if (Check(header, checkWith, time, out var refusal) is { } claims && IPAddress.TryParse(claims.Client, out var client))
            {
                context.Connection.RemoteIpAddress = client;
                context.Connection.RemotePort = claims.ClientPort;
                context.Features.Set(new HostFrontRequest(claims));
            }
            else
            {
                log.LogWarning("A request from {Client} carried a header of the host service's front that this service does not believe ({Refusal}); it goes on as a request that did not come through the front.",
                    context.Connection.RemoteIpAddress, refusal ?? "it names no IP address");
            }
            return next(context);
        });
        return app;
    }

    /// <summary>What the front said about the request, once its header checked; null for a request that did not come through the front.</summary>
    public static FrontClaims? Of(HttpContext context) => context.Features.Get<HostFrontRequest>()?.Claims;

    private static FrontClaims? Check(string header, HostFrontKeys keys, TimeProvider clock, out string? refusal)
    {
        IReadOnlyList<byte[]> current;
        try
        {
            current = keys.Current;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException or System.Net.Sockets.SocketException or TimeoutException)
        {
            refusal = "the service could not ask its host for its key: " + e.Message;
            return null;
        }
        var claims = HostFrontHeader.Verify(header, current, clock.GetUtcNow(), out refusal);
        if (claims is not null || refusal != HostFrontHeader.NotSigned) return claims;
        // the host's master key may have been rotated since the keys were asked for
        try
        {
            if (!keys.Refresh()) return null;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException or System.Net.Sockets.SocketException or TimeoutException)
        {
            refusal += "; asking the host for the key again failed: " + e.Message;
            return null;
        }
        return HostFrontHeader.Verify(header, keys.Current, clock.GetUtcNow(), out refusal);
    }
}
