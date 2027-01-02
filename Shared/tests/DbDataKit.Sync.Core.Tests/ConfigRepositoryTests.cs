using DbDataKit.Sync.Core.Config;
using DbDataKit.Config.Git;
using DbDataKit.Sync.Core.Secrets;
using LibGit2Sharp;

namespace DbDataKit.Sync.Core.Tests;

public sealed class ConfigRepositoryTests : IDisposable
{
    private readonly string _repoRoot;
    private readonly string _configRoot;
    private readonly ConfigRepository _repository;
    private readonly SecretStore _secrets;
    private static readonly GitAuthor Author = new("Test User", "test@example.com");

    public ConfigRepositoryTests()
    {
        _repoRoot = Directory.CreateTempSubdirectory("dbdatasync-config-tests-").FullName;
        Repository.Init(_repoRoot);
        _configRoot = Path.Combine(_repoRoot, "config");

        // In-memory only: never touch the real OS credential store from a test/CI run.
        _secrets = SecretStore.ForProviders([new InMemorySecretProvider()]);

        _repository = new ConfigRepository(_configRoot, new GitCommitService(_repoRoot), _secrets);
    }

    public void Dispose() => GitTempDirectory.DeleteRecursively(_repoRoot);

    [Fact]
    public void ReadOnly_ReadsADefinition_CreatesNothing_AndACommitSaysItIsReadOnly()
    {
        // plan 28c ED8: the definition view of a published package is read-only and has no git repository
        _repository.SaveConnection(SqlAuthInput("orders-db"), Author);
        var view = Directory.CreateTempSubdirectory("dbdatasync-config-view-").FullName;
        try
        {
            CopyTree(_configRoot, Path.Combine(view, "config"));
            var before = Directory.EnumerateFileSystemEntries(view, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal).ToArray();

            var readOnly = ConfigRepository.ReadOnly(Path.Combine(view, "config"), _secrets);

            Assert.Equal(["orders-db"], readOnly.ListConnections());
            Assert.Empty(readOnly.ListReplications());
            Assert.Equal(before, Directory.EnumerateFileSystemEntries(view, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal).ToArray());
            Assert.False(Directory.Exists(Path.Combine(view, ".git")));

            var ex = Assert.Throws<InvalidOperationException>(() => readOnly.GetReplicationHistory("any"));
            Assert.Contains("read-only", ex.Message);
            Assert.Contains(Path.Combine(view, "config"), ex.Message);
        }
        finally
        {
            GitTempDirectory.DeleteRecursively(view);
        }
    }

    [Fact]
    public void ReadOnly_WithChannelBoundConnections_LoadsTheBoundAddressAndLogin_AndEndpointsOnTheConnectionsDatabaseFollowIt()
    {
        // a channel binds the slot of `orders-db` (database App) to a connection on sql-test whose database is App_test
        _repository.SaveConnection(SqlAuthInput("orders-db"), Author);
        _repository.SaveConnection(SqlAuthInput("crm-db"), Author);
        _repository.SaveReplicationTask(new ReplicationTaskConfig
        {
            Name = "orders",
            Scheduling = new SchedulingConfig { Mode = ScheduleMode.Periodic },
            ChangeProcessing = new ChangeProcessingConfig
            {
                Reader = new ReaderConfig { Kind = "BatchReload" },
                Cache = new CacheConfig { Kind = "StagingTable" },
                Writer = new WriterConfig { Kind = "DeleteInsert" },
            },
            Endpoints = new TaskEndpoints { Source = new EndpointRef { ConnectionName = "crm-db"  }, Target = new EndpointRef { ConnectionName = "orders-db"  } },
        }, Author);
        _repository.SaveTableMapping("orders", new TableMappingConfig
        {
            Name = "lines",
            Sources = [new SourceTableSpec { Schema = "dbo", Table = "Lines" }],
            Targets = [new TableSpec { Schema = "dbo", Table = "Lines" }],
        }, Author);
        var test = _repository.LoadConnection("orders-db").ForRole(CredentialRole.Read);
        (test.Host, test.Port, test.Database, test.UserId, test.CredentialSecretRef) = ("sql-test", 14330, "App_test", "svc_test", SecretRefs.ForConnection("orders-db"));
        var bound = new Dictionary<string, ConnectionConfig> { ["orders-db"] = test };

        var view = ConfigRepository.ReadOnly(_configRoot, _secrets, bound);

        var connection = view.LoadConnection("orders-db");
        Assert.Equal(("sql-test", (int?)14330, "App_test", "svc_test"), (connection.Host, connection.Port, connection.Database, connection.UserId));
        Assert.Equal(SecretRefs.ForConnection("orders-db"), connection.CredentialSecretRef);
        Assert.Null(connection.RunCredentialSecretRef);
        Assert.Equal(DriverIds.MsSql, connection.DriverType);
        Assert.Equal("sql01", view.LoadConnection("crm-db").Host);

        var task = view.LoadReplicationTask("orders");
        var mapping = view.LoadTableMapping("orders", "lines");
        Assert.Equal("App_test", EndpointResolution.ResolveTarget(task, mapping.Targets[0], view.LoadConnection).Database);
        Assert.Equal("App", EndpointResolution.ResolveSource(task, mapping.Sources[0], view.LoadConnection).Database);

        // the files are as they were, and the view hands out copies
        Assert.Equal("sql01", _repository.LoadConnection("orders-db").Host);
        view.LoadConnection("orders-db").Host = "changed";
        Assert.Equal("sql-test", view.LoadConnection("orders-db").Host);
        Assert.Equal("App", _repository.LoadConnection("orders-db").Database);
    }

