namespace DbDataKit.Jobs.Api;

/// <summary>A counter a job declares once, as a static value (<c>static readonly Counter Rows = new("rows");</c>); <see cref="IRun.Count"/> counts against it.</summary>
public sealed record Counter(string Name);

/// <summary>What the run does with a unit that throws.</summary>
public enum OnFailure
{
    /// <summary>Record it failed, go on with the others; the run ends <c>CompletedWithFailures</c> (the default).</summary>
    Continue,
    /// <summary>Stop at the first failure: the rest are recorded skipped and the run fails with that unit's error (<see cref="UnitFailedException"/>).</summary>
    Stop,
}

public sealed record UnitOptions(OnFailure OnFailure = OnFailure.Continue);

/// <summary>A step a job declares, without its types: what the manifest and the console list.</summary>
public interface IStepDefinition
{
    string Name { get; }

    /// <summary>The input type, as the manifest lists it.</summary>
    Type InputType { get; }

    /// <summary>The result type: the value's type, or <see cref="IPayload"/> for a stream.</summary>
    Type ResultType { get; }

    bool IsStream { get; }
}

/// <summary>A step whose result is a small typed value, kept as JSON. <typeparamref name="TOut"/> has to round-trip through System.Text.Json. <see cref="Key"/> gives the key the result is stored under.</summary>
/// <param name="Name">The step's name, unique among the job's steps.</param>
/// <param name="Key">The key of one input: the step runs once per key in an attempt chain.</param>
public sealed record ValueStep<TIn, TOut>(string Name, Func<TIn, string> Key) : IStepDefinition
{
    public Type InputType => typeof(TIn);

    public Type ResultType => typeof(TOut);

    public bool IsStream => false;
}

/// <summary>A step whose result is a payload written in chunks, never held in memory (an <see cref="IPayload"/>).</summary>
/// <param name="Name">The step's name, unique among the job's steps.</param>
/// <param name="Key">The key of one input: the step runs once per key in an attempt chain.</param>
/// <param name="MediaType">The payload's media type, or null.</param>
public sealed record StreamStep<TIn>(string Name, Func<TIn, string> Key, string? MediaType = null) : IStepDefinition
{
    public Type InputType => typeof(TIn);

    public Type ResultType => typeof(IPayload);

    public bool IsStream => true;
}

/// <summary>A unit a job declares, without its item type.</summary>
public interface IUnitDefinition
{
    string Name { get; }

    Type ItemType { get; }
}

/// <summary>A unit: one piece of a loop, run once per key in an attempt chain (<c>static readonly Unit&lt;Customer&gt; Customer = new("customer", c =&gt; c.Id);</c>).</summary>
/// <param name="Name">The unit's name, unique among the job's units.</param>
/// <param name="Key">The key of one item.</param>
public sealed record Unit<T>(string Name, Func<T, string> Key) : IUnitDefinition
{
    public Type ItemType => typeof(T);
}

/// <summary>The call of a value step before its recovery is chosen: only <see cref="Repeatable"/>, <see cref="Ask"/> and <see cref="Check"/> exist, so a step cannot run without saying what a crash in the middle means.</summary>
public interface IStepCall<TOut>
{
    /// <summary>A crash in the middle means: run the body again (it is harmless to repeat).</summary>
    IValueRunner<TOut> Repeatable();

    /// <summary>A crash in the middle means: stop and ask an operator.</summary>
    IValueRunner<TOut> Ask();

    /// <summary>A crash in the middle means: call <paramref name="check"/>; a non-null result is the step's result and the body does not run, null runs the body.</summary>
    IValueRunner<TOut> Check(Func<CancellationToken, Task<TOut?>> check);
}

/// <summary>A value step with its recovery chosen: it can run.</summary>
public interface IValueRunner<TOut>
{
    /// <summary>Runs the body at most once per key in the attempt chain and returns its result, stored before this returns; a retry answers from memory.</summary>
    Task<TOut> RunAsync(Func<CancellationToken, Task<TOut>> body, CancellationToken ct);
}

/// <summary>The call of a streaming step before its recovery is chosen.</summary>
public interface IStreamStepCall
{
    IStreamRunner Repeatable();

    IStreamRunner Ask();

    IStreamRunner Check(Func<CancellationToken, Task<IPayload?>> check);
}

/// <summary>A streaming step with its recovery chosen: it can stream.</summary>
public interface IStreamRunner
{
    /// <summary>
    /// Hands the body a write-only stream that writes a payload (chunks of 1 MiB, SHA-256 as it goes, one chunk in memory). The payload is complete only when the body returns normally; the returned
    /// <see cref="IPayload"/> reads it back.
    /// </summary>
    Task<IPayload> StreamAsync(Func<Stream, CancellationToken, Task> body, CancellationToken ct);
}

/// <summary>A payload the Runner keeps: a streamed step's result, a rejected record. <see cref="OpenRead"/> streams it back one chunk at a time and checks its hash at the end.</summary>
public interface IPayload
{
    Guid Id { get; }

    long Size { get; }

    string? Sha256 { get; }

    string? MediaType { get; }

    /// <summary>A forward-only stream of the bytes, holding one chunk at a time; at its end the size and SHA-256 recorded at write time are checked.</summary>
    Stream OpenRead();

    /// <summary>The whole payload in memory, refused over <paramref name="maxBytes"/> (16 MiB by default): a payload that big is read as a stream.</summary>
    Task<byte[]> ReadAllBytesAsync(CancellationToken ct = default, long maxBytes = 16 * 1024 * 1024);
}
