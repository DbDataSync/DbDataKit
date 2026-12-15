using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using DbDataKit.Config.Git;
using DbDataKit.Hosting.Local;
using DbDataKit.Web.Trust;
using DbDataGateway.Data;
using DbDataGateway.Server.Auth;
using DbDataGateway.Server.Configuration;
using DbDataGateway.Server.Data;
using DbDataGateway.Server.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.Options;
using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataGateway.Tests.Config;

public sealed partial class ManagementTests
{
    private readonly ConsoleIdentity build1 = new("build-1", ConsoleSigningKey.Generate());
    private readonly ConsoleIdentity build2 = new("build-2", ConsoleSigningKey.Generate());

    /// <summary>Pairs a server client (a Build server) whose ceiling is Publisher.</summary>
    private async Task<PairedServer> PairPublisherAsync(ConsoleIdentity identity) =>
        await PairingClient.PairAsync(ManagementUrl, Files.Codes().Create(ServerRoles.Close(ServerRole.Publisher)).Code, identity, ClientKind.Server, identity.Id);

    private async Task<HttpResponseMessage> CallAsAsync(ConsoleIdentity identity, PairedServer server, HttpMethod method, string path, ServerRole roles, string? body = null)
    {
        using var http = new HttpClient(PairingClient.Pinned(server.CertificateFingerprint));
        using var request = new HttpRequestMessage(method, new Uri(ManagementUrl, path));
        request.Headers.Add(ManagementAuthentication.TokenHeader, identity.Issuer().Issue(new ConsoleTokenRequest(server.InstanceId, "ada", "Ada", roles)));
        if (body is not null) request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        return await http.SendAsync(request);
    }

    private static string Plain(string name) => Conn.Yaml(name, EngineNames.DuckDb, "Data Source=:memory:");

    [Fact]
    public async Task An_administrator_has_the_gateway_make_a_publisher_code_that_pairs_a_server_once_and_a_publisher_cannot_make_one()
    {
        await StartAsync();
        var admin = await PairAsync();

        var made = await CallAsync(admin, HttpMethod.Post, "/api/v1/pairing-codes", ServerRole.Admin, "{\"name\":\"build\",\"minutes\":5}");
        Assert.Equal(HttpStatusCode.OK, made.StatusCode);
        var code = (string)JsonNode.Parse(await made.Content.ReadAsStringAsync())!["code"]!;

        var publisher = await PairingClient.PairAsync(ManagementUrl, code, build1, ClientKind.Server, build1.Id);
        Assert.Equal(ServerRole.Publisher, publisher.Ceiling);
        await Assert.ThrowsAsync<PairingFailedException>(() => PairingClient.PairAsync(ManagementUrl, code, build2, ClientKind.Server, build2.Id));   // single use

        // a publisher may not make codes (only an administrator, who asked through a console)
        var refused = await CallAsAsync(build1, publisher, HttpMethod.Post, "/api/v1/pairing-codes", ServerRole.Publisher);
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
    }

