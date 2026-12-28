using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using DbDataKit.Connections;
using DbDataKit.Dialect;
using DbDataKit.Failures;
using DbDataKit.Secrets;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace DbDataKit.Hosting.Tests;

public class FailureDetailTests
{
    private sealed class EngineException(string message, string sqlState) : DbException(message)
    {
        public override string SqlState => sqlState;
    }

    private static async Task<WebApplication> StartAsync(Action<WebApplication> map)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        // the service's log, which keeps each failure's detail, in a folder of the test's own (the system cleans the temp folder)
        var logs = Directory.CreateTempSubdirectory("dbdatakit-hosting-logs-").FullName;
        builder.UseDbDataHost(o => { o.Product = "TestProduct"; o.Version = "1.2.3"; o.LogFolder = logs; }, args: []);
        var app = builder.Build();
        app.UseDbDataPipeline();
        map(app);
        await app.StartAsync(TestContext.Current.CancellationToken);
        return app;
    }

    [Fact]
    public async Task A_request_that_fails_answers_the_classified_words_and_an_id_and_the_administrator_reads_the_redacted_detail_by_it()
    {
        // a value no other test registers, resolved as the process resolves any secret
        var secret = "canary-" + Guid.NewGuid().ToString("N");
        Redactor.Process.Register(secret);
        await using var app = await StartAsync(a =>
        {
            a.MapGet("/driver", () =>
            {
                try { throw new EngineException($"column \"regoin\" does not exist (login {secret})", "42703"); }
                catch (EngineException engine) { throw new ConnectionFailureException(new FailureClassifier().Classify(engine, new EngineId("db")), engine); }
            });
            a.MapGet("/ours", () => (IResult)Throw());
        });
        static IResult Throw()
        {
            try { throw new IOException("the disk said no"); }
            catch (IOException ex) { throw new InvalidOperationException("The cache could not be written.", ex); }
        }
        var client = app.GetTestClient();
        var store = app.Services.GetRequiredService<IFailureDetails>();

        using var driver = await client.GetAsync("/driver", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.InternalServerError, driver.StatusCode);
        var answer = (await driver.Content.ReadFromJsonAsync<JsonObject>(TestContext.Current.CancellationToken))!;
        var id = (string)answer["failure"]!;
        Assert.Equal($"The statement was not accepted by the server. [db 42703] (failure {id})", (string)answer["error"]!);
        Assert.DoesNotContain("regoin", answer.ToJsonString(), StringComparison.Ordinal);

        var detail = store.Find(id)!;
        Assert.Equal("GET /driver", detail.Where);
        Assert.Equal("42703", detail.EngineCode);
        Assert.Equal($"column \"regoin\" does not exist (login ***)", detail.EngineMessage);
        Assert.Equal(typeof(ConnectionFailureException).FullName, detail.Exceptions[0].Type);
        Assert.Contains(detail.Exceptions, e => e.Message.Contains("column \"regoin\" does not exist", StringComparison.Ordinal));
        Assert.DoesNotContain(detail.Exceptions, e => e.Message.Contains(secret, StringComparison.Ordinal));
        Assert.All(detail.Exceptions, e => Assert.False(string.IsNullOrEmpty(e.StackTrace)));

        using var ours = await client.GetAsync("/ours", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.InternalServerError, ours.StatusCode);
        var plain = (await ours.Content.ReadFromJsonAsync<JsonObject>(TestContext.Current.CancellationToken))!;
        var plainId = (string)plain["failure"]!;
        Assert.Equal($"{FailureDetail.ServiceFailedWords} (failure {plainId})", (string)plain["error"]!);
        var kept = store.Find(plainId)!;
        Assert.Null(kept.Kind);
        Assert.Equal(["The cache could not be written.", "the disk said no"], kept.Exceptions.Select(e => e.Message).ToArray());
        Assert.Contains(nameof(Throw), kept.Exceptions[0].StackTrace!, StringComparison.Ordinal);
        Assert.NotEqual(id, plainId);
    }

    [Fact]
    public async Task A_request_that_succeeds_or_is_refused_in_words_is_not_a_failure()
    {
        await using var app = await StartAsync(a =>
        {
            a.MapGet("/fine", () => Results.Json(new { ok = true }));
            a.MapGet("/refused", () => Results.BadRequest(new { error = "Name the table." }));
        });
        var client = app.GetTestClient();
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/fine", TestContext.Current.CancellationToken)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/refused", TestContext.Current.CancellationToken)).StatusCode);
        Assert.Empty(app.Services.GetRequiredService<IFailureDetails>().Recent(10));
    }
}
