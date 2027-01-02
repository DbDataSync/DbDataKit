namespace DbDataKit.Runner;

/// <summary>The <c>code</c> a Runner puts in the body of a refusal that its caller acts on; the words of the refusal are for the person only.</summary>
public static class RunnerRefusalCodes
{
    /// <summary>A staged version is not activated yet because not every instance of the group has prepared it: asking again later can succeed.</summary>
    public const string NotReadyEverywhere = "not_ready_everywhere";

    /// <summary>A move of a version into a channel is held because it removes or retypes a column another definition reads (the answer's <c>findings</c>): the same move again with <c>confirm_compatibility</c> goes ahead.</summary>
    public const string Compatibility = "compatibility";
}
