using DbDataKit.State;

namespace DbDataKit.Views.Hosting;

/// <summary>Where the module records who opened or rendered what (the install's audit, plan 29 section 3.4). An entry that cannot be written stops the answer: nothing is given that was not recorded.</summary>
public interface IViewsAudit
{
    void Record(AuditEvent entry);
}

/// <summary>The group's audit in its state database.</summary>
public sealed class StateViewsAudit(AuditLog log) : IViewsAudit
{
    public void Record(AuditEvent entry) => log.Record(entry);
}

/// <summary>The verbs the module records.</summary>
public static class ViewsAuditVerbs
{
    public const string List = "page.list";
    public const string Open = "page.open";
    public const string Render = "page.render";
    public const string Export = "page.export";
    public const string Print = "page.print";
    public const string Preview = "page.preview";

    // an action of a link (plan 32 DBR53): who, through what, the document, version, link and widget, what kind of action and its outcome; never a value
    public const string Action = "page.action";
    public const string ActionForecast = "page.action.forecast";

    // a staged set submitted as one batch (plan 32 DBR53b): the batch id, the number of lines and changes, the model and entities; never a value
    public const string Batch = "page.batch";
    public const string BatchForecast = "page.batch.forecast";

    // a person's own documents (plan 32 DBR12): the target is `<owner>/<name>@<version>`; the text of a document and a parameter's value are never recorded
    public const string MyList = "page.my.list";
    public const string MyOpen = "page.my.open";
    public const string MySave = "page.my.save";
    public const string MyDelete = "page.my.delete";
    public const string MyShare = "page.my.share";
    public const string MyHistory = "page.my.history";
    public const string MyRestore = "page.my.restore";
    public const string MyPromote = "page.my.promote";
    public const string MyRender = "page.my.render";
}
