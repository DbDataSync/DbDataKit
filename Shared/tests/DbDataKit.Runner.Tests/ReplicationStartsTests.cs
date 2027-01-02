using DbDataKit.Build.Models;

namespace DbDataKit.Runner.Tests;

/// <summary>What a Build package may start on its Runner: a pass of the mappings its models read, as its published record says, with the two inputs of such a pass and nothing else.</summary>
public sealed class ReplicationStartsTests
{
    private static readonly RecordedReplications Recorded = new(
    [
        new("erp-sync/erp/orders", "erp-sync", "erp-sync", "erp", "orders", ["warehouse"], "staging", "orders", [], []),
        new("erp-sync/erp/customers", "erp-sync", "erp-sync", "erp", "customers", ["warehouse"], "staging", "customers", [], []),
    ]);

    [Fact]
    public void A_pass_of_mappings_a_model_reads_is_allowed_with_the_inputs_the_helper_gives()
    {
        var inputs = ReplicationStarts.Inputs(["orders", "customers"]);

        Assert.Equal(new Dictionary<string, string> { ["run_all"] = "true", ["mappings"] = "[\"orders\",\"customers\"]" }, inputs);
        Assert.Null(ReplicationStarts.Refusal(Recorded, "erp-sync", "erp", inputs));
        Assert.Null(ReplicationStarts.Refusal(Recorded, "erp-sync", "erp", ReplicationStarts.Inputs(["orders"])));
    }

    [Fact]
    public void Every_other_start_is_refused_in_words_that_name_what_is_wrong()
    {
        var orders = ReplicationStarts.Inputs(["orders"]);

        Assert.Contains("record no replication mapping its models read (rendered/replications.json)", ReplicationStarts.Refusal(null, "erp-sync", "erp", orders), StringComparison.Ordinal);
        Assert.Equal("none of its models reads a mapping of the replication 'crm' of the package 'erp-sync' (rendered/replications.json)", ReplicationStarts.Refusal(Recorded, "erp-sync", "crm", orders));
        Assert.Equal("none of its models reads a mapping of the replication 'erp' of the package 'other' (rendered/replications.json)", ReplicationStarts.Refusal(Recorded, "other", "erp", orders));
        Assert.Equal("none of its models reads the mapping 'invoices' of the replication 'erp'; they read 'customers', 'orders'",
            ReplicationStarts.Refusal(Recorded, "erp-sync", "erp", ReplicationStarts.Inputs(["orders", "invoices"])));
        Assert.Equal("a start names the mappings it runs (the input 'mappings'): its models read 'customers', 'orders'",
            ReplicationStarts.Refusal(Recorded, "erp-sync", "erp", new Dictionary<string, string> { ["run_all"] = "true" }));
        Assert.Equal("a start of a replication's mappings gives only the inputs 'run_all' and 'mappings', not 'requests'",
            ReplicationStarts.Refusal(Recorded, "erp-sync", "erp", new Dictionary<string, string>(orders) { ["requests"] = "[{\"kind\":\"bulk_load\"}]" }));
        Assert.Equal("the input 'mappings' is the text of a JSON array of mapping names, not 'orders'",
            ReplicationStarts.Refusal(Recorded, "erp-sync", "erp", new Dictionary<string, string> { ["mappings"] = "orders" }));
        Assert.Equal("the input 'mappings' is the text of a JSON array of mapping names, not '[]'",
            ReplicationStarts.Refusal(Recorded, "erp-sync", "erp", new Dictionary<string, string> { ["mappings"] = "[]" }));
    }

    [Fact]
    public void A_record_that_does_not_read_refuses_with_its_problem()
    {
        var broken = new RecordedReplications([], "rendered/replications.json does not read (bad); publish the project again from the Workspace.");

        Assert.Equal(broken.Problem, ReplicationStarts.Refusal(broken, "erp-sync", "erp", ReplicationStarts.Inputs(["orders"])));
    }
}
