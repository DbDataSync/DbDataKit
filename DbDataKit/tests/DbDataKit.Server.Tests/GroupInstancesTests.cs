using System.Net;
using DbDataKit.Web.Trust;

namespace DbDataKit.Server.Tests;

/// <summary>
/// The instances of a group the console keeps: each instance's address in <c>instances.yaml</c>, the first one's first, and a call to the group that goes to
/// the instance that answered last and on to the next while one cannot be connected to (<see cref="GroupAddressHandler"/>).
/// </summary>
public sealed class GroupInstancesTests : IDisposable
{
    private readonly string directory = Directory.CreateTempSubdirectory("ddk-group-instances-").FullName;

    public void Dispose() => TestFolders.Delete(directory);

    private static readonly Uri First = new("https://gw-a.example.com:7822/");
    private static readonly Uri Second = new("https://gw-b.example.com:7822/");
    private static readonly Uri Third = new("https://gw-c.example.com:7822/");

    private static JoinedServer Joined(Uri address) =>
        new("gw-sales", "sales", "gateway", address, "", [], ServerRole.Admin, "sales", "token", "ada", DateTimeOffset.UtcNow) { TrustDomain = DbDataKit.Trust.LocalSuiteIssuer.TestDomain };

    private InstanceRegistry Registry() => new(Path.Combine(directory, "instances.yaml"));

    [Fact]
    public void A_further_instance_adds_its_address_the_first_joining_again_keeps_the_others_and_only_a_further_one_is_forgotten_alone()
    {
        var registry = Registry();
        registry.Add(Joined(First));
        Assert.Equal([First], Assert.Single(registry.All()).Addresses);

        registry.AddAddress("gw-sales", new Uri("https://gw-b.example.com:7822/api/v1"));
        registry.AddAddress("gw-sales", Second);   // listed once
        registry.AddAddress("gw-sales", Third);
        var read = Assert.Single(Registry().All());
        Assert.Equal(First, read.Url);
        Assert.Equal([First, Second, Third], read.Addresses);
        Assert.Contains("addresses: [", File.ReadAllText(registry.Path));

        // the first instance joins again from its own address: its entry is written again, and the other instances stay
        registry.Add(Joined(First));
        Assert.Equal([First, Second, Third], Assert.Single(registry.All()).Addresses);

        Assert.False(registry.RemoveAddress("gw-sales", First));
        Assert.True(registry.RemoveAddress("gw-sales", Second));
        Assert.False(registry.RemoveAddress("gw-sales", Second));
        Assert.Equal([First, Third], Assert.Single(registry.All()).Addresses);
        Assert.Null(registry.AddAddress("gw-other", Second));
    }

    /// <summary>A server that refuses connections at some addresses and answers at the others, counting where each request went.</summary>
    private sealed class Instances(params string[] down) : HttpMessageHandler
    {
        public List<string> Asked { get; } = [];

        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var at = request.RequestUri!.GetLeftPart(UriPartial.Authority);
            Asked.Add(at + request.RequestUri.PathAndQuery);
            if (down.Contains(at)) throw new HttpRequestException(HttpRequestError.ConnectionError, $"No connection could be made to {at}.");
            return Task.FromResult(new HttpResponseMessage(Status) { Content = new StringContent(at), RequestMessage = request });
        }
    }

    private static string Authority(Uri address) => RegisteredInstance.Authority(address);

    [Fact]
    public async Task A_call_to_the_group_goes_to_an_instance_that_answers_and_then_to_it_first()
    {
        var registry = Registry();
        registry.Add(Joined(First));
        registry.AddAddress("gw-sales", Second);
        registry.AddAddress("gw-sales", Third);
        var group = Assert.Single(registry.All());
        var live = new GroupAddresses();
        var server = new Instances(Authority(First), Authority(Second));
        using var http = new HttpClient(new GroupAddressHandler(server, () => Assert.Single(registry.All()), live));

        // the first two refuse: the request goes on to the third, path and query kept, and the group is called there from now on
        using (var answer = await http.PostAsync(new Uri(group.Url, "/api/v1/cache/invalidate?x=1"), new StringContent("{}"), TestContext.Current.CancellationToken))
            Assert.Equal(Authority(Third), await answer.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal([Authority(First) + "/api/v1/cache/invalidate?x=1", Authority(Second) + "/api/v1/cache/invalidate?x=1", Authority(Third) + "/api/v1/cache/invalidate?x=1"], server.Asked);
        Assert.Equal(Third, live.Of(group));
        server.Asked.Clear();
        (await http.GetAsync(new Uri(group.Url, "/version"), TestContext.Current.CancellationToken)).Dispose();
        Assert.Equal([Authority(Third) + "/version"], server.Asked);

        // an instance that answered with an error received the request: the call ends there
        server.Asked.Clear();
        server.Status = HttpStatusCode.InternalServerError;
        using (var failed = await http.GetAsync(new Uri(group.Url, "/version"), TestContext.Current.CancellationToken))
            Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
        Assert.Single(server.Asked);
    }

    [Fact]
    public async Task A_call_to_one_instance_goes_to_it_only_and_a_group_none_of_whose_instances_answers_names_each()
    {
        var registry = Registry();
        registry.Add(Joined(First));
        registry.AddAddress("gw-sales", Second);
        var group = Assert.Single(registry.All());
        var server = new Instances(Authority(First), Authority(Second));
        using var http = new HttpClient(new GroupAddressHandler(server, () => Assert.Single(registry.All()), new GroupAddresses()));

        // the second instance, asked at its own address: no other is tried
        await Assert.ThrowsAsync<HttpRequestException>(() => http.GetAsync(new Uri(Second, "/api/v1/group/key"), TestContext.Current.CancellationToken));
        Assert.Equal([Authority(Second) + "/api/v1/group/key"], server.Asked);

        // the group's registered address, asked as one instance
        server.Asked.Clear();
        using var only = new HttpRequestMessage(HttpMethod.Get, new Uri(group.Url, "/version"));
        only.Options.Set(GroupAddressHandler.ThisAddressOnly, true);
        await Assert.ThrowsAsync<HttpRequestException>(() => http.SendAsync(only, TestContext.Current.CancellationToken));
        Assert.Equal([Authority(First) + "/version"], server.Asked);

        // the group: every instance is tried, and the failure names them all and carries each one's
        server.Asked.Clear();
        var none = await Assert.ThrowsAsync<HttpRequestException>(() => http.GetAsync(new Uri(group.Url, "/version"), TestContext.Current.CancellationToken));
        Assert.Equal(HttpRequestError.ConnectionError, none.HttpRequestError);
        Assert.Contains($"No instance of sales could be reached at {Authority(First)}, {Authority(Second)}", none.Message);
        Assert.Equal(2, Assert.IsType<AggregateException>(none.InnerException).InnerExceptions.Count);
        Assert.Equal(2, server.Asked.Count);
    }
}