    [Fact]
    public async Task A_publishing_client_creates_data_sources_stamped_with_its_id_and_changes_and_removes_only_those()
    {
        await StartAsync();
        var admin = await PairAsync();
        var publisher = await PairPublisherAsync(build1);

        var created = await CallAsAsync(build1, publisher, HttpMethod.Put, "/api/v1/data-sources/semantic", ServerRole.Publisher, Put(Plain("semantic"), null));
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        var version = (string)JsonNode.Parse(await created.Content.ReadAsStringAsync())!["version"]!;
        Assert.Contains("managed_by: build-1", File.ReadAllText(PublishedFile("semantic")));
        Assert.True(Options.CurrentValue.DataSources.ContainsKey("semantic"));            // applied at once, like an administrator's

        // an administrator's source, made by hand, is not seen by the client
        await CallAsync(admin, HttpMethod.Put, "/api/v1/data-sources/by-hand", ServerRole.Admin, Put(Plain("by-hand"), null));
        var listed = JsonNode.Parse(await (await CallAsAsync(build1, publisher, HttpMethod.Get, "/api/v1/data-sources", ServerRole.Publisher)).Content.ReadAsStringAsync())!["data_sources"]!.AsArray();
        Assert.Equal(["semantic"], listed.Select(d => (string)d!["name"]!).ToList());
        Assert.Equal("build-1", (string)listed[0]!["managed_by"]!);

        var text = (string)JsonNode.Parse(await (await CallAsAsync(build1, publisher, HttpMethod.Get, "/api/v1/data-sources/semantic", ServerRole.Publisher)).Content.ReadAsStringAsync())!["text"]!;
        var changed = await CallAsAsync(build1, publisher, HttpMethod.Put, "/api/v1/data-sources/semantic", ServerRole.Publisher, Put(text.Replace("schema: connection/1", "schema: connection/1\n# updated"), version));
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        var newVersion = (string)JsonNode.Parse(await changed.Content.ReadAsStringAsync())!["version"]!;

        var removed = await CallAsAsync(build1, publisher, HttpMethod.Delete, $"/api/v1/data-sources/semantic?expected_version={newVersion}", ServerRole.Publisher);
        Assert.Equal(HttpStatusCode.OK, removed.StatusCode);
        Assert.False(File.Exists(PublishedFile("semantic")));
        Assert.True(File.Exists(Path.Combine(ConfigDirectory, "connections", "by-hand.yaml")));
    }

