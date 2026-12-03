namespace DbDataKit.SampleData.Tests;

/// <summary>A target made to match its seeds by key (<see cref="SeedTarget"/>), on DuckDB, SQL Server and PostgreSQL.</summary>
public sealed class SeedTargetTests
{
    private static readonly TableShape[] Model = [SeedsTests.Country, SeedsTests.Unit];

    private const string CountryColumns = "code, name, population, joined";

    private static TempProject Project(string countryCsv, string unitRows = "  - [kg, kilogram]\n  - [m, metre]\n") => new TempProject()
        .Put("seeds/files/country.csv", "code,name,population,joined\n" + countryCsv)
        .Put("seeds/ref/country.sql", "SELECT code, name, population, joined FROM read_csv('seeds/files/country.csv')")
        .Put("seeds/ref/unit.yaml", "columns: [code, label]\nrows:\n" + unitRows);

    private static async Task<IReadOnlyList<SeedChanges>> Apply(TargetDatabase db, TempProject p, SeedLoadOptions? options = null)
    {
        using var data = Seeds.Run(Seeds.Load(p.Root), Model);
        await using var gate = db.Gate();
        return await SeedTarget.ApplyAsync(gate, db.Dialect, data, options ?? SeedLoadOptions.Default);
    }

    private static string Count(SeedChanges c) => $"{c.Table}: {c.Rows} rows, +{c.Inserted} ~{c.Updated} -{c.Deleted}";

    [Theory]
    [MemberData(nameof(TargetDatabase.Engines), MemberType = typeof(TargetDatabase))]
    public async Task A_load_inserts_updates_and_deletes_by_key_and_a_plan_changes_nothing(string engine)
    {
        await using var db = await TargetDatabase.OpenAsync(engine);
        await db.CreateTablesAsync();
        await db.ExecAsync("INSERT INTO ref.country (code, name, population, joined) VALUES ('US', 'United States', 331, '2000-01-01'), ('CA', 'Canada', 38, '2001-07-01'), ('XX', 'Gone', 1, NULL)");
        var before = await db.RowsAsync("ref.country", CountryColumns);

        using var p = Project("US,United States,335,2000-01-01\nCA,Canada,38,2001-07-01\nMX,Mexico,128,2002-03-15\n");
        using (var data = Seeds.Run(Seeds.Load(p.Root), Model))
        {
            await using var gate = db.Gate();
            var plan = await SeedTarget.PlanAsync(gate, db.Dialect, data);
            Assert.Equal(["ref.country: 3 rows, +1 ~1 -1", "ref.unit: 2 rows, +2 ~0 -0"], plan.Select(Count).Order());
        }
        Assert.Equal(before, await db.RowsAsync("ref.country", CountryColumns));
        Assert.Empty(await db.RowsAsync("ref.unit", "code, label"));

        var applied = await Apply(db, p);
        Assert.Equal(["ref.country: 3 rows, +1 ~1 -1", "ref.unit: 2 rows, +2 ~0 -0"], applied.Select(Count).Order());
        Assert.Equal(["CA|Canada|38|2001-07-01", "MX|Mexico|128|2002-03-15", "US|United States|335|2000-01-01"], await db.RowsAsync("ref.country", CountryColumns));
        Assert.Equal(["kg|kilogram", "m|metre"], await db.RowsAsync("ref.unit", "code, label"));
        Assert.Contains(db.Log.Entries, e => e.StepId == "key_reconcile_delete:delete");

        // the same seeds again change nothing
        Assert.Equal(["ref.country: 3 rows, +0 ~0 -0", "ref.unit: 2 rows, +0 ~0 -0"], (await Apply(db, p)).Select(Count).Order());
        Assert.Equal(["CA|Canada|38|2001-07-01", "MX|Mexico|128|2002-03-15", "US|United States|335|2000-01-01"], await db.RowsAsync("ref.country", CountryColumns));
    }

