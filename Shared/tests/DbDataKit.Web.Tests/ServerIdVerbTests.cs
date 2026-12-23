using DbDataKit.Cli;
using DbDataKit.Web.Trust;
using Xunit;

namespace DbDataKit.Web.Tests;

public sealed class ServerIdVerbTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("server-id").FullName;
    private string ServerYaml => Path.Combine(_dir, "server.yaml");

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public async Task Server_id_prints_the_instance_id_without_making_one()
    {
        var verb = ServerIdVerb.Create(_ => ServerIdVerb.Known(ServerYaml));
        var (error, output) = (new StringWriter(), new StringWriter());
        Assert.Equal(CliExit.Failure, await verb.Run([], new CliContext(output, error, TextReader.Null)));
        Assert.Contains("no instance id yet", error.ToString());
        Assert.False(File.Exists(ServerYaml));

        var id = ServerIdentity.InstanceId(ServerYaml, "runner", "dbdatakit-runner server");
        var context = new CliContext(output, error, TextReader.Null);
        Assert.Equal(CliExit.Ok, await verb.Run([], context));
        Assert.Equal(id, output.ToString().Trim());
        Assert.Equal(id, context.Data["id"]);
        Assert.Equal(id, ServerIdentity.Read(ServerYaml));
    }
}