    [Fact]
    public async Task A_publishing_client_cannot_touch_what_was_made_by_hand_or_by_another_client_nor_the_serving_policy()
    {
        await StartAsync();
        var admin = await PairAsync();
        var first = await PairPublisherAsync(build1);
        var second = await PairPublisherAsync(build2);
        await CallAsync(admin, HttpMethod.Put, "/api/v1/data-sources/by-hand", ServerRole.Admin, Put(Plain("by-hand"), null));
        await CallAsAsync(build2, second, HttpMethod.Put, "/api/v1/data-sources/theirs", ServerRole.Publisher, Put(Plain("theirs"), null));
        var byHand = File.ReadAllText(ConnectionFile("by-hand"));
        var theirs = File.ReadAllText(PublishedFile("theirs"));

        foreach (var name in new[] { "by-hand", "theirs" })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await CallAsAsync(build1, first, HttpMethod.Get, $"/api/v1/data-sources/{name}", ServerRole.Publisher)).StatusCode);
            // a write over a source made by hand is a 409 that says how to take it over (adopt: true); over another client's, a 403
            Assert.Equal(name == "by-hand" ? HttpStatusCode.Conflict : HttpStatusCode.Forbidden, (await CallAsAsync(build1, first, HttpMethod.Put, $"/api/v1/data-sources/{name}", ServerRole.Publisher, Put(Plain(name), "0000"))).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await CallAsAsync(build1, first, HttpMethod.Delete, $"/api/v1/data-sources/{name}", ServerRole.Publisher)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await CallAsAsync(build1, first, HttpMethod.Post, $"/api/v1/data-sources/{name}/test", ServerRole.Publisher)).StatusCode);
        }
        Assert.Equal(byHand, File.ReadAllText(ConnectionFile("by-hand")));
        Assert.Equal(theirs, File.ReadAllText(PublishedFile("theirs")));

        // allow_writes is not part of a definition, even in a source the client makes; and a file cannot claim another owner
        var policy = await CallAsAsync(build1, first, HttpMethod.Put, "/api/v1/data-sources/mine", ServerRole.Publisher, Put(Conn.Yaml("mine", EngineNames.DuckDb, "Data Source=:memory:", gateway: ["allow_writes: true"]), null));
        Assert.Equal(HttpStatusCode.Forbidden, policy.StatusCode);
        Assert.Contains("extensions.gateway", await policy.Content.ReadAsStringAsync());
        var claim = await CallAsAsync(build1, first, HttpMethod.Put, "/api/v1/data-sources/mine", ServerRole.Publisher, Put(Plain("mine") + "managed_by: build-2\n", null));
        Assert.Equal(HttpStatusCode.Forbidden, claim.StatusCode);
        Assert.False(File.Exists(ConnectionFile("mine")));
        Assert.False(File.Exists(PublishedFile("mine")));

        // a token asking for more than the pairing allows (a viewer on a Publisher pairing) is not accepted at all, and nothing else of the API is the client's
        Assert.Equal(HttpStatusCode.Unauthorized, (await CallAsAsync(build1, first, HttpMethod.Get, "/api/v1/data-sources", ServerRole.Viewer)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await CallAsAsync(build1, first, HttpMethod.Get, "/api/v1/config", ServerRole.Publisher)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await CallAsAsync(build1, first, HttpMethod.Get, "/api/v1/identities", ServerRole.Publisher)).StatusCode);
    }

    [Fact]
    public async Task The_audit_names_the_person_and_the_client_that_acted_for_them_and_an_administrator_is_not_limited_by_owner()
    {
        await StartAsync();
        var admin = await PairAsync();
        var publisher = await PairPublisherAsync(build1);
        await CallAsAsync(build1, publisher, HttpMethod.Put, "/api/v1/data-sources/semantic", ServerRole.Publisher, Put(Plain("semantic"), null));
        await CallAsAsync(build1, publisher, HttpMethod.Delete, "/api/v1/data-sources/by-hand", ServerRole.Publisher);   // refused: there is none by that name

        var audit = ConfigTestSupport.AuditEntries(dataDirectory);
        Assert.Contains(audit, a => (string)a["target"]! == "semantic" && (string)a["outcome"]! == "created" && (string)a["userId"]! == "ada" && (string)a["consoleId"]! == "build-1");

        // an administrator changes a client's source without owning it
        var read = JsonNode.Parse(await (await CallAsync(admin, HttpMethod.Get, "/api/v1/data-sources/semantic", ServerRole.Admin)).Content.ReadAsStringAsync())!;
        var changed = await CallAsync(admin, HttpMethod.Put, "/api/v1/data-sources/semantic", ServerRole.Admin, Put((string)read["text"]! + "\n# reviewed\n", (string)read["version"]!));
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
    }

    private string ConnectionFile(string name) => Path.Combine(ConfigDirectory, "connections", name + ".yaml");

    /// <summary>The file this instance serves for a data source a client published to the group, which keeps it in its state.</summary>
    private string PublishedFile(string name) => Path.Combine(DbDataGateway.Server.Serving.PublishedDataSources.FolderIn(dataDirectory), name + ".yaml");

    private static string AdoptBody(string client) => JsonSerializer(new { client });

    [Fact]
    public async Task An_administrator_adopts_a_hand_made_data_source_for_a_client_which_then_manages_it_and_the_audit_names_the_person()
    {
        await StartAsync();
        var admin = await PairAsync();
        var publisher = await PairPublisherAsync(build1);
        await CallAsync(admin, HttpMethod.Put, "/api/v1/data-sources/by-hand", ServerRole.Admin, Put(Plain("by-hand"), null));
        Assert.DoesNotContain("managed_by", File.ReadAllText(ConnectionFile("by-hand")));
        Assert.Equal(HttpStatusCode.Forbidden, (await CallAsAsync(build1, publisher, HttpMethod.Get, "/api/v1/data-sources/by-hand", ServerRole.Publisher)).StatusCode);   // before: not the client's

        var adopted = await CallAsync(admin, HttpMethod.Post, "/api/v1/data-sources/by-hand/adopt", ServerRole.Admin, AdoptBody("build-1"));
        Assert.Equal(HttpStatusCode.OK, adopted.StatusCode);
        var answer = JsonNode.Parse(await adopted.Content.ReadAsStringAsync())!;
        Assert.True((bool)answer["adopted"]!);
        Assert.Equal("build-1", (string)answer["managed_by"]!);
        Assert.Contains("managed_by: build-1", File.ReadAllText(ConnectionFile("by-hand")));

        // after: the client reads, changes and removes it, like one it made
        var read = JsonNode.Parse(await (await CallAsAsync(build1, publisher, HttpMethod.Get, "/api/v1/data-sources/by-hand", ServerRole.Publisher)).Content.ReadAsStringAsync())!;
        var changed = await CallAsAsync(build1, publisher, HttpMethod.Put, "/api/v1/data-sources/by-hand", ServerRole.Publisher, Put((string)read["text"]! + "# changed by the client\n", (string)read["version"]!));
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        var again = await CallAsync(admin, HttpMethod.Post, "/api/v1/data-sources/by-hand/adopt", ServerRole.Admin, AdoptBody("build-1"));
        Assert.False((bool)JsonNode.Parse(await again.Content.ReadAsStringAsync())!["adopted"]!);   // adopting what is already the client's changes nothing

        var audit = ConfigTestSupport.AuditEntries(dataDirectory);
        Assert.Contains(audit, a => (string)a["command"]! == "data-source adopt" && (string)a["target"]! == "by-hand" && (string)a["outcome"]! == "adopted by build-1" && (string)a["userId"]! == "ada");
    }

    [Fact]
    public async Task A_server_client_cannot_adopt_whatever_its_ceiling_and_nothing_is_written()
    {
        await StartAsync();
        var admin = await PairAsync();
        var publisher = await PairPublisherAsync(build1);
        await CallAsync(admin, HttpMethod.Put, "/api/v1/data-sources/by-hand", ServerRole.Admin, Put(Plain("by-hand"), null));
        var before = File.ReadAllText(ConnectionFile("by-hand"));

        var refused = await CallAsAsync(build1, publisher, HttpMethod.Post, "/api/v1/data-sources/by-hand/adopt", ServerRole.Publisher, AdoptBody("build-1"));
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Contains("person's act", await refused.Content.ReadAsStringAsync());
        Assert.Equal(before, File.ReadAllText(ConnectionFile("by-hand")));

        // a server client with the admin role in its own ceiling is a server client still
        var strong = await PairingClient.PairAsync(ManagementUrl, Files.Codes().Create(ServerRoles.Close(ServerRole.Admin)).Code, build2, ClientKind.Server, build2.Id);
        var alsoRefused = await CallAsAsync(build2, strong, HttpMethod.Post, "/api/v1/data-sources/by-hand/adopt", ServerRole.Admin, AdoptBody("build-2"));
        Assert.Equal(HttpStatusCode.Forbidden, alsoRefused.StatusCode);
        Assert.Equal(before, File.ReadAllText(ConnectionFile("by-hand")));

        // a person with less than the admin role is refused too
        var lesser = await CallAsync(admin, HttpMethod.Post, "/api/v1/data-sources/by-hand/adopt", ServerRole.Viewer, AdoptBody("build-1"));
        Assert.True(lesser.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized, lesser.StatusCode.ToString());
        Assert.Equal(before, File.ReadAllText(ConnectionFile("by-hand")));

        var audit = ConfigTestSupport.AuditEntries(dataDirectory);
        Assert.Contains(audit, a => (string)a["command"]! == "data-source adopt" && (string)a["outcome"]! == "refused" && (string)a["consoleId"]! == "build-1" && (string)a["userId"]! == "ada");
    }

    [Fact]
    public async Task An_administrator_can_hand_a_data_source_of_one_client_to_another_and_cannot_adopt_for_a_client_that_is_not_paired_as_a_server()
    {
        await StartAsync();
        var admin = await PairAsync();
        var first = await PairPublisherAsync(build1);
        var second = await PairPublisherAsync(build2);
        await CallAsAsync(build2, second, HttpMethod.Put, "/api/v1/data-sources/theirs", ServerRole.Publisher, Put(Plain("theirs"), null));
        Assert.Contains("managed_by: build-2", File.ReadAllText(PublishedFile("theirs")));

        var handed = await CallAsync(admin, HttpMethod.Post, "/api/v1/data-sources/theirs/adopt", ServerRole.Admin, AdoptBody("build-1"));
        Assert.Equal(HttpStatusCode.OK, handed.StatusCode);
        Assert.Equal("build-2", (string)JsonNode.Parse(await handed.Content.ReadAsStringAsync())!["previous_owner"]!);
        var text = File.ReadAllText(PublishedFile("theirs"));
        Assert.Contains("managed_by: build-1", text);
        Assert.DoesNotContain("build-2", text);                                         // the owner line is replaced, not doubled
        Assert.Equal(HttpStatusCode.OK, (await CallAsAsync(build1, first, HttpMethod.Get, "/api/v1/data-sources/theirs", ServerRole.Publisher)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await CallAsAsync(build2, second, HttpMethod.Get, "/api/v1/data-sources/theirs", ServerRole.Publisher)).StatusCode);

        // the console is a person's client, not one that publishes; nobody by that id; no such source; no body
        Assert.Equal(HttpStatusCode.NotFound, (await CallAsync(admin, HttpMethod.Post, "/api/v1/data-sources/theirs/adopt", ServerRole.Admin, AdoptBody(console.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await CallAsync(admin, HttpMethod.Post, "/api/v1/data-sources/theirs/adopt", ServerRole.Admin, AdoptBody("nobody"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await CallAsync(admin, HttpMethod.Post, "/api/v1/data-sources/none/adopt", ServerRole.Admin, AdoptBody("build-1"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await CallAsync(admin, HttpMethod.Post, "/api/v1/data-sources/theirs/adopt", ServerRole.Admin, "{}")).StatusCode);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await CallAsync(admin, HttpMethod.Get, "/api/v1/data-sources/theirs/adopt", ServerRole.Admin)).StatusCode);
    }

    [Fact]
    public async Task A_data_source_with_a_serving_policy_is_handed_over_only_when_the_administrator_says_adopt_and_the_refusal_says_what_the_next_publish_does()
    {
        await StartAsync();
        var admin = await PairAsync();
        await PairPublisherAsync(build1);
        File.WriteAllText(ConnectionFile("limited"), Conn.Yaml("limited", EngineNames.DuckDb, "Data Source=:memory:", gateway: ["allow_writes: true"]));   // set in the file, as an administrator does
        var before = File.ReadAllText(ConnectionFile("limited"));

        var refused = await CallAsync(admin, HttpMethod.Post, "/api/v1/data-sources/limited/adopt", ServerRole.Admin, AdoptBody("build-1"));
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Contains("extensions.gateway", await refused.Content.ReadAsStringAsync());
        Assert.Equal(before, File.ReadAllText(ConnectionFile("limited")));
    }

    private static string SecretBody(string value) => JsonSerializer(new { value });

    [Fact]
    public async Task A_publishing_client_stores_its_secrets_under_its_own_name_and_they_are_never_read_back_or_seen_by_another_client()
    {
        const string password = "SENTINEL-warehouse-pw-5d1e";
        await StartAsync();
        var first = await PairPublisherAsync(build1);
        var second = await PairPublisherAsync(build2);

        var stored = await CallAsAsync(build1, first, HttpMethod.Put, "/api/v1/secrets/warehouse", ServerRole.Publisher, SecretBody(password));
        Assert.Equal(HttpStatusCode.OK, stored.StatusCode);
        var answer = await stored.Content.ReadAsStringAsync();
        Assert.Equal("secret:dbdatakit:gateway:managed-build-1:warehouse", (string)JsonNode.Parse(answer)!["reference"]!);
        Assert.DoesNotContain(password, answer);

        string Names(string body) => string.Join(",", JsonNode.Parse(body)!["secrets"]!.AsArray().Select(n => (string)n!));
        Assert.Equal("warehouse", Names(await (await CallAsAsync(build1, first, HttpMethod.Get, "/api/v1/secrets", ServerRole.Publisher)).Content.ReadAsStringAsync()));
        Assert.Equal("", Names(await (await CallAsAsync(build2, second, HttpMethod.Get, "/api/v1/secrets", ServerRole.Publisher)).Content.ReadAsStringAsync()));

        // the same name from another client is another secret, and removing it does not touch the first's
        await CallAsAsync(build2, second, HttpMethod.Put, "/api/v1/secrets/warehouse", ServerRole.Publisher, SecretBody("another"));
        Assert.Equal(HttpStatusCode.OK, (await CallAsAsync(build2, second, HttpMethod.Delete, "/api/v1/secrets/warehouse", ServerRole.Publisher)).StatusCode);
        Assert.Equal("warehouse", Names(await (await CallAsAsync(build1, first, HttpMethod.Get, "/api/v1/secrets", ServerRole.Publisher)).Content.ReadAsStringAsync()));

        Assert.Equal(HttpStatusCode.BadRequest, (await CallAsAsync(build1, first, HttpMethod.Put, "/api/v1/secrets/..%2Fx", ServerRole.Publisher, SecretBody("x"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await CallAsAsync(build1, first, HttpMethod.Put, "/api/v1/secrets/empty", ServerRole.Publisher, "{}")).StatusCode);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await CallAsAsync(build1, first, HttpMethod.Get, "/api/v1/secrets/warehouse", ServerRole.Publisher)).StatusCode);

        // the value is in the encrypted store and nowhere that is written in clear
        var audit = string.Join("\n", ConfigTestSupport.AuditEntries(dataDirectory).Select(e => e.ToJsonString()));
        Assert.Contains("secret write", audit);
        Assert.DoesNotContain(password, audit);
        foreach (var file in Directory.EnumerateFiles(dataDirectory, "*", SearchOption.AllDirectories).Where(f => !f.Contains(Path.DirectorySeparatorChar + "secrets" + Path.DirectorySeparatorChar)))
            Assert.DoesNotContain(password, ReadShared(file));
    }

    [Fact]
    public async Task The_secrets_overview_says_which_reference_of_a_data_source_no_secret_answers_and_which_secret_nothing_names_and_never_gives_a_value()
    {
        // UI06
        const string value = "SENTINEL-overview-pw-7c3a";
        await StartAsync();
        var admin = await PairAsync(ServerRole.Admin | ServerRole.Author | ServerRole.Approver);
        var stored = JsonNode.Parse(await (await CallAsync(admin, HttpMethod.Put, "/api/v1/secrets/erp-login", ServerRole.Admin, SecretBody(value))).Content.ReadAsStringAsync())!;
        var reference = (string)stored["reference"]!;
        await CallAsync(admin, HttpMethod.Put, "/api/v1/secrets/spare", ServerRole.Admin, SecretBody("another"));
        var ghost = "secret:dbdatakit:gateway:managed-nobody:ghost";
        var slot = reference["secret:".Length..];
        Assert.Equal(HttpStatusCode.OK, (await CallAsync(admin, HttpMethod.Put, "/api/v1/bindings/prod/data-source/ledger", ServerRole.Admin, SlotBody(slot, slot))).StatusCode);   // plan 30 PB02
        Assert.Equal(HttpStatusCode.OK, (await CallAsync(admin, HttpMethod.Put, "/api/v1/data-sources/ledger", ServerRole.Admin, Put(Conn.Yaml("ledger", EngineNames.DuckDb, "Data Source=:memory:", $"auth: {{ mode: sql, user: u, password_secret: '{reference}' }}"), null))).StatusCode);
        // a reference no secret answers can only be in a file made by hand on disk: the Gateway binds no secret it does not hold, so no write through it names one
        File.WriteAllText(ConnectionFile("crm"), Conn.Yaml("crm", EngineNames.DuckDb, "Data Source=:memory:", $"auth: {{ mode: sql, user: u, password_secret: '{ghost}' }}"));

        var response = await CallAsync(admin, HttpMethod.Get, "/api/v1/secrets/overview", ServerRole.Admin);
        var text = await response.Content.ReadAsStringAsync();
        var overview = JsonNode.Parse(text)!;

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal([ghost], overview["missing"]!.AsArray().Select(n => (string)n!));
        var unused = overview["unused"]!.AsArray().Select(n => ((string)n!).Split(':').Last()).ToList();
        Assert.Contains("spare", unused);
        Assert.DoesNotContain("erp-login", unused);   // a data source names it
        var used = overview["secrets"]!.AsArray().Single(x => (string)x!["reference"]! == reference)!;
        Assert.Equal(["ledger"], used["used_by"]!.AsArray().Select(n => (string)n!));
        Assert.True(used.AsObject().ContainsKey("updated"));   // the group's store, kept in its state, has no date to give, so it is null
        Assert.DoesNotContain(value, text);

        foreach (var held in new[] { ServerRole.Viewer, ServerRole.Operator, ServerRole.Author, ServerRole.Approver })
            Assert.Equal(HttpStatusCode.Forbidden, (await CallAsync(admin, HttpMethod.Get, "/api/v1/secrets/overview", ServerRoles.Close(held))).StatusCode);
    }

    [Fact]
    public async Task An_administrators_secrets_screen_lists_names_with_the_reference_to_write_sets_replaces_and_removes_and_no_value_is_ever_returned_or_audited_and_no_other_role_may()
    {
        // plan 33 UE16: the console's own secrets (under the console's client id): the names and the reference a data source's file says, a value written once
        const string first = "SENTINEL-erp-pw-91ac";
        const string second = "SENTINEL-erp-pw-2b7f";
        await StartAsync();
        var admin = await PairAsync(ServerRole.Admin | ServerRole.Author | ServerRole.Approver);
        string Names(string body) => string.Join(",", JsonNode.Parse(body)!["secrets"]!.AsArray().Select(n => (string)n!));

        // no role below administrator reads, writes or removes (an author, an operator or an approver has none of the publisher's standing either), and nothing is stored or audited for them
        foreach (var held in new[] { ServerRole.Viewer, ServerRole.Operator, ServerRole.Author, ServerRole.Approver })
        {
            var roles = ServerRoles.Close(held);   // a token holds the roles its holder's closure gives
            Assert.Equal(HttpStatusCode.Forbidden, (await CallAsync(admin, HttpMethod.Get, "/api/v1/secrets", roles)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await CallAsync(admin, HttpMethod.Put, "/api/v1/secrets/erp", roles, SecretBody(first))).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await CallAsync(admin, HttpMethod.Delete, "/api/v1/secrets/erp", roles)).StatusCode);
        }
        var none = await CallAsync(admin, HttpMethod.Get, "/api/v1/secrets", ServerRole.Admin);
        Assert.Equal("", Names(await none.Content.ReadAsStringAsync()));
        Assert.DoesNotContain(ConfigTestSupport.AuditEntries(dataDirectory), e => e.ToJsonString().Contains("secret ", StringComparison.Ordinal));

        // set: the answer says it stored a new one and gives the reference to write in a data source's file
        var stored = await CallAsync(admin, HttpMethod.Put, "/api/v1/secrets/erp-login", ServerRole.Admin, SecretBody(first));
        Assert.Equal(HttpStatusCode.OK, stored.StatusCode);
        var answer = await stored.Content.ReadAsStringAsync();
        Assert.False((bool)JsonNode.Parse(answer)!["replaced"]!);
        var reference = (string)JsonNode.Parse(answer)!["reference"]!;
        Assert.StartsWith("secret:dbdatakit:gateway:managed-", reference);
        Assert.EndsWith(":erp-login", reference);
        Assert.DoesNotContain(first, answer);

        // the list: names and references, never a value; replacing says so and keeps the reference
        var listed = await (await CallAsync(admin, HttpMethod.Get, "/api/v1/secrets", ServerRole.Admin)).Content.ReadAsStringAsync();
        Assert.Equal("erp-login", Names(listed));
        Assert.Equal(reference, (string)JsonNode.Parse(listed)!["items"]![0]!["reference"]!);
        Assert.DoesNotContain(first, listed);
        var replaced = await (await CallAsync(admin, HttpMethod.Put, "/api/v1/secrets/erp-login", ServerRole.Admin, SecretBody(second))).Content.ReadAsStringAsync();
        Assert.True((bool)JsonNode.Parse(replaced)!["replaced"]!);
        Assert.Equal(reference, (string)JsonNode.Parse(replaced)!["reference"]!);
        Assert.DoesNotContain(second, replaced);
        Assert.Equal("erp-login", Names(await (await CallAsync(admin, HttpMethod.Get, "/api/v1/secrets", ServerRole.Admin)).Content.ReadAsStringAsync()));

        // a bad name and an empty value are refused in words, and a read of one secret is not a call
        var badName = await CallAsync(admin, HttpMethod.Put, "/api/v1/secrets/9lives", ServerRole.Admin, SecretBody("x"));
        Assert.Equal(HttpStatusCode.BadRequest, badName.StatusCode);
        Assert.Contains("A secret name is a letter", await badName.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.BadRequest, (await CallAsync(admin, HttpMethod.Put, "/api/v1/secrets/empty", ServerRole.Admin, SecretBody(""))).StatusCode);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await CallAsync(admin, HttpMethod.Get, "/api/v1/secrets/erp-login", ServerRole.Admin)).StatusCode);

        // remove
        Assert.Equal(HttpStatusCode.OK, (await CallAsync(admin, HttpMethod.Delete, "/api/v1/secrets/erp-login", ServerRole.Admin)).StatusCode);
        Assert.Equal("", Names(await (await CallAsync(admin, HttpMethod.Get, "/api/v1/secrets", ServerRole.Admin)).Content.ReadAsStringAsync()));

        // the audit says who stored, replaced and removed which name, and carries no value; no file written in clear has one either
        var audit = ConfigTestSupport.AuditEntries(dataDirectory).Select(e => e.ToJsonString()).ToList();
        Assert.Contains(audit, e => e.Contains("secret write", StringComparison.Ordinal) && e.Contains("erp-login", StringComparison.Ordinal) && e.Contains("\"stored\"", StringComparison.Ordinal));
        Assert.Contains(audit, e => e.Contains("secret write", StringComparison.Ordinal) && e.Contains("\"replaced\"", StringComparison.Ordinal));
        Assert.Contains(audit, e => e.Contains("secret delete", StringComparison.Ordinal) && e.Contains("erp-login", StringComparison.Ordinal));
        Assert.DoesNotContain(first, string.Join("\n", audit));
        Assert.DoesNotContain(second, string.Join("\n", audit));
        foreach (var file in Directory.EnumerateFiles(dataDirectory, "*", SearchOption.AllDirectories).Where(f => !f.Contains(Path.DirectorySeparatorChar + "secrets" + Path.DirectorySeparatorChar)))
        {
            Assert.DoesNotContain(first, ReadShared(file));
            Assert.DoesNotContain(second, ReadShared(file));
        }
    }

    /// <summary>Reads a file the server may still have open (the SQLite state database on Windows refuses a plain read).</summary>
    private static string ReadShared(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    [Fact]
    public async Task A_data_source_a_publisher_makes_can_use_the_secret_it_stored_without_a_restart()
    {
        await StartAsync();
        var publisher = await PairPublisherAsync(build1);
        var reference = (string)JsonNode.Parse(await (await CallAsAsync(build1, publisher, HttpMethod.Put, "/api/v1/secrets/connection", ServerRole.Publisher, SecretBody("Data Source=:memory:"))).Content.ReadAsStringAsync())!["reference"]!;

        var text = $"schema: connection/1\nname: viaSecret\nengine: duckdb\nconnection_string_secret: '{reference}'\n";
        var slot = reference["secret:".Length..];
        Assert.Equal(HttpStatusCode.OK, (await CallAsAsync(build1, publisher, HttpMethod.Put, "/api/v1/bindings/prod/data-source/viaSecret", ServerRole.Publisher, SlotBody(slot, slot))).StatusCode);   // plan 30 PB02: its own secret
        var created = await CallAsAsync(build1, publisher, HttpMethod.Put, "/api/v1/data-sources/viaSecret", ServerRole.Publisher, Put(text, null));
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);

        var catalog = app.Services.GetRequiredService<DataSourceCatalog>();
        await using var result = await catalog.Resolve(Anyone, "viaSecret").Executor.ExecuteQueryAsync(new QueryRequest("SELECT 42 AS answer"), CancellationToken.None);
        Assert.Single(result.Schema.FieldsList);
    }
}
