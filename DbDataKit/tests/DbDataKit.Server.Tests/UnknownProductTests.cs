using DbDataKit.Server;
using DbDataKit.Web.Trust;

namespace DbDataKit.Server.Tests;

/// <summary>The console manages the Gateway, the Runner and the Workspace: an announcement from a server of any other product is refused as one it does not manage.</summary>
public sealed class UnknownProductTests : IDisposable
{
    private readonly string directory = Directory.CreateTempSubdirectory("ddk-unknown-product").FullName;

    public void Dispose()
    {
        try { Directory.Delete(directory, true); } catch (IOException) { }
    }

    private static Announcement Announced(string product) => new(product, "abc-123", "old", 8470, null, "https://old.example:8470", "ABCDE-FGHIJ", DateTimeOffset.UtcNow.AddMinutes(5));

    [Theory]
    [InlineData("dbdatabuild")]
    [InlineData("dbdatasync")]
    [InlineData("dbdatastore")]
    [InlineData("something-else")]
    public void An_announcement_of_a_product_the_console_does_not_manage_is_refused_as_unknown(string product)
    {
        var pending = new PendingInstances(Path.Combine(directory, "pending.json"));
        Assert.Equal("the product is not one this console manages", pending.Announce(Announced(product), null));
        Assert.Empty(pending.All());
    }

    [Fact]
    public void The_four_services_but_the_console_are_the_products_announced() =>
        Assert.Equal([ServerProducts.Gateway, ServerProducts.Runner, ServerProducts.Workspace], ServerProducts.Announced);
}
