namespace DbDataKit.DataModel;

/// <summary>The package a model is published to a Runner as. The Runner and the Gateway both name the served model by it in lineage.</summary>
public static class ModelPackage
{
    /// <summary>The package name of a model: <c>model-&lt;name&gt;</c>, with what a package name does not take made a dash.</summary>
    public static string NameOf(string model)
    {
        var name = "model-" + new string([.. model.ToLowerInvariant().Select(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' ? c : '-')]);
        return name.Length > 64 ? name[..64] : name;
    }
}
