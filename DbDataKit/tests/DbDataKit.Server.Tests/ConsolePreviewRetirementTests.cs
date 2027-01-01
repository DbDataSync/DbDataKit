using DbDataKit.Server;

namespace DbDataKit.Server.Tests;

/// <summary>Which relayed calls end a draft, so the console retires the previews deployed from it.</summary>
public sealed class ConsolePreviewRetirementTests
{
    [Theory]
    [InlineData("POST", "/api/v1/workspaces/sales/drafts/ada-fix/merge", "sales", "ada-fix")]
    [InlineData("DELETE", "api/v1/workspaces/sales/drafts/ada-fix", "sales", "ada-fix")]
    [InlineData("POST", "api/v1/workspaces/my%20ws/drafts/ada-fix/merge", "my ws", "ada-fix")]
    public void A_merge_or_an_abandon_of_a_draft_ends_it(string method, string path, string workspace, string draft) =>
        Assert.Equal((workspace, draft), ConsolePreviewRetirement.DraftEndedBy(method, path));

    [Theory]
    [InlineData("GET", "api/v1/workspaces/sales/drafts/ada-fix/merge")]
    [InlineData("POST", "api/v1/workspaces/sales/drafts/ada-fix/commit")]
    [InlineData("DELETE", "api/v1/workspaces/sales/drafts/ada-fix/files/a.txt")]
    [InlineData("POST", "api/v1/projects/sales/workspaces/ada-fix/merge")]
    public void Any_other_call_ends_no_draft(string method, string path) =>
        Assert.Null(ConsolePreviewRetirement.DraftEndedBy(method, path));
}
