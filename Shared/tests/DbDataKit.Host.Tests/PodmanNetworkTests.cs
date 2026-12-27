using System.Text.Json.Nodes;

namespace DbDataKit.Host.Tests;

/// <summary>
/// The networks of the gateway network as the host asks Podman's own API for them, and the fixed addresses of their members: Podman's netavark has
/// none of the Docker bridge options, so a service's own network is internal, without a DNS server and with a route to everything through its first
/// member, the sidecar. The whole network on rootful Podman is tested in <see cref="GatewayNetworkDockerTests"/>.
/// </summary>
public sealed class PodmanNetworkTests
{
    [Theory]
    [InlineData("10.89.3.0/24", 0, "10.89.3.1")]
    [InlineData("10.89.3.0/24", 1, "10.89.3.2")]
    [InlineData("10.89.255.0/24", 0, "10.89.255.1")]
    [InlineData("172.30.0.0/16", 300, "172.30.1.45")]
    public void A_member_takes_the_address_after_the_ranges_own_by_its_place(string subnet, int index, string address) =>
        Assert.Equal(address, DockerServiceContainers.MemberAddress(subnet, index));

    [Fact]
    public void A_services_own_network_is_internal_has_no_DNS_server_and_routes_everything_through_the_sidecar()
    {
        var spec = new ContainerNetworkSpec("dbdatakit-egress-runner", ContainerNetworkKind.Egress, "dbdatakit") { Members = [GatewayNetwork.Service, "runner"] };

        // made first without a range, so Podman picks a free one; then again on that range with its route
        var first = DockerServiceContainers.PodmanNetworkBody(spec, subnet: null);
        Assert.True(first["internal"]!.GetValue<bool>());
        Assert.False(first["dns_enabled"]!.GetValue<bool>());
        Assert.Null(first["routes"]);
        Assert.Equal("egress,runner", first["labels"]!["dbdatakit.members"]!.GetValue<string>());

        var body = DockerServiceContainers.PodmanNetworkBody(spec, "10.89.3.0/24");
        Assert.Equal("10.89.3.0/24", body["subnets"]![0]!["subnet"]!.GetValue<string>());
        // no gateway address: the machine holds no address on the network, and the sidecar takes the first one
        Assert.Null(body["subnets"]![0]!["gateway"]);
        Assert.Equal("""[{"destination":"0.0.0.0/0","gateway":"10.89.3.1"}]""", body["routes"]!.ToJsonString());
    }

    [Fact]
    public void The_outside_network_routes_out_and_answers_names()
    {
        var body = DockerServiceContainers.PodmanNetworkBody(new ContainerNetworkSpec("dbdatakit-egress", ContainerNetworkKind.Outside, "dbdatakit"), subnet: null);
        Assert.False(body["internal"]!.GetValue<bool>());
        Assert.True(body["dns_enabled"]!.GetValue<bool>());
        Assert.Null(body["labels"]!["dbdatakit.members"]);
    }

    [Fact]
    public void A_containers_fixed_address_goes_into_its_endpoint_on_that_network()
    {
        var body = new JsonObject
        {
            ["HostConfig"] = new JsonObject(),
            ["NetworkingConfig"] = new JsonObject { ["EndpointsConfig"] = new JsonObject { ["n1"] = new JsonObject { ["Aliases"] = new JsonArray("runner") } } },
        };
        DockerServiceContainers.Place(body, "n1", "10.89.3.2");
        DockerServiceContainers.Place(body, "n2", "10.89.4.3");
        Assert.Equal("10.89.3.2", body["NetworkingConfig"]!["EndpointsConfig"]!["n1"]!["IPAMConfig"]!["IPv4Address"]!.GetValue<string>());
        Assert.Equal("runner", body["NetworkingConfig"]!["EndpointsConfig"]!["n1"]!["Aliases"]![0]!.GetValue<string>());
        Assert.Equal("10.89.4.3", body["NetworkingConfig"]!["EndpointsConfig"]!["n2"]!["IPAMConfig"]!["IPv4Address"]!.GetValue<string>());
    }
}
