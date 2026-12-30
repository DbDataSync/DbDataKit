using LibGit2Sharp;

namespace DbDataKit.Config.Git;

/// <summary>A workspace operation git refused; the message says what and why.</summary>
public sealed class GitOperationException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// One file a draft changed, with its patch (cut at the limit the caller gave) and, for a text file small enough, both whole texts so a screen can show them side by side (W11). <paramref name="Before"/> is null for a file that
/// did not exist at the start and <paramref name="After"/> for one that does not exist now; <paramref name="Sides"/> is false for a binary file or one over the size limit, which have a patch only.
/// </summary>
public sealed record GitFileChange(string Path, string Status, string Patch, string? Before = null, string? After = null, bool Sides = false);

/// <summary>What merging a branch did: the new tip when it merged, or the paths that conflicted when it did not (and nothing changed).</summary>
public sealed record GitMergeResult(bool Merged, string? Sha, bool FastForward, IReadOnlyList<string> Conflicts);

/// <summary>How an update of a draft from its project went.</summary>
public enum GitPullStatus
{
    /// <summary>The draft held the commit already.</summary>
    UpToDate,

    /// <summary>The draft had no commit of its own and moved forward to it.</summary>
    FastForward,

    /// <summary>A merge commit took it in.</summary>
    Merged,

    /// <summary>Files conflict: the merge is left in progress for the person to resolve them and commit.</summary>
    Conflicts,
}

/// <summary>What <see cref="GitWorkspaceOperations.Pull"/> did: the draft's commit after it (null while files are left to resolve), and the files that conflict.</summary>
public sealed record GitPullResult(GitPullStatus Status, string? Sha, IReadOnlyList<string> Conflicts);

/// <summary>
/// What a person does with a draft in a worktree (plan 13, W08): see what changed since it started, commit it, read its history, push its branch, and merge it into the branch the repository's own checkout is on. A merge that conflicts changes
/// nothing and names the files, so the conflict is shown and never resolved silently.
/// </summary>
public static class GitWorkspaceOperations
{
    /// <summary>Every file that differs from <paramref name="baseSha"/>, committed or not, with its patch.</summary>
    public static IReadOnlyList<GitFileChange> Changes(string worktree, string baseSha, int maxPatchChars = 64 * 1024, int maxSideChars = 256 * 1024)
    {
        try
        {
            using var repo = new Repository(worktree);
            var start = repo.Lookup<Commit>(baseSha) ?? throw new GitOperationException("The commit this draft started at is not in the repository.");
            Commands.Stage(repo, "*");    // so a new file is a change too; the next commit would stage it anyway
            var patch = repo.Diff.Compare<Patch>(start.Tree, DiffTargets.Index);
            return [.. patch.Select(c =>
            {
                var path = c.Path.Replace('\\', '/');
                var text = c.Patch.Length > maxPatchChars ? c.Patch[..maxPatchChars] : c.Patch;
                var before = c.Status == ChangeKind.Added ? null : start.Tree[c.OldPath]?.Target as Blob;
                var after = c.Status == ChangeKind.Deleted ? null : repo.Lookup<Blob>(repo.Index[c.Path]?.Id);
                var sides = before?.IsBinary != true && after?.IsBinary != true && Math.Max(before?.Size ?? 0, after?.Size ?? 0) <= maxSideChars;
                return sides
                    ? new GitFileChange(path, c.Status.ToString().ToLowerInvariant(), text, before?.GetContentText(), after?.GetContentText(), true)
                    : new GitFileChange(path, c.Status.ToString().ToLowerInvariant(), text);
            })];
        }
        catch (LibGit2SharpException ex) { throw new GitOperationException($"The changes could not be read: {ex.Message}", ex); }
    }

    /// <summary>Whether the worktree holds changes that no commit has taken (staged, edited or new files): a merge would leave them behind.</summary>
    public static bool HasUncommitted(string worktree)
    {
        try
        {
            using var repo = new Repository(worktree);
            return repo.RetrieveStatus(new StatusOptions { IncludeUntracked = true }).IsDirty;
        }
        catch (LibGit2SharpException ex) { throw new GitOperationException($"The changes could not be read: {ex.Message}", ex); }
    }

