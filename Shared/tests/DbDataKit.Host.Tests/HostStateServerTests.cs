using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataKit.Host.Tests;

/// <summary>The logins the host names and makes on the state database, and the statements it prints for an external server.</summary>
public sealed class HostStateServerTests
{
    [Fact]
    public void The_verifier_is_PostgreSQL_s_SCRAM_SHA_256_form_of_the_password()
    {
        // RFC 7677's example: the password "pencil" with its salt and 4096 iterations
        Assert.Equal("SCRAM-SHA-256$4096:W22ZaJ0SNY7soEsUEjb6gQ==$WG5d8oPm3OtcPnkdi4Uo7BkeZkBFzpcXkuLmtbsT4qY=:wfPLwcE6nTWhTAmQ7tl2KeoiWGPlZqQxSrmfPwDl2dU=",
            HostStateServer.ScramVerifier("pencil", Convert.FromBase64String("W22ZaJ0SNY7soEsUEjb6gQ==")));
    }

    [Fact]
    public void Each_service_s_login_is_the_one_it_names_in_a_host_s_container()
    {
        Assert.Equal("dbdatakit_console", HostStateServer.LoginOf("console"));
        Assert.Equal("dbdatakit_gateway_main", HostStateServer.LoginOf("gateway"));
        Assert.Equal("dbdatakit_runner_main", HostStateServer.LoginOf("runner"));
        Assert.Equal("dbdatakit_workspace_main", HostStateServer.LoginOf("workspace"));
    }

    [Fact]
    public void A_new_password_needs_no_quoting_in_a_connection_and_is_never_the_same()
    {
        var first = HostStateServer.NewPassword();
        Assert.Matches("^[A-Za-z0-9_-]{43}$", first);
        Assert.NotEqual(first, HostStateServer.NewPassword());
    }

    [Fact]
    public void The_statements_for_an_external_server_make_the_login_and_let_it_make_its_schemas_and_hold_no_password()
    {
        var postgres = HostStateServer.Grants(new HostStateDatabase(EngineNames.Postgres, "Host=db.example.com;Database=suite"), "runner");
        Assert.Equal(["CREATE ROLE dbdatakit_runner_main LOGIN;", "\\password dbdatakit_runner_main", "GRANT CREATE ON DATABASE suite TO dbdatakit_runner_main;"], postgres.Skip(1));
        Assert.StartsWith("-- the runner's login dbdatakit_runner_main", postgres[0]);

        var mssql = HostStateServer.Grants(new HostStateDatabase(EngineNames.SqlServer, "Server=db;Initial Catalog=suite;TrustServerCertificate=true"), "console");
        Assert.Contains("CREATE LOGIN [dbdatakit_console] WITH PASSWORD = N'<the console''s password>';", mssql);
        Assert.Contains("USE [suite];", mssql);
        Assert.Contains("GRANT CREATE SCHEMA, CREATE TABLE TO [dbdatakit_console];", mssql);
    }
}
