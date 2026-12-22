using DbDataKit.Monitoring;
using Xunit;

namespace DbDataKit.Monitoring.Tests;

public class LinkHealthTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void A_link_that_works_says_nothing_one_failing_for_an_hour_warns_and_one_a_day_from_its_deadline_errs()
    {
        var clock = new TestClock { Now = Now };
        var book = new LinkBook(clock);
        book.Succeeded(LinkNames.Policy, "https://console:7802", Now.AddDays(7), "secret reads stop");
        Assert.Null(book.All().Single().Evaluate(Now));

        clock.Now = Now.AddHours(2);
        book.Failed(LinkNames.Policy, "https://console:7802", LinkFailure.Network, "connection refused");
        clock.Now = Now.AddHours(3);
        book.Failed(LinkNames.Policy, "https://console:7802", LinkFailure.Network, "connection refused");
        var link = book.All().Single();
        Assert.Equal(Now.AddHours(2), link.FailingSince);
        Assert.Equal(Now, link.LastSuccess);
        Assert.Null(link.Evaluate(Now.AddHours(2.5)));
        var warning = link.Evaluate(Now.AddHours(3))!;
        Assert.Equal(Severity.Warning, warning.Severity);
        Assert.Contains("failing for 1 hours (last failure: network, connection refused); last worked at", warning.Message);

        var error = link.Evaluate(Now.AddDays(6.5))!;
        Assert.Equal(Severity.Error, error.Severity);
        Assert.Contains("secret reads stop at", error.Message);
        Assert.Contains("past its deadline", link.Evaluate(Now.AddDays(8))!.Message);

        // a success clears the failure and keeps the deadline unless it brings one
        book.Succeeded(LinkNames.Policy, "https://console:7802");
        Assert.Null(book.All().Single().FailingSince);
        Assert.Equal(Now.AddDays(7), book.All().Single().Deadline);
    }

    [Fact]
    public void A_failure_is_classed_by_what_threw_it()
    {
        Assert.Equal(LinkFailure.Network, LinkBook.Classify(new HttpRequestException("x", new System.Net.Sockets.SocketException(111))));
        Assert.Equal(LinkFailure.Certificate, LinkBook.Classify(new HttpRequestException("x", new System.Security.Authentication.AuthenticationException("bad"))));
        Assert.Equal(LinkFailure.Network, LinkBook.Classify(new TaskCanceledException("timed out")));
        Assert.Equal(LinkFailure.Answer, LinkBook.Classify(new HttpRequestException("500", null, System.Net.HttpStatusCode.InternalServerError)));
    }
}
