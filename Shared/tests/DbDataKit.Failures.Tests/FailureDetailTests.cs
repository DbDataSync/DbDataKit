using DbDataKit.Secrets;

namespace DbDataKit.Failures.Tests;

public class FailureDetailTests
{
    [Fact]
    public void Every_exception_of_an_aggregate_is_kept_in_order_with_its_own_inner_exception()
    {
        var failure = new AggregateException(new InvalidOperationException("first", new IOException("first's cause")), new TimeoutException("second"));
        var detail = FailureDetail.From(failure, "a step", new Redactor());
        Assert.Equal([typeof(AggregateException).FullName, typeof(InvalidOperationException).FullName, typeof(IOException).FullName, typeof(TimeoutException).FullName],
            detail.Exceptions.Select(e => e.Type).ToArray());
        Assert.Equal(FailureDetail.ServiceFailedWords, detail.Words);
        Assert.Null(detail.EngineMessage);
    }

    [Fact]
    public void A_long_chain_keeps_its_first_exceptions_and_says_how_many_were_left_out()
    {
        Exception chain = new IOException("innermost");
        for (var i = 0; i < FailureDetail.MaxExceptions + 4; i++) chain = new InvalidOperationException($"level {i}", chain);
        var detail = FailureDetail.From(chain, "a step", new Redactor());
        Assert.Equal(FailureDetail.MaxExceptions + 1, detail.Exceptions.Count);
        Assert.Equal("5 more inner exceptions are not kept.", detail.Exceptions[^1].Message);
    }

    [Fact]
    public void A_secret_in_any_message_is_redacted_by_the_redactor_given()
    {
        var redactor = new Redactor();
        redactor.Register("hunter2-value");
        var detail = FailureDetail.From(new InvalidOperationException("outer hunter2-value", new IOException("Password=plain;")), "GET /x", redactor);
        Assert.Equal(["outer ***", "Password=***;"], detail.Exceptions.Select(e => e.Message).ToArray());
    }

    [Fact]
    public void The_store_keeps_the_newest_and_finds_them_by_id()
    {
        var store = new FailureDetailStore(capacity: 2);
        var details = Enumerable.Range(0, 3).Select(i => FailureDetail.From(new InvalidOperationException($"failure {i}"), "a step", new Redactor())).ToList();
        foreach (var detail in details) store.Keep(detail);
        Assert.Null(store.Find(details[0].Id));
        Assert.Same(details[2], store.Find(details[2].Id));
        Assert.Equal([details[2].Id, details[1].Id], store.Recent(10).Select(d => d.Id).ToArray());
        Assert.Throws<ArgumentOutOfRangeException>(() => new FailureDetailStore(capacity: 0));
    }
}
