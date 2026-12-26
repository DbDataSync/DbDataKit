using System.ComponentModel;
using DbDataKit.Cli;

namespace DbDataKit.Operations.Tests;

public sealed record NoteAddInput(
    [property: Description("The note's title.")] string Title,
    int? Priority = null,
    IReadOnlyList<string>? Tags = null,
    bool Pinned = false);

public sealed record Note(string Id, string Title, int Priority, IReadOnlyList<string> Tags, bool Pinned, string AddedBy);

public sealed record NoteListInput(string? Prefix = null);

public sealed record NoteList(IReadOnlyList<Note> Notes);

public sealed record NoteRemoveInput(string Id);

public sealed record NoteSearchInput(string Channel, string? Prefix = null);

public sealed record Removed(string Id);

/// <summary>A small store of notes and the operations on it: what the adapters are tested with.</summary>
public sealed class Notes
{
    public List<Note> All { get; } = [];

    public Operation<NoteAddInput, Note> Add => new("note", "add", "Adds a note", EffectClass.RepoFilesOnly, (caller, input, _) =>
    {
        var note = new Note($"n{All.Count + 1}", input.Title, input.Priority ?? 0, input.Tags ?? [], input.Pinned, caller.Person);
        All.Add(note);
        return Task.FromResult(note);
    }) { Text = note => $"Added {note.Id}: {note.Title}" };

    public Operation<NoteListInput, NoteList> List => new("note", "list", "Lists the notes", EffectClass.OfflineOnly, (_, input, _) =>
        Task.FromResult(new NoteList([.. All.Where(n => input.Prefix is null || n.Title.StartsWith(input.Prefix, StringComparison.Ordinal))])));

    public Operation<NoteRemoveInput, Removed> Remove => new("note", "remove", "Removes a note for good", EffectClass.RepoFilesOnly, (_, input, _) =>
    {
        // an id that is not one in form fails with the failure's data: a code and the problem on its line of the input
        if (!System.Text.RegularExpressions.Regex.IsMatch(input.Id, "^n[0-9]+$"))
            throw new OperationFailedException("That is not a note's id, so nothing was removed.")
            {
                Code = "bad_id",
                Diagnostics = [new OperationDiagnostic("An id is n and a number.", "NOTE-001", "error", "input", 1, 8, "note list gives the ids.")],
            };
        // the note n0 is kept by another service, which does not answer: a failure of that reason, with the steps made before it as data of the operation's own shape
        if (input.Id == "n0")
            throw new OperationFailedException("notes-east did not answer.")
            {
                Reason = OperationFailures.Upstream,
                Details = new System.Text.Json.Nodes.JsonObject { ["steps"] = new System.Text.Json.Nodes.JsonArray("Looked up n0: it is kept on notes-east.") },
            };
        if (All.RemoveAll(n => n.Id == input.Id) == 0) throw new OperationFailedException($"There is no note '{input.Id}'.");
        return Task.FromResult(new Removed(input.Id));
    }) { Traits = TraitTable.For(EffectClass.RepoFilesOnly) | Traits.Deletes, TargetInput = ["id"] };

    /// <summary>A read of data in a channel: the operation the agent data rules narrow.</summary>
    public Operation<NoteSearchInput, NoteList> Search => new("note", "search", "Searches the notes of a channel", EffectClass.TargetReadOnly, (_, input, _) =>
        Task.FromResult(new NoteList([.. All.Where(n => input.Prefix is null || n.Title.StartsWith(input.Prefix, StringComparison.Ordinal))])))
    { ChannelInput = "channel" };

    public IReadOnlyList<Operation> Operations => [Add, List, Remove];

    /// <summary>What the adapters offer: the operations and the search.</summary>
    public IReadOnlyList<Operation> Offered => [.. Operations, Search];
}

/// <summary>An approver that answers from a list and keeps what it was asked.</summary>
public sealed class RecordingApprover(params bool[] answers) : IOperationApprover
{
    private readonly Queue<bool> _answers = new(answers);

    public List<OperationApprovalPrompt> Asked { get; } = [];

    public Task<ApprovalDecision> AskAsync(OperationApprovalPrompt prompt, CancellationToken cancellation)
    {
        Asked.Add(prompt);
        var yes = _answers.TryDequeue(out var answer) ? answer : throw new InvalidOperationException("The approver was asked more often than it has answers.");
        return Task.FromResult(new ApprovalDecision(yes, yes ? null : "not now"));
    }
}
