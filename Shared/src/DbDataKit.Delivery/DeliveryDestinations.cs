using DbDataKit.Connections;
using DbDataKit.Outbound;
using DbDataKit.Secrets;

namespace DbDataKit.Delivery;

/// <summary>Where a connection that a message can be sent through reaches, for a check against a service's outbound list before anything is sent.</summary>
public static class DeliveryDestinations
{
    /// <summary>
    /// The mail server of an <c>smtp</c> connection, or the host of a webhook's address (read from its secret when the whole address is one). Null for another kind of connection and for an address
    /// that cannot be read now, which the check of the connection's secret references names.
    /// </summary>
    public static async Task<OutboundDestination?> OfAsync(ConnectionDefinition definition, ISecretResolver resolver, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (definition.Smtp is { } smtp) return new OutboundDestination(OutboundDestination.NormalizeHost(smtp.Host), smtp.Port ?? SmtpSpec.DefaultPort(smtp.Tls));
        if (definition.Webhook is null || definition.Endpoint is not { } endpoint) return null;
        if (EndpointTemplate.IsHidden(endpoint))
        {
            if (!SecretRef.TryParse(endpoint, out var reference)) return null;
            try
            {
                using var value = await resolver.ResolveAsync(reference, cancellationToken).ConfigureAwait(false);
                endpoint = value.RevealString();
            }
            catch (SecretNotFoundException)
            {
                // recovery: the reference is reported as one the service cannot read
                return null;
            }
        }

        return Uri.TryCreate(endpoint, UriKind.Absolute, out var address) ? OutboundDestination.FromUri(address) : null;
    }
}