    [Theory]
    [InlineData("table-mappings/lines.yaml", "sources:", "sources[0].database")]
    [InlineData("task.yaml", "  source:", "endpoints.source.database")]
    public void AFileThatNamesADatabase_IsRefused_NamingTheFileAndTheSetting(string file, string after, string key)
    {
        _repository.SaveReplicationTask(new ReplicationTaskConfig
        {
            Name = "orders",
            Scheduling = new SchedulingConfig { Mode = ScheduleMode.Periodic },
            ChangeProcessing = new ChangeProcessingConfig
            {
                Reader = new ReaderConfig { Kind = "BatchReload" },
                Cache = new CacheConfig { Kind = "StagingTable" },
                Writer = new WriterConfig { Kind = "DeleteInsert" },
            },
            Endpoints = new TaskEndpoints { Source = new EndpointRef { ConnectionName = "crm-db" }, Target = new EndpointRef { ConnectionName = "orders-db" } },
        }, Author);
        _repository.SaveTableMapping("orders", new TableMappingConfig
        {
            Name = "lines",
            Sources = [new SourceTableSpec { Table = "Lines" }],
            Targets = [new TableSpec { Table = "Lines" }],
        }, Author);
        var path = Path.Combine(_configRoot, "replications", "orders", file);
        var lines = File.ReadAllText(path).ReplaceLineEndings("\n").Split('\n').ToList();
        var at = lines.IndexOf(after) + 1;
        Assert.True(at > 0, string.Join('\n', lines));
        var item = lines[at].TrimStart().StartsWith("- ", StringComparison.Ordinal);
        var indent = new string(' ', lines[at].Length - lines[at].TrimStart().Length + (item ? 2 : 0));
        lines.Insert(at + 1, indent + "database: production");
        File.WriteAllText(path, string.Join('\n', lines));

        var ex = Assert.Throws<ConfigValidationException>(() => file == "task.yaml"
            ? (object)_repository.LoadReplicationTask("orders")
            : _repository.LoadTableMapping("orders", "lines"));

        Assert.Contains(file == "task.yaml" ? "Replication 'orders'" : "Table mapping 'lines", ex.Message);
        Assert.Contains($"`{key}` is no longer a setting", ex.Message);
        Assert.Contains("connection of its own", ex.Message);
    }

    private static void CopyTree(string from, string to)
    {
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
    }

    [Fact]
    public void SaveConnection_WritesYamlFileMatchingLayout()
    {
        _repository.SaveConnection(SqlAuthInput("orders-db"), Author);

        var expectedPath = Path.Combine(_configRoot, "connections", "orders-db.yaml");
        Assert.True(File.Exists(expectedPath));
    }

