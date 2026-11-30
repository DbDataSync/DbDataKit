using System.Reflection;
using DbDataKit.Connections.Api;
using DbDataKit.Connections.Api.Database;
using DbDataKit.Connections.Api.Files;
using DbDataKit.Connections.Api.Http;

namespace DbDataKit.Connections.Api.Tests;

/// <summary>The connection APIs are contract packages: each references the framework, Apache.Arrow (the database API) and the other connection API packages only, so a plugin can build against them with nothing else of the suite. Each names its version.</summary>
public sealed class ContractTests
{
    public static TheoryData<string> Contracts => new() { "files", "database", "http", "common" };

    private static Assembly Of(string api) => api switch
    {
        "files" => typeof(IFilesConnection).Assembly,
        "database" => typeof(IDatabaseConnection).Assembly,
        "http" => typeof(IHttpConnection).Assembly,
        _ => typeof(ConnectionApiFailure).Assembly,
    };

    [Theory]
    [MemberData(nameof(Contracts))]
    public void A_contract_package_references_nothing_of_the_suite_but_the_connection_apis(string api)
    {
        var references = Of(api).GetReferencedAssemblies().Select(a => a.Name!).ToList();
        var outside = references.Where(n => !(n.StartsWith("System", StringComparison.Ordinal) || n is "netstandard" or "mscorlib" or "Microsoft.Win32.Primitives" || n == "Apache.Arrow" && api == "database" || n.StartsWith("DbDataKit.Connections.Api", StringComparison.Ordinal))).ToList();
        Assert.True(outside.Count == 0, $"{Of(api).GetName().Name} references {string.Join(", ", outside)}");
    }

    [Fact]
    public void Each_api_is_version_one_and_reads_as_name_and_version()
    {
        Assert.Equal("files/1", FilesApi.Id.ToString());
        Assert.Equal("database/1", DatabaseApi.Id.ToString());
        Assert.Equal("http/1", HttpApi.Id.ToString());
    }

    [Theory]
    [InlineData(ConnectionApiFailureKind.Network, true)]
    [InlineData(ConnectionApiFailureKind.Timeout, true)]
    [InlineData(ConnectionApiFailureKind.RateLimited, true)]
    [InlineData(ConnectionApiFailureKind.Unavailable, true)]
    [InlineData(ConnectionApiFailureKind.Login, false)]
    [InlineData(ConnectionApiFailureKind.Permission, false)]
    [InlineData(ConnectionApiFailureKind.NotFound, false)]
    [InlineData(ConnectionApiFailureKind.Syntax, false)]
    [InlineData(ConnectionApiFailureKind.Unsupported, false)]
    public void Only_a_failure_that_can_pass_is_temporary(ConnectionApiFailureKind kind, bool temporary) =>
        Assert.Equal(temporary, new ConnectionApiFailure(kind, "x").IsTemporary);

    [Fact]
    public void A_failure_says_its_kind_in_a_fixed_sentence_and_its_code_and_keeps_the_cause()
    {
        var cause = new IOException("the server said: password=hunter2");
        var e = new ConnectionApiException(new ConnectionApiFailure(ConnectionApiFailureKind.NotFound, "sftp-not-found"), cause);
        Assert.Equal("The address or object was not found. [sftp-not-found]", e.Message);
        Assert.Same(cause, e.InnerException);
    }

    [Fact]
    public void A_json_request_carries_its_body_and_key_and_a_response_that_is_not_json_is_a_syntax_failure()
    {
        var request = HttpApiRequest.Json("POST", "orders", new { OrderId = 7 }, idempotencyKey: "k-7");
        Assert.Equal("""{"orderId":7}""", System.Text.Encoding.UTF8.GetString(request.Body!));
        Assert.Equal(("application/json", "k-7"), (request.ContentType, request.IdempotencyKey));
        var response = new HttpApiResponse(200, new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase) { ["Content-Type"] = ["text/plain"] }, "not json"u8.ToArray());
        Assert.Equal("text/plain", response.Header("content-type"));
        Assert.Equal(ConnectionApiFailureKind.Syntax, Assert.Throws<ConnectionApiException>(() => response.Json()).Failure.Kind);
    }
}