    [Theory]
    [MemberData(nameof(TargetDatabase.Engines), MemberType = typeof(TargetDatabase))]
    public async Task A_change_of_case_or_to_null_is_an_update_and_an_empty_seed_empties_its_table(string engine)
    {
        await using var db = await TargetDatabase.OpenAsync(engine);
        await db.CreateTablesAsync();
        using var p = Project("US,United States,335,2000-01-01\nCA,Canada,38,2001-07-01\n");
        await Apply(db, p);

        using var q = Project("US,UNITED STATES,335,2000-01-01\nCA,Canada,,2001-07-01\n");
        q.Put("seeds/ref/unit.yaml", "columns: [code, label]\nrows: []\n");
        // emptying a table is past its delete guard, so the seed is confirmed
        var changes = await Apply(db, q, new SeedLoadOptions(Confirmed: new HashSet<string> { "ref.unit" }));
        Assert.Equal(["ref.country: 2 rows, +0 ~2 -0", "ref.unit: 0 rows, +0 ~0 -2"], changes.Select(Count).Order());
        Assert.Equal(["CA|Canada|NULL|2001-07-01", "US|UNITED STATES|335|2000-01-01"], await db.RowsAsync("ref.country", CountryColumns));
        Assert.Empty(await db.RowsAsync("ref.unit", "code, label"));
    }

    [Theory]
    [MemberData(nameof(TargetDatabase.Engines), MemberType = typeof(TargetDatabase))]
    public async Task A_trailing_space_gained_or_lost_is_an_update_and_an_unchanged_seed_is_none(string engine)
    {
        await using var db = await TargetDatabase.OpenAsync(engine);
        await db.CreateTablesAsync();
        using var p = Project("US,United States,335,2000-01-01\nCA,Canada,38,2001-07-01\n");
        await Apply(db, p);

        // SQL Server's = ignores trailing spaces; the load counts them as PostgreSQL and DuckDB do
        using var spaced = Project("US,United States,335,2000-01-01\nCA,\"Canada \",38,2001-07-01\n");
        Assert.Equal(["ref.country: 2 rows, +0 ~1 -0", "ref.unit: 2 rows, +0 ~0 -0"], (await Apply(db, spaced)).Select(Count).Order());
        Assert.Equal(["CA|Canada |38|2001-07-01", "US|United States|335|2000-01-01"], await db.RowsAsync("ref.country", CountryColumns));
        Assert.Equal(["ref.country: 2 rows, +0 ~0 -0", "ref.unit: 2 rows, +0 ~0 -0"], (await Apply(db, spaced)).Select(Count).Order());

        Assert.Equal(["ref.country: 2 rows, +0 ~1 -0", "ref.unit: 2 rows, +0 ~0 -0"], (await Apply(db, p)).Select(Count).Order());
        Assert.Equal(["CA|Canada|38|2001-07-01", "US|United States|335|2000-01-01"], await db.RowsAsync("ref.country", CountryColumns));
    }

    [Theory]
    [MemberData(nameof(TargetDatabase.Engines), MemberType = typeof(TargetDatabase))]
    public async Task A_target_with_varchar_text_on_sql_server_counts_an_unchanged_seed_as_none(string engine)
    {
        await using var db = await TargetDatabase.OpenAsync(engine);
        // varchar on every engine: on SQL Server the staged text is nvarchar, whose bytes are twice as many
        await db.ExecAsync("CREATE SCHEMA ref");
        await db.ExecAsync("CREATE TABLE ref.country (code varchar(100) NOT NULL PRIMARY KEY, name varchar(100), population BIGINT, joined DATE)");
        await db.ExecAsync("CREATE TABLE ref.unit (code varchar(100) NOT NULL PRIMARY KEY, label varchar(100))");
        using var p = Project("US,United States,335,2000-01-01\nCA,Canada,38,2001-07-01\n");
        Assert.Equal(["ref.country: 2 rows, +2 ~0 -0", "ref.unit: 2 rows, +2 ~0 -0"], (await Apply(db, p)).Select(Count).Order());
        Assert.Equal(["ref.country: 2 rows, +0 ~0 -0", "ref.unit: 2 rows, +0 ~0 -0"], (await Apply(db, p)).Select(Count).Order());

        using var spaced = Project("US,United States,335,2000-01-01\nCA,\"Canada \",38,2001-07-01\n");
        Assert.Equal(["ref.country: 2 rows, +0 ~1 -0", "ref.unit: 2 rows, +0 ~0 -0"], (await Apply(db, spaced)).Select(Count).Order());
    }