    /// <summary>
    /// Commits everything changed in the worktree. The new commit's sha, or null when nothing changed. In the middle of an update (<see cref="Pull"/> left files to resolve), the commit
    /// ends the update: it is the merge commit, with the project's commit as its second parent, and it is refused while a file of <paramref name="conflicts"/> still holds conflict markers.
    /// </summary>
    public static string? Commit(string worktree, string message, GitAuthor author, IReadOnlyCollection<string>? conflicts = null)
    {
        try
        {
            using var repo = new Repository(worktree);
            var merging = repo.Info.CurrentOperation == CurrentOperation.Merge;
            if (merging && conflicts is { Count: > 0 } && Unresolved(worktree, conflicts) is { Count: > 0 } left)
                throw new GitOperationException($"These files still hold conflict markers (<<<<<<<, =======, >>>>>>>): {string.Join(", ", left)}. Keep the text you want in each, then commit.");
            Commands.Stage(repo, "*");
            var signature = new Signature(author.Name, author.Email, DateTimeOffset.Now);
            // the commit that ends an update is made even when the person kept the draft's text everywhere: it records that the project's commit was taken in
            try { return repo.Commit(message, signature, signature, new CommitOptions { AllowEmptyCommit = merging }).Sha; }
            catch (EmptyCommitException) { return null; }
        }
        catch (LibGit2SharpException ex) { throw new GitOperationException($"The commit failed: {ex.Message}", ex); }
    }

    /// <summary>
    /// Updates a draft from a commit of its project (<paramref name="sha"/>, such as the remote's newest): the commit is merged into the branch the worktree has checked out. A draft that
    /// holds it already is left as it is; one with no commit of its own moves forward to it; otherwise a merge commit is made in <paramref name="author"/>'s name. When files conflict, the
    /// merge is left in progress: each conflicting file holds both texts between conflict markers for the person to resolve, and the commit that follows ends the update
    /// (<see cref="Commit"/>), or <see cref="AbortPull"/> puts the draft back. The worktree must hold nothing that is not committed.
    /// </summary>
    public static GitPullResult Pull(string worktree, string sha, GitAuthor author)
    {
        try
        {
            using var repo = new Repository(worktree);
            if (repo.Info.CurrentOperation != CurrentOperation.None)
                throw new GitOperationException("The draft is in the middle of an update: resolve its files and commit, or undo the update, first.");
            if (repo.RetrieveStatus(new StatusOptions { IncludeUntracked = true }).IsDirty)
                throw new GitOperationException("The draft has changes that are not committed: commit them, then update the draft.");
            var theirs = repo.Lookup<Commit>(sha) ?? throw new GitOperationException($"The commit {sha} is not in the repository.");
            var signature = new Signature(author.Name, author.Email, DateTimeOffset.Now);
            var result = repo.Merge(theirs, signature, new MergeOptions { FastForwardStrategy = FastForwardStrategy.Default, FileConflictStrategy = CheckoutFileConflictStrategy.Merge });
            return result.Status switch
            {
                MergeStatus.UpToDate => new GitPullResult(GitPullStatus.UpToDate, repo.Head.Tip.Sha, []),
                MergeStatus.FastForward => new GitPullResult(GitPullStatus.FastForward, repo.Head.Tip.Sha, []),
                MergeStatus.NonFastForward => new GitPullResult(GitPullStatus.Merged, repo.Head.Tip.Sha, []),
                _ => new GitPullResult(GitPullStatus.Conflicts, null,
                    [.. repo.Index.Conflicts.Select(c => (c.Ours ?? c.Theirs ?? c.Ancestor).Path.Replace('\\', '/')).Distinct().Order(StringComparer.Ordinal)]),
            };
        }
        catch (LibGit2SharpException ex) { throw new GitOperationException($"The draft could not be updated: {ex.Message}", ex); }
    }

    /// <summary>Whether the worktree is in the middle of an update that left files to resolve.</summary>
    public static bool IsUpdating(string worktree)
    {
        using var repo = new Repository(worktree);
        return repo.Info.CurrentOperation == CurrentOperation.Merge;
    }

