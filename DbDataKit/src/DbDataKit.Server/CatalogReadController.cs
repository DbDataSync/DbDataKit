using DbDataKit.State;
using DbDataKit.Web.Auth;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DbDataKit.Server;

/// <summary>
/// The read of a database's shape for a project of a Workspace server, from a channel of a Runner (<see cref="ConsoleCatalogRead"/>):
/// <list type="bullet">
/// <item><c>GET api/workspace-catalog/{server}/{workspace}/{project}/channels?runner=&amp;connection=</c>: the channels of the project's package on the Runner, whether each binds the connection's slot, and the one to offer first.</item>
/// <item><c>POST api/workspace-catalog/{server}/{workspace}/{project}/read</c> with <c>{"runner", "channel", "connection", "schema"?, "table"?, "reader"?}</c>: starts the read as the signed-in person and waits for it up to ten seconds; <c>reader</c>
/// <c>package</c> reads with the project's own package instead of the Runner's built-in one.</item>
/// <item><c>GET api/workspace-catalog/{server}/{workspace}/{project}/read/{run}?runner=&amp;channel=&amp;connection=&amp;reader=</c>: the read after the console stopped waiting.</item>
/// <item><c>POST api/workspace-catalog/{server}/{workspace}/{project}/describe</c> with <c>{"runner", "channel", "connection", "sql", "reader"?}</c>: the columns of a query, described (never run) by the Runner's built-in task, or the project's own, as the
/// signed-in person; it waits up to ten seconds, and <c>GET .../describe/{run}?runner=&amp;channel=&amp;connection=&amp;reader=</c> answers it after that.</item>
/// <item><c>POST api/workspace-catalog/{server}/{workspace}/{project}/facts</c> with <c>{"runner", "channel", "connection"}</c> and <c>GET .../facts/{run}</c>: the server's version and the database settings checks name, read by the Runner's built-in task as the person.</item>
/// <item><c>POST api/workspace-catalog/{server}/{workspace}/{project}/gateway-read</c> with <c>{"gateway", "connection", "data_source"?, "adopt"?}</c>: the shape of a Gateway's data source, read by the Gateway with its own login, asked as the
/// signed-in person (<see cref="ConsoleCatalogRead.GatewayAsync"/>).</item>
/// <item><c>POST api/workspace-catalog/{server}/{workspace}/{project}/binding-test</c> with <c>{"runner", "channel", "connection", "role"?}</c>: the Runner's test of the connection's slot in the channel, with no version needed, asked as the
/// signed-in person (<see cref="ConsoleDraftBindingTest"/>).</item>
/// </list>
/// Any signed-in person may ask: the Workspace server decides whether they may read the project, and the Runner or the Gateway whether they may read or test there (the token the console sends carries what they hold on each). A read in
/// production goes ahead; the screen warns before it asks.
/// </summary>
[ApiController]
[Route("api/workspace-catalog/{server}/{workspace}/{project}")]
[Authorize(Policies.Viewer)]
public sealed class CatalogReadController(ConsoleCatalogRead reads, ConsoleDraftBindingTest tests, CurrentUser current) : ControllerBase
{
    [HttpGet("channels")]
    public async Task<IActionResult> Channels(string server, string workspace, string project, [FromQuery] string? runner, [FromQuery] string? connection, CancellationToken ct) =>
        Answer(await reads.ChannelsAsync(server, workspace, project, runner, connection, ct));

    [HttpPost("read")]
    public async Task<IActionResult> Read(string server, string workspace, string project, [FromBody] CatalogReadBody body, CancellationToken ct)
    {
        if (current.Id is not { } id) return Unauthorized(new { error = "Sign in first." });
        return Answer(await reads.StartAsync(server, workspace, project, body, current.Name is { Length: > 0 } name ? name : id, ct));
    }

    [HttpGet("read/{run}")]
    public async Task<IActionResult> Follow(string server, string workspace, string project, string run, [FromQuery] string? runner, [FromQuery] string? channel, [FromQuery] string? connection, [FromQuery] string? reader, CancellationToken ct) =>
        Answer(await reads.FollowAsync(server, workspace, project, runner, channel, connection, run, ct, reader));

    [HttpPost("describe")]
    public async Task<IActionResult> Describe(string server, string workspace, string project, [FromBody] DescribeBody body, CancellationToken ct)
    {
        if (current.Id is not { } id) return Unauthorized(new { error = "Sign in first." });
        return Answer(await reads.StartDescribeAsync(server, workspace, project, body, current.Name is { Length: > 0 } name ? name : id, ct));
    }

    [HttpGet("describe/{run}")]
    public async Task<IActionResult> FollowDescribe(string server, string workspace, string project, string run, [FromQuery] string? runner, [FromQuery] string? channel, [FromQuery] string? connection, [FromQuery] string? reader, CancellationToken ct) =>
        Answer(await reads.FollowDescribeAsync(server, workspace, project, runner, channel, connection, run, ct, reader));

    [HttpPost("facts")]
    public async Task<IActionResult> Facts(string server, string workspace, string project, [FromBody] FactsBody body, CancellationToken ct)
    {
        if (current.Id is not { } id) return Unauthorized(new { error = "Sign in first." });
        return Answer(await reads.StartFactsAsync(server, workspace, project, body, current.Name is { Length: > 0 } name ? name : id, ct));
    }

    [HttpGet("facts/{run}")]
    public async Task<IActionResult> FollowFacts(string server, string workspace, string project, string run, [FromQuery] string? runner, [FromQuery] string? channel, [FromQuery] string? connection, CancellationToken ct) =>
        Answer(await reads.FollowFactsAsync(server, workspace, project, runner, channel, connection, run, ct));

    [HttpPost("gateway-read")]
    public async Task<IActionResult> GatewayRead(string server, string workspace, string project, [FromBody] GatewayReadBody body, CancellationToken ct)
    {
        if (current.Id is not { } id) return Unauthorized(new { error = "Sign in first." });
        return Answer(await reads.GatewayAsync(server, workspace, project, body, new RelayPerson(id, current.Name), ct));
    }

    [HttpPost("binding-test")]
    public async Task<IActionResult> BindingTest(string server, string workspace, string project, [FromBody] DraftBindingTestBody body, CancellationToken ct)
    {
        if (current.Id is not { } id) return Unauthorized(new { error = "Sign in first." });
        return Answer(await tests.TestAsync(server, workspace, project, body, id, ct));
    }

    private ObjectResult Answer(CatalogReadAnswer answer) => StatusCode(answer.Status, answer.Body);
}