    [Fact]
    public void SaveConnection_NeverWritesPlaintextPasswordToDisk()
    {
        const string password = "sup3r-s3cr3t-P@ssw0rd";
        _repository.SaveConnection(SqlAuthInput("orders-db", password), Author);

        var yaml = File.ReadAllText(Path.Combine(_configRoot, "connections", "orders-db.yaml"));
        Assert.DoesNotContain(password, yaml);
    }

    [Fact]
    public void SaveConnection_CreatesGitCommitContainingNoPlaintextSecret()
    {
        const string password = "sup3r-s3cr3t-P@ssw0rd";
        _repository.SaveConnection(SqlAuthInput("orders-db", password), Author);

        using var repo = new Repository(_repoRoot);
        var head = repo.Head.Tip;
        Assert.NotNull(head);
        Assert.Equal(Author.Name, head.Author.Name);
        Assert.Equal(Author.Email, head.Author.Email);

        var blob = (Blob)head[$"config/connections/orders-db.yaml"].Target;
        Assert.DoesNotContain(password, blob.GetContentText());
    }

    [Fact]
    public void SaveConnection_RoundTripsCredentialThroughSecretStore()
    {
        const string password = "sup3r-s3cr3t-P@ssw0rd";
        var saved = _repository.SaveConnection(SqlAuthInput("orders-db", password), Author);

        Assert.NotNull(saved.CredentialSecretRef);
        var resolved = _secrets.Resolve(saved.CredentialSecretRef!);
        Assert.Equal(password, resolved);
    }

    [Fact]
    public void SaveConnection_IntegratedAuth_HasNoSecretRef()
    {
        var input = new ConnectionInput
        {
            Name = "warehouse-db",
            DriverType = DriverIds.MsSql,
            Host = "warehouse.internal",
            AuthMode = AuthMode.IntegratedAuth,
        };

        var saved = _repository.SaveConnection(input, Author);

        Assert.Null(saved.CredentialSecretRef);
    }

    [Fact]
    public void SaveConnection_SqlAuthWithoutPasswordOrExistingSecret_Throws()
    {
        var input = new ConnectionInput
        {
            Name = "orders-db",
            DriverType = DriverIds.MsSql,
            Host = "sql01",
            AuthMode = AuthMode.SqlAuth,
            UserId = "svc_orders",
        };

        Assert.Throws<ConfigValidationException>(() => _repository.SaveConnection(input, Author));
    }

    /// <summary>
    /// The message an operator sees here has to name the exact secret ref and the
    /// environment variable <see cref="SecretStore"/> would have fallen back to — not just the
    /// connection name — since this is often the first place anybody learns a credential is missing at
    /// all.
    /// </summary>
    [Fact]
    public void SaveConnection_SqlAuthWithoutPasswordOrExistingSecret_MessageNamesRefAndEnvVar()
    {
        var input = new ConnectionInput
        {
            Name = "orders-db",
            DriverType = DriverIds.MsSql,
            Host = "sql01",
            AuthMode = AuthMode.SqlAuth,
            UserId = "svc_orders",
        };

        var secretRef = SecretRefs.ForConnection("orders-db");
        var ex = Assert.Throws<ConfigValidationException>(() => _repository.SaveConnection(input, Author));

        Assert.Contains(secretRef, ex.Message);
        Assert.Contains(_secrets.EnvName(secretRef), ex.Message);
    }

    [Fact]
    public void LoadConnection_ReturnsWhatWasSaved()
    {
        _repository.SaveConnection(SqlAuthInput("orders-db"), Author);

        var loaded = _repository.LoadConnection("orders-db");

        Assert.Equal("orders-db", loaded.Name);
        Assert.Equal(DriverIds.MsSql, loaded.DriverType);
        Assert.Equal("sql01", loaded.Host);
    }

    [Fact]
    public void ListConnections_ReturnsAllSavedNames()
    {
        _repository.SaveConnection(SqlAuthInput("orders-db"), Author);
        _repository.SaveConnection(SqlAuthInput("crm-db"), Author);

        Assert.Equal(["crm-db", "orders-db"], _repository.ListConnections());
    }