    /// <summary>Puts a draft in the middle of an update back as it was before it: the files to resolve and what the update brought go, its own commits stay.</summary>
    public static void AbortPull(string worktree)
    {
        try
        {
            using var repo = new Repository(worktree);
            if (repo.Info.CurrentOperation != CurrentOperation.Merge) throw new GitOperationException("The draft is not in the middle of an update.");
            repo.Reset(ResetMode.Hard, repo.Head.Tip);
        }
        catch (LibGit2SharpException ex) { throw new GitOperationException($"The update could not be undone: {ex.Message}", ex); }
    }

    /// <summary>The files of <paramref name="paths"/> that still hold a conflict marker line (<c>&lt;&lt;&lt;&lt;&lt;&lt;&lt; </c>, <c>=======</c> or <c>&gt;&gt;&gt;&gt;&gt;&gt;&gt; </c>), by path.</summary>
    public static IReadOnlyList<string> Unresolved(string worktree, IEnumerable<string> paths) =>
        [.. paths.Where(p =>
        {
            var file = Path.Combine(worktree, p.Replace('/', Path.DirectorySeparatorChar));
            return File.Exists(file) && File.ReadLines(file).Any(line => line.StartsWith("<<<<<<< ", StringComparison.Ordinal) || line == "=======" || line.StartsWith(">>>>>>> ", StringComparison.Ordinal));
        }).Order(StringComparer.Ordinal)];

    /// <summary>How many commits of <paramref name="sha"/> the worktree's branch does not hold yet: how far the project has moved on since the draft last took it in.</summary>
    public static int Behind(string worktree, string sha)
    {
        using var repo = new Repository(worktree);
        if (repo.Lookup<Commit>(sha) is not { } theirs || repo.Head.Tip is not { } tip) return 0;
        return repo.Commits.QueryBy(new CommitFilter { IncludeReachableFrom = theirs, ExcludeReachableFrom = tip }).Count();
    }

    /// <summary>The commits made since <paramref name="baseSha"/>, newest first.</summary>
    public static IReadOnlyList<CommitInfo> History(string worktree, string baseSha)
    {
        using var repo = new Repository(worktree);
        var filter = new CommitFilter { IncludeReachableFrom = repo.Head.Tip, ExcludeReachableFrom = baseSha };
        return [.. repo.Commits.QueryBy(filter).Select(c => new CommitInfo(c.Sha, c.MessageShort, c.Author.Name, c.Author.Email, c.Author.When.ToUniversalTime()))];
    }

    /// <summary>
    /// The commits (newest first, at most <paramref name="max"/>) in which <paramref name="path"/> changed: added, edited or removed, against the commit's first parent. A file the repository never had has none. Committed history only:
    /// a change not committed yet is not in it (it is the workspace's own text).
    /// </summary>
    public static IReadOnlyList<CommitInfo> FileHistory(string worktree, string path, int max = 50)
    {
        using var repo = new Repository(worktree);
        var found = new List<CommitInfo>();
        if (repo.Head.Tip is null) return found;
        foreach (var commit in repo.Commits.QueryBy(new CommitFilter { IncludeReachableFrom = repo.Head.Tip, SortBy = CommitSortStrategies.Topological | CommitSortStrategies.Time }))   // a child before its parent, even when both have the same second
        {
            var now = commit[path]?.Target.Sha;
            var before = commit.Parents.FirstOrDefault()?[path]?.Target.Sha;
            if (now != before) found.Add(new CommitInfo(commit.Sha, commit.MessageShort, commit.Author.Name, commit.Author.Email, commit.Author.When.ToUniversalTime()));
            if (found.Count >= max) break;
        }
        return found;
    }