    [Theory]
    [MemberData(nameof(TargetDatabase.Engines), MemberType = typeof(TargetDatabase))]
    public async Task A_target_whose_text_columns_name_another_collation_than_the_database_s_loads_and_matches_by_key(string engine)
    {
        await using var db = await TargetDatabase.OpenAsync(engine);
        // on SQL Server the stage is made in tempdb with its default collation; a key compared across two collations is a conflict unless the stage takes the target's
        var collate = engine == TargetDatabase.SqlServer ? " COLLATE Latin1_General_100_CI_AS" : "";
        var unicode = engine == TargetDatabase.SqlServer ? "nvarchar" : "varchar";
        await db.ExecAsync("CREATE SCHEMA ref");
        await db.ExecAsync($"CREATE TABLE ref.country (code varchar(100){collate} NOT NULL PRIMARY KEY, name {unicode}(100){collate}, population BIGINT, joined DATE)");
        await db.ExecAsync($"CREATE TABLE ref.unit (code varchar(100){collate} NOT NULL PRIMARY KEY, label varchar(100){collate})");
        using var p = Project("US,United States,335,2000-01-01\nCA,Canada,38,2001-07-01\n");
        Assert.Equal(["ref.country: 2 rows, +2 ~0 -0", "ref.unit: 2 rows, +2 ~0 -0"], (await Apply(db, p)).Select(Count).Order());

        using var q = Project("US,United States,336,2000-01-01\nMX,Mexico,128,2002-03-15\n");
        Assert.Equal(["ref.country: 2 rows, +1 ~1 -1", "ref.unit: 2 rows, +0 ~0 -0"], (await Apply(db, q)).Select(Count).Order());
        Assert.Equal(["MX|Mexico|128|2002-03-15", "US|United States|336|2000-01-01"], await db.RowsAsync("ref.country", CountryColumns));
    }

    [Theory]
    [MemberData(nameof(TargetDatabase.Engines), MemberType = typeof(TargetDatabase))]
    public async Task With_a_version_column_an_inserted_row_starts_at_one_and_only_a_changed_row_s_version_goes_up(string engine)
    {
        await using var db = await TargetDatabase.OpenAsync(engine);
        await db.ExecAsync("CREATE SCHEMA ref");
        await db.ExecAsync("CREATE TABLE ref.country (code varchar(100) NOT NULL PRIMARY KEY, name varchar(100), population BIGINT, joined DATE, row_version BIGINT NOT NULL)");
        await db.ExecAsync("CREATE TABLE ref.unit (code varchar(100) NOT NULL PRIMARY KEY, label varchar(100), row_version BIGINT NOT NULL)");
        var options = new SeedLoadOptions(VersionColumn: "row_version");
        async Task<IReadOnlyList<SeedChanges>> Load(TempProject p)
        {
            using var data = Seeds.Run(Seeds.Load(p.Root), Model);
            await using var gate = db.Gate();
            return await SeedTarget.ApplyAsync(gate, db.Dialect, data, options);
        }

        using var p = Project("US,United States,335,2000-01-01\nCA,Canada,38,2001-07-01\n");
        await Load(p);
        Assert.Equal(["CA|1", "US|1"], await db.RowsAsync("ref.country", "code, row_version"));

        using var q = Project("US,United States,336,2000-01-01\nCA,Canada,38,2001-07-01\nMX,Mexico,128,2002-03-15\n");
        Assert.Equal(["ref.country: 3 rows, +1 ~1 -0", "ref.unit: 2 rows, +0 ~0 -0"], (await Load(q)).Select(Count).Order());
        Assert.Equal(["CA|1", "MX|1", "US|2"], await db.RowsAsync("ref.country", "code, row_version"));
        Assert.Equal(["kg|1", "m|1"], await db.RowsAsync("ref.unit", "code, row_version"));
    }

    [Theory]
    [MemberData(nameof(TargetDatabase.Engines), MemberType = typeof(TargetDatabase))]
    public async Task A_seed_whose_table_the_target_lacks_is_refused_and_nothing_changes(string engine)
    {
        await using var db = await TargetDatabase.OpenAsync(engine);
        await db.CreateTablesAsync(unit: false);
        await db.ExecAsync("INSERT INTO ref.country (code, name, population, joined) VALUES ('XX', 'Gone', 1, NULL)");
        using var p = Project("US,United States,335,2000-01-01\n");
        // the seed replaces the table's one row, past its delete guard, so it is confirmed: the refusal tested is the target's
        var ex = await Assert.ThrowsAsync<SampleDataException>(() => Apply(db, p, new SeedLoadOptions(Confirmed: new HashSet<string> { "ref.country" })));
        Assert.Equal("seeds/ref/unit.yaml: the target has no table `ref.unit`; the model's tables are created before their seeds are loaded. Nothing was changed.", ex.Message);
        Assert.Equal(["XX|Gone|1|NULL"], await db.RowsAsync("ref.country", CountryColumns));
    }

