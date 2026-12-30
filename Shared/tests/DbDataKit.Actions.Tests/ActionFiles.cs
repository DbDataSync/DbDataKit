namespace DbDataKit.Actions.Tests;

/// <summary>The files the tests share: the expense claims model and the actions of the worked examples.</summary>
internal static class ActionFiles
{
    public const string ExpensesModel = """
        schemaVersion: 2
        name: expenses
        storage: {connection: mdm}
        approval: {changes: none}
        entities:
          claim:
            key: [claim_id]
            attributes:
              claim_id: {type: INTEGER, required: true}
              owner:    {type: VARCHAR(100), required: true}
              team:     {type: VARCHAR(50), required: true}
              status:   {type: VARCHAR(20), required: true, allowed: [Draft, Submitted, Approved, Rejected]}
              amount:   {type: "DECIMAL(10,2)", required: true}
              comment:  {type: VARCHAR(500)}
        """;

    /// <summary>A requester moves their own claim from Draft to Submitted.</summary>
    public const string SubmitClaim = """
        action: 1
        name: submit-claim
        title: Submit a claim
        description: Moves your own expense claim from Draft to Submitted.
        parameters:
          - name: claim_id
            type: number
            required: true
            description: The claim to submit.
        declarative:
          model: expenses
          entity: claim
          where: owner = caller.id
          state: status
          from_state: Draft
          to_state: Submitted
        """;

    /// <summary>An approver sets the status and a comment on a claim of their own team.</summary>
    public const string DecideClaim = """
        action: 1
        name: decide-claim
        description: Approves or rejects a submitted claim of your team, with a comment.
        parameters:
          - {name: claim_id, type: number, required: true}
          - {name: status, type: dropdown, options: [Approved, Rejected], required: true}
          - {name: comment, type: text}
        declarative:
          model: expenses
          entity: claim
          key: [claim_id]
          where: team = caller.team
          fields: [status, comment]
        """;

    public const string LookupOrder = """
        action: 1
        name: lookup-order
        description: Gives the status of one order.
        parameters:
          - {name: order_id, type: number, required: true}
        output:
          - {name: status, type: text}
        code:
          language: sql
          effect: target-read-only
          connection: orders
        """;
}
