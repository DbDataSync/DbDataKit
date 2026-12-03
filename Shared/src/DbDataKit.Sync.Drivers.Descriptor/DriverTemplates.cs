namespace DbDataKit.Sync.Drivers.Descriptor;

/// <summary>The minimal starter shape of a <c>driver.yaml</c> installed with no template: an empty <c>typeMap</c> maps every native type to
/// <c>Unmappable</c>, which provisioning reports rather than guesses at, so an incomplete descriptor fails loud, not silently. A filled-in starting
/// point for a common engine is <see cref="KnownDrivers"/>.</summary>
public static class DriverTemplates
{
    public static string Minimal(string id, string displayName, string libraryId) =>
        Fill("""
            id: __ID__
            displayName: __DISPLAY_NAME__
            library: __LIBRARY_ID__
            dialect:
              quoteIdentifier: doubleQuote      # backtick | doubleQuote | bracket
              parameterPrefix: "@"              # "@" -> @p , ":" -> :p , "?" -> positional
              rowLimit: offsetFetch             # limitOffset | offsetFetch
              # catalog: query                  # uncomment (+ a metadataQueries block) if
                                                 # information_schema doesn't fit this engine
              supportsChangeDatabase: true
              defaultDatabase: ""

            # Empty until filled in — every native type is Unmappable, which provisioning reports
            # rather than guesses at. See a --from <id> install for a filled-in example.
            typeMap: {}

            capabilities:
              readers: [Watermark]
              staging: [StagingTable]
              writers: [DeleteInsert]
            """, id, displayName, libraryId);

    private static string Fill(string template, string id, string displayName, string libraryId) =>
        template
            .Replace("__ID__", id)
            .Replace("__DISPLAY_NAME__", displayName)
            .Replace("__LIBRARY_ID__", libraryId);
}
