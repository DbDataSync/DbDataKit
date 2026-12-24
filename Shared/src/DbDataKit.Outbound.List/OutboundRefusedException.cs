namespace DbDataKit.Outbound;

/// <summary>A destination that is not on the service's outbound list, or a connection that does not go where it says; nothing was connected.</summary>
public sealed class OutboundRefusedException : Exception
{
    public OutboundRefusedException(string service, string operation, OutboundDestination destination)
        : this(service, operation, destination, $"The {service} service may not connect to {destination} for `{operation}`: it is not on the service's outbound list. An administrator adds it on the service's settings screen or with its `outbound set` command.")
    {
    }

    public OutboundRefusedException(string service, string operation, OutboundDestination destination, string message) : base(message)
    {
        Service = service;
        Operation = operation;
        Destination = destination;
    }

    public string Service { get; }
    public string Operation { get; }
    public OutboundDestination Destination { get; }
}
