namespace DbDataGateway.Tests.Support;

/// <summary>The Gateway's folder of the checkout (the one holding <c>DbDataGateway.slnf</c>), found from the test's output folder.</summary>
public static class ProductFolder
{
    public static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "DbDataGateway.slnf"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException($"No folder above {AppContext.BaseDirectory} holds DbDataGateway.slnf.");
    }
}
