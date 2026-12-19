using DbDataKit.Cli;
using DbDataKit.Semantic.Cli;

namespace DbDataKit.Semantic.Cli.Tests;

/// <summary>The credential of a semantic verb is asked for: one line of standard input when it is piped, never a variable, and a variable that once held it refuses the verb.</summary>
public sealed class SemanticCredentialTests
{
    private static CliContext Piped(string text, StringWriter? error = null) => new(new StringWriter(), error ?? new StringWriter(), new StringReader(text));

    [Fact]
    public void A_piped_password_is_read_as_given_and_a_piped_token_is_trimmed()
    {
        Assert.Equal(" pass word ", SemanticCredential.Password("alice", Piped(" pass word \nnext line\n")));
        Assert.Equal("ddk_abc", SemanticCredential.Token(Piped("  ddk_abc \n")));
    }

    [Fact]
    public void Nothing_piped_is_refused_saying_how_to_give_it()
    {
        var refused = Assert.Throws<InvalidOperationException>(() => SemanticCredential.Token(Piped("")));
        Assert.Contains("standard input", refused.Message);
        Assert.Contains("the password of alice", Assert.Throws<InvalidOperationException>(() => SemanticCredential.Password("alice", Piped("\n"))).Message);
    }

    [Theory]
    [InlineData("DBDATAKIT_GATEWAY_PASSWORD")]
    [InlineData("DBDATAKIT_GATEWAY_TOKEN")]
    public async Task A_verb_is_refused_while_a_variable_that_once_held_the_credential_is_set_and_nothing_is_sent(string variable)
    {
        var connected = false;
        var noun = SemanticNoun.Create((_, _) => { connected = true; throw new InvalidOperationException("not reached"); }, ["address"], [], "[--address URL]", name => name == variable ? "secret-value" : null);
        var error = new StringWriter();
        var code = await noun.Verbs.Single(v => v.Name == "describe").Run(["sales"], new CliContext(new StringWriter(), error, TextReader.Null));

        Assert.Equal(CliExit.Failure, code);
        Assert.False(connected);
        Assert.Contains(variable, error.ToString());
        Assert.DoesNotContain("secret-value", error.ToString());
        Assert.Null(SemanticCredential.RemovedVariableProblem(_ => null));
    }
}