    [Theory]
    [MemberData(nameof(TargetDatabase.Engines), MemberType = typeof(TargetDatabase))]
    public async Task A_load_the_target_refuses_names_the_seed_and_changes_nothing(string engine)
    {
        await using var db = await TargetDatabase.OpenAsync(engine);
        // the target's own rule, which the model does not know: a name is never longer than 8 characters
        await db.ExecAsync("CREATE SCHEMA ref");
        await db.ExecAsync($"CREATE TABLE ref.country (code {db.Text} NOT NULL PRIMARY KEY, name {db.Text} CHECK ({(engine == TargetDatabase.SqlServer ? "LEN" : "LENGTH")}(name) <= 8), population BIGINT, joined DATE)");
        await db.ExecAsync($"CREATE TABLE ref.unit (code {db.Text} NOT NULL PRIMARY KEY, label {db.Text})");
        await db.ExecAsync("INSERT INTO ref.country (code, name, population, joined) VALUES ('XX', 'Gone', 1, NULL)");
        using var p = Project("US,United States,335,2000-01-01\n");
        // the seed replaces the table's one row, past its delete guard, so it is confirmed: the refusal tested is the target's
        var ex = await Assert.ThrowsAsync<SampleDataException>(() => Apply(db, p, new SeedLoadOptions(Confirmed: new HashSet<string> { "ref.country" })));
        Assert.StartsWith("seeds/ref/country.sql: `ref.country` could not be loaded into the target: ", ex.Message);
        Assert.EndsWith("Nothing was changed.", ex.Message);
        Assert.NotNull(ex.InnerException);
        Assert.Equal(["XX|Gone|1|NULL"], await db.RowsAsync("ref.country", CountryColumns));
        Assert.Empty(await db.RowsAsync("ref.unit", "code, label"));
    }

    [Theory]
    [MemberData(nameof(TargetDatabase.Engines), MemberType = typeof(TargetDatabase))]
    public async Task A_seed_emptied_to_its_header_is_refused_by_its_delete_guard_then_loaded_once_confirmed(string engine)
    {
        await using var db = await TargetDatabase.OpenAsync(engine);
        await db.CreateTablesAsync();
        using var p = Project("US,United States,335,2000-01-01\nCA,Canada,38,2001-07-01\n");
        await Apply(db, p);

        using var q = Project("US,United States,335,2000-01-01\nCA,Canada,38,2001-07-01\n");
        q.Put("seeds/ref/unit.yaml", "columns: [code, label]\nrows: []\n");
        using (var data = Seeds.Run(Seeds.Load(q.Root), Model))
        {
            await using var gate = db.Gate();
            var plan = await SeedTarget.PlanAsync(gate, db.Dialect, data, SeedLoadOptions.Default);
            Assert.True(plan.Single(c => c.Table == "ref.unit").GuardRefuses);
            Assert.False(plan.Single(c => c.Table == "ref.country").GuardRefuses);
        }
        var refused = await Assert.ThrowsAsync<SeedDeleteGuardException>(() => Apply(db, q));
        Assert.Equal("ref.unit", refused.Table);
        Assert.Equal((2, 2), (refused.TargetRows, refused.Deleted));
        Assert.Contains("would delete 2 of its 2 row(s)", refused.Message);
        Assert.Equal(["kg|kilogram", "m|metre"], await db.RowsAsync("ref.unit", "code, label"));

        await Apply(db, q, new SeedLoadOptions(Confirmed: new HashSet<string> { "ref.unit" }));
        Assert.Empty(await db.RowsAsync("ref.unit", "code, label"));
    }

    [Theory]
    [MemberData(nameof(TargetDatabase.Engines), MemberType = typeof(TargetDatabase))]
    public async Task A_seed_with_guard_mode_none_loads_with_no_confirmation(string engine)
    {
        await using var db = await TargetDatabase.OpenAsync(engine);
        await db.CreateTablesAsync();
        using var p = Project("US,United States,335,2000-01-01\n");
        await Apply(db, p);

        using var q = Project("US,United States,335,2000-01-01\n");
        q.Put("seeds/ref/unit.yaml", "columns: [code, label]\nrows: []\n");
        q.Put("seeds/delete-guards.yaml", "ref.unit: {mode: none}\n");
        await Apply(db, q, new SeedLoadOptions(Guards: SeedGuards.Load(q.Root)));
        Assert.Empty(await db.RowsAsync("ref.unit", "code, label"));
    }
}
