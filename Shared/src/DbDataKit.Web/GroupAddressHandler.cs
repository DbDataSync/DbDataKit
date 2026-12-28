namespace DbDataKit.Web.Trust;

/// <summary>
/// A server group with several instances, as a caller knows it: a key that names the group, its name in messages, the address calls to the group are
/// addressed to, and the address of each instance (that address first). <see cref="RegisteredInstance"/> (the console's) and a Runner's link to a
/// Gateway group are both one.
/// </summary>
public interface IGroupInstances
{
    /// <summary>What tells this group from another for <see cref="GroupAddresses"/>.</summary>
    string GroupKey { get; }

    /// <summary>The group's name, as a failure names it.</summary>
    string Name { get; }

    /// <summary>The address a call to the group is addressed to.</summary>
    Uri Url { get; }

    /// <summary>The address of each instance, <see cref="Url"/>'s first.</summary>
    IReadOnlyList<Uri> Addresses { get; }
}

/// <summary>The address of the instance of each group that answered the last call to the group, by <see cref="IGroupInstances.GroupKey"/>; kept in memory.</summary>
public sealed class GroupAddresses
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, Uri> _live = new(StringComparer.Ordinal);

    /// <summary>The address that answered last, when it is still one of the group's instances; the group's own address otherwise.</summary>
    public Uri Of(IGroupInstances group) => _live.TryGetValue(group.GroupKey, out var live) && Holds(group, live) ? live : group.Url;

    public void Answered(IGroupInstances group, Uri address) => _live[group.GroupKey] = new Uri(RegisteredInstance.Authority(address));

    /// <summary>Whether <paramref name="address"/> is one of the group's instances (scheme, host and port compared).</summary>
    public static bool Holds(IGroupInstances group, Uri address) =>
        group.Addresses.Any(a => string.Equals(RegisteredInstance.Authority(a), RegisteredInstance.Authority(address), StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// Sends a call addressed to a group's address to an instance of the group that answers: the one that answered last first, then each other instance
/// the group lists, in order, while the one before cannot be connected to (refused, no route, no answer within <see cref="ConnectTimeout"/>, or a
/// certificate that is not the group's). A request is never sent twice to an instance that received it: a failure after the connection was made, or an
/// answer of any status, ends the call. A call addressed to one instance's own address, or marked <see cref="ThisAddressOnly"/>, goes to that address only.
/// The console calls its registered servers through it and a Runner its linked Gateway groups.
/// Design: docs/install.md#joining-the-console
/// </summary>
public sealed class GroupAddressHandler(HttpMessageHandler inner, Func<IGroupInstances> group, GroupAddresses live) : DelegatingHandler(inner)
{
    /// <summary>How long a call waits to connect to one instance of a group before it tries the next; the connect timeout of the handler under this one.</summary>
    public static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(10);

    /// <summary>Marks a request that asks one instance, at the address it names, even when that is the group's address.</summary>
    public static readonly HttpRequestOptionsKey<bool> ThisAddressOnly = new("dbdatakit.group.this-address-only");

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var entry = group();
        if (request.RequestUri is not { } asked || entry.Addresses.Count < 2 || (request.Options.TryGetValue(ThisAddressOnly, out var only) && only)
            || !string.Equals(RegisteredInstance.Authority(asked), RegisteredInstance.Authority(entry.Url), StringComparison.OrdinalIgnoreCase))
            return await base.SendAsync(request, cancellationToken).ConfigureAwait(false);

        var first = live.Of(entry);
        List<Uri> order = [first, .. entry.Addresses.Where(a => !string.Equals(RegisteredInstance.Authority(a), RegisteredInstance.Authority(first), StringComparison.OrdinalIgnoreCase))];
        var failures = new List<Exception>();
        for (var i = 0; i < order.Count; i++)
        {
            var target = new UriBuilder(asked) { Scheme = order[i].Scheme, Host = order[i].Host, Port = order[i].Port }.Uri;
            var attempt = i == 0 ? request : Copy(request, target);
            if (i == 0) request.RequestUri = target;
            try
            {
                var response = await base.SendAsync(attempt, cancellationToken).ConfigureAwait(false);
                live.Answered(entry, order[i]);
                return response;
            }
            catch (Exception ex) when (NotConnected(ex, cancellationToken))
            {
                // retry: this instance could not be connected to, so the request never reached it; the next instance of the group is asked
                failures.Add(ex);
            }
        }
        // no instance could be connected to: every failure goes on inside the one thrown
        throw new HttpRequestException(HttpRequestError.ConnectionError,
            $"No instance of {entry.Name} could be reached at {string.Join(", ", order.Select(RegisteredInstance.Authority))}: {failures[0].Message}", new AggregateException(failures));
    }

    /// <summary>Whether a call failed before the request reached the instance: no connection, no name, no answer to the connect in time, or a certificate refused.</summary>
    public static bool NotConnected(Exception ex, CancellationToken caller) => ex switch
    {
        HttpRequestException { HttpRequestError: HttpRequestError.ConnectionError or HttpRequestError.NameResolutionError or HttpRequestError.SecureConnectionError } => true,
        OperationCanceledException { InnerException: TimeoutException } => !caller.IsCancellationRequested,
        _ => false,
    };

    private static HttpRequestMessage Copy(HttpRequestMessage request, Uri target)
    {
        var copy = new HttpRequestMessage(request.Method, target) { Content = request.Content, Version = request.Version, VersionPolicy = request.VersionPolicy };
        foreach (var header in request.Headers) copy.Headers.TryAddWithoutValidation(header.Key, header.Value);
        foreach (var option in request.Options) ((IDictionary<string, object?>)copy.Options)[option.Key] = option.Value;
        return copy;
    }
}