    /// <summary>The text of <paramref name="path"/> as <paramref name="sha"/> committed it, or null when that commit has no such file or the file is not text (it has a NUL) or is longer than <paramref name="maxChars"/>. Throws when <paramref name="sha"/> is not a commit of the repository.</summary>
    public static string? FileAt(string worktree, string sha, string path, int maxChars = 1024 * 1024)
    {
        using var repo = new Repository(worktree);
        if (repo.Lookup<Commit>(sha) is not { } commit) throw new GitOperationException($"There is no commit {sha} in this workspace's repository.");
        if (commit[path]?.Target is not Blob blob || blob.IsBinary || blob.Size > maxChars * 4L) return null;
        var text = blob.GetContentText();
        return text.Length > maxChars ? null : text;
    }

    /// <summary>
    /// Pushes <paramref name="branch"/> to the remote <c>origin</c>, as <paramref name="credential"/> when the remote needs a login (plan 13, W12; presented through libgit2's callback, never written anywhere). A refusal says which
    /// credential was refused, in words and without the token. <paramref name="beforeConnect"/> is given the address the push connects to (the remote's push address, else its address) before anything connects:
    /// a service's outbound list checks it there, and what it throws stops the push. A remote that is a folder on this machine and does not exist fails the push naming it.
    /// </summary>
    public static void Push(string worktree, string branch, GitCredential? credential = null, Action<string>? beforeConnect = null)
    {
        var session = new CredentialSession(credential);
        try
        {
            using var repo = new Repository(worktree);
            var remote = repo.Network.Remotes["origin"] ?? throw new GitOperationException("The repository has no remote called origin.");
            var address = remote.PushUrl ?? remote.Url;
            beforeConnect?.Invoke(address);
            // On Windows libgit2 takes a local path that is not an existing folder for an ssh address (C:\x is the host C and the path \x) and runs
            // ssh, which can wait on that host for minutes; a folder that is not there is answered here instead.
            if (Path.IsPathFullyQualified(address) && !Directory.Exists(address))
                throw new GitOperationException($"The push failed: the remote folder '{address}' does not exist.");
            repo.Network.Push(remote, $"refs/heads/{branch}:refs/heads/{branch}", new PushOptions { CredentialsProvider = session.Handler });
        }
        catch (Exception ex) when (ex is LibGit2SharpException || CredentialSession.IsRefusal(ex))
        {
            var reason = session.Explain(ex) ?? credential?.Scrub(GitRemote.Redact(ex.Message)) ?? GitRemote.Redact(ex.Message);
            throw new GitOperationException($"The push failed: {reason}", ex);
        }
    }

    /// <summary>
    /// Merges <paramref name="branch"/> into the branch the repository in <paramref name="repositoryRoot"/> has checked out. The checkout must be clean. A fast-forward moves the branch; otherwise a merge commit is made in
    /// <paramref name="author"/>'s name. When files conflict, the checkout is put back exactly as it was and they are named.
    /// </summary>
    public static GitMergeResult Merge(string repositoryRoot, string branch, GitAuthor author)
    {
        try
        {
            using var repo = new Repository(repositoryRoot);
            if (repo.RetrieveStatus(new StatusOptions { IncludeUntracked = false }).IsDirty)
                throw new GitOperationException("The project's checkout has changes that are not committed, so nothing is merged into it.");
            var theirs = repo.Branches[branch] ?? throw new GitOperationException($"There is no branch '{branch}'.");
            var before = repo.Head.Tip;
            var signature = new Signature(author.Name, author.Email, DateTimeOffset.Now);
            var result = repo.Merge(theirs, signature, new MergeOptions { FastForwardStrategy = FastForwardStrategy.Default, FileConflictStrategy = CheckoutFileConflictStrategy.Normal });
            switch (result.Status)
            {
                case MergeStatus.Conflicts:
                    var conflicts = repo.Index.Conflicts.Select(c => (c.Ours ?? c.Theirs ?? c.Ancestor).Path.Replace('\\', '/')).Distinct().Order(StringComparer.Ordinal).ToList();
                    repo.Reset(ResetMode.Hard, before);
                    return new GitMergeResult(false, null, false, conflicts);
                default:
                    return new GitMergeResult(true, repo.Head.Tip.Sha, result.Status == MergeStatus.FastForward, []);
            }
        }
        catch (LibGit2SharpException ex) { throw new GitOperationException($"The merge failed: {ex.Message}", ex); }
    }
}