    [Fact]
    public void DeleteConnection_RemovesFileAndSecretAndCommits()
    {
        var saved = _repository.SaveConnection(SqlAuthInput("orders-db"), Author);
        var secretRef = saved.CredentialSecretRef!;
        Assert.True(_secrets.TryResolve(secretRef, out _));

        _repository.DeleteConnection("orders-db", Author);

        Assert.False(File.Exists(Path.Combine(_configRoot, "connections", "orders-db.yaml")));
        Assert.False(_secrets.TryResolve(secretRef, out _));

        using var repo = new Repository(_repoRoot);
        Assert.Contains("Delete connection", repo.Head.Tip.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("has spaces")]
    [InlineData("has/slash")]
    public void SaveConnection_RejectsInvalidName(string invalidName)
    {
        var input = SqlAuthInput(invalidName);
        Assert.Throws<ConfigValidationException>(() => _repository.SaveConnection(input, Author));
    }

    /// <summary>A minimal replication for mapping tests to hang off — a mapping resolves its
    /// endpoints against its replication, so one has to exist.</summary>
    private void SaveTask(string name, EndpointRef? source = null, EndpointRef? target = null) =>
        _repository.SaveReplicationTask(new ReplicationTaskConfig
        {
            Name = name,
            Scheduling = new SchedulingConfig { Mode = ScheduleMode.Continuous, FrequencySeconds = 30 },
            ChangeProcessing = new ChangeProcessingConfig
            {
                Reader = new ReaderConfig { Kind = "MsSqlChangeTracking" },
                Cache = new CacheConfig { Kind = "MsSqlStagingTable" },
                Writer = new WriterConfig { Kind = "MsSqlMerge" },
            },
            Endpoints = new TaskEndpoints { Source = source, Target = target },
        }, Author);

    [Fact]
    public void SaveReplicationTask_WritesYamlAndCommits()
    {
        var task = new ReplicationTaskConfig
        {
            Name = "crm-sync",
            Scheduling = new SchedulingConfig { Mode = ScheduleMode.Continuous, FrequencySeconds = 30 },
            ChangeProcessing = new ChangeProcessingConfig
            {
                Reader = new ReaderConfig { Kind = "MsSqlChangeTracking" },
                Cache = new CacheConfig { Kind = "MsSqlStagingTable" },
                Writer = new WriterConfig { Kind = "MsSqlMerge" },
            },
        };

        _repository.SaveReplicationTask(task, Author);

        var path = Path.Combine(_configRoot, "replications", "crm-sync", "task.yaml");
        Assert.True(File.Exists(path));

        var loaded = _repository.LoadReplicationTask("crm-sync");
        Assert.Equal(ScheduleMode.Continuous, loaded.Scheduling.Mode);
        Assert.Equal(30, loaded.Scheduling.FrequencySeconds);
        Assert.Equal("MsSqlChangeTracking", loaded.ChangeProcessing.Reader.Kind);

        using var repo = new Repository(_repoRoot);
        Assert.Contains("crm-sync", repo.Head.Tip.Message);
    }

    [Fact]
    public void SaveTableMapping_WritesYamlUnderReplicationAndCommits()
    {
        // A mapping resolves its endpoints against its replication, so the replication must exist.
        SaveTask("crm-sync");
        var mapping = new TableMappingConfig
        {
            Name = "orders",
            Sources = [new SourceTableSpec { ConnectionName = "orders-db", Table = "Orders" }],
            Targets = [new TableSpec { ConnectionName = "warehouse-db", Table = "Orders" }],
            ColumnMappings = [new ColumnMapping { SourceColumn = "Id", TargetColumn = "OrderId" }],
        };

        _repository.SaveTableMapping("crm-sync", mapping, Author);

        var path = Path.Combine(_configRoot, "replications", "crm-sync", "table-mappings", "orders.yaml");
        Assert.True(File.Exists(path));

        var loaded = _repository.LoadTableMapping("crm-sync", "orders");
        Assert.Single(loaded.Sources);
        Assert.Equal("Orders", loaded.Sources[0].Table);
        Assert.Equal(["orders"], _repository.ListTableMappings("crm-sync"));
    }

    [Fact]
    public void DeleteTableMapping_RemovesFileAndCommits()
    {
        // A mapping resolves its endpoints against its replication, so the replication must exist.
        SaveTask("crm-sync");
        _repository.SaveTableMapping("crm-sync", new TableMappingConfig
        {
            Name = "orders",
            Sources = [new SourceTableSpec { ConnectionName = "orders-db", Table = "Orders" }],
            Targets = [new TableSpec { ConnectionName = "warehouse-db", Table = "Orders" }],
        }, Author);

        _repository.DeleteTableMapping("crm-sync", "orders", Author);

        Assert.Empty(_repository.ListTableMappings("crm-sync"));
        using var repo = new Repository(_repoRoot);
        Assert.Contains("Delete table mapping", repo.Head.Tip.Message);
    }

    [Fact]
    public void GetReplicationHistory_ReturnsCommitsThatTouchedTheReplicationNewestFirst()
    {
        var task = new ReplicationTaskConfig
        {
            Name = "crm-sync",
            Scheduling = new SchedulingConfig { Mode = ScheduleMode.Continuous, FrequencySeconds = 30 },
            ChangeProcessing = new ChangeProcessingConfig
            {
                Reader = new ReaderConfig { Kind = "MsSqlChangeTracking" },
                Cache = new CacheConfig { Kind = "MsSqlStagingTable" },
                Writer = new WriterConfig { Kind = "MsSqlMerge" },
            },
        };
        _repository.SaveReplicationTask(task, Author);
        _repository.SaveTableMapping("crm-sync", new TableMappingConfig
        {
            Name = "orders",
            Sources = [new SourceTableSpec { ConnectionName = "orders-db", Table = "Orders" }],
            Targets = [new TableSpec { ConnectionName = "warehouse-db", Table = "Orders" }],
        }, Author);
        // An unrelated connection save should not show up in this replication's history.
        _repository.SaveConnection(SqlAuthInput("unrelated-conn"), Author);

        var history = _repository.GetReplicationHistory("crm-sync");

        Assert.Equal(2, history.Count);
        Assert.Contains("table mapping", history[0].Message);
        Assert.Contains("replication task", history[1].Message);
        Assert.Equal(Author.Name, history[0].AuthorName);
    }

    [Fact]
    public void DeleteReplicationTask_RemovesTaskAndTableMappingsAndCommits()
    {
        var task = new ReplicationTaskConfig
        {
            Name = "crm-sync",
            Scheduling = new SchedulingConfig { Mode = ScheduleMode.Continuous, FrequencySeconds = 30 },
            ChangeProcessing = new ChangeProcessingConfig
            {
                Reader = new ReaderConfig { Kind = "MsSqlChangeTracking" },
                Cache = new CacheConfig { Kind = "MsSqlStagingTable" },
                Writer = new WriterConfig { Kind = "MsSqlMerge" },
            },
        };
        _repository.SaveReplicationTask(task, Author);
        _repository.SaveTableMapping("crm-sync", new TableMappingConfig
        {
            Name = "orders",
            Sources = [new SourceTableSpec { ConnectionName = "orders-db", Table = "Orders" }],
            Targets = [new TableSpec { ConnectionName = "warehouse-db", Table = "Orders" }],
        }, Author);

        _repository.DeleteReplicationTask("crm-sync", Author);

        Assert.DoesNotContain("crm-sync", _repository.ListReplications());
        Assert.False(Directory.Exists(Path.Combine(_configRoot, "replications", "crm-sync")));
        using var repo = new Repository(_repoRoot);
        Assert.Contains("Delete replication task", repo.Head.Tip.Message);
    }

    private static ConnectionInput SqlAuthInput(string name, string? password = "P@ssw0rd1") =>
        new()
        {
            Name = name,
            DriverType = DriverIds.MsSql,
            Host = "sql01",
            Port = 1433,
            Database = "App",
            AuthMode = AuthMode.SqlAuth,
            UserId = "svc_app",
            Password = password,
        };
}
