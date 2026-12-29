using LibGit2Sharp;

namespace DbDataKit.Config.Git;

/// <summary>What <see cref="GitRemote.CloneOrUpdate"/> did.</summary>
/// <param name="Head">The commit the working copy is now at.</param>
/// <param name="Cloned">True when the folder was empty or absent and the repository was cloned; false when an existing clone was brought up to date.</param>
/// <param name="Branch">The branch the working copy follows.</param>
public sealed record GitRemoteResult(string Head, bool Cloned, string Branch);

/// <summary>What <see cref="GitRemote.Attach"/> did to bring a repository and its new remote together.</summary>
public enum GitAttachOutcome
{
    /// <summary>The remote's branch was already the repository's commit.</summary>
    Same,

    /// <summary>The repository's branch was pushed: the remote had no such branch, or its branch was behind.</summary>
    Pushed,

    /// <summary>The repository was behind, and its checkout moved forward to the remote's branch.</summary>
    Updated,
}

/// <summary>Where a repository stands after <see cref="GitRemote.Attach"/>: the commit both are at, the branch followed, and how they were brought together.</summary>
public sealed record GitAttachResult(string Head, string Branch, GitAttachOutcome Outcome);

/// <summary>A remote repository could not be reached, or the branch is not there; the message says which, and never carries a credential.</summary>
public sealed class GitRemoteException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// A server's own working copy of a remote repository (plan 13, R02, D19): cloned into a folder the server owns, and brought up to the remote's branch before a run. Nobody edits that folder (authoring happens in
/// workspaces of their own), so updating it discards anything local and is exactly the remote's branch, never a merge. A remote that needs a login gets a <see cref="GitCredential"/> (plan 13, W12), presented through libgit2's callback and kept nowhere in the working copy.
/// </summary>
public static class GitRemote
{
    /// <param name="url">The remote's address (a URL, or a path to a repository on this machine).</param>
    /// <param name="branch">The branch to follow; the remote's default branch when null.</param>
    /// <param name="directory">The working copy: cloned there when it is not a repository yet, which needs the folder to be empty or absent.</param>
    /// <param name="credential">The login for a remote that needs one; null for a remote that does not.</param>
    /// <param name="beforeConnect">Given the address the clone or fetch connects to before anything connects: a service's outbound list checks it there, and what it throws stops the call.</param>
    public static GitRemoteResult CloneOrUpdate(string url, string? branch, string directory, GitCredential? credential = null, Action<string>? beforeConnect = null)
    {
        var session = new CredentialSession(credential);
        var existing = Repository.IsValid(directory);
        try
        {
            if (existing)
            {
                using var repo = new Repository(directory);
                beforeConnect?.Invoke(repo.Network.Remotes["origin"]?.Url ?? url);
            }
            else beforeConnect?.Invoke(url);
            return existing ? Update(directory, branch, session) : Clone(url, branch, directory, session);
        }
        catch (Exception ex) when (ex is LibGit2SharpException || CredentialSession.IsRefusal(ex))
        {
            var reason = session.Explain(ex) ?? credential?.Scrub(Redact(ex.Message)) ?? Redact(ex.Message);
            throw new GitRemoteException($"The repository at '{Redact(url)}' could not be {(existing ? "updated" : "cloned")}: {reason}", ex);
        }
    }

    private static GitRemoteResult Clone(string url, string? branch, string directory, CredentialSession session)
    {
        if (Directory.Exists(directory) && Directory.EnumerateFileSystemEntries(directory).Any())
            throw new GitRemoteException($"'{directory}' is not empty and is not a repository, so nothing was cloned into it.");
        Repository.Clone(url, directory, new CloneOptions { BranchName = branch, IsBare = false, FetchOptions = { CredentialsProvider = session.Handler } });
        using var repo = new Repository(directory);
        if (repo.Head.Tip is null) throw new GitRemoteException("The remote has no commit yet, so there is nothing to clone.");
        return new GitRemoteResult(repo.Head.Tip.Sha, true, repo.Head.FriendlyName);
    }

    private static GitRemoteResult Update(string directory, string? branch, CredentialSession session)
    {
        using var repo = new Repository(directory);
        var remote = repo.Network.Remotes["origin"] ?? throw new GitRemoteException($"The repository in '{directory}' has no remote called origin.");
        Commands.Fetch(repo, remote.Name, remote.FetchRefSpecs.Select(r => r.Specification), new FetchOptions { CredentialsProvider = session.Handler }, null);
        var name = branch ?? repo.Head.FriendlyName;
        var tracked = repo.Branches[$"origin/{name}"] ?? throw new GitRemoteException($"The remote has no branch '{name}'.");
        var local = repo.Branches[name] ?? repo.CreateBranch(name, tracked.Tip);
        Commands.Checkout(repo, local);
        repo.Reset(ResetMode.Hard, tracked.Tip);
        return new GitRemoteResult(repo.Head.Tip.Sha, false, name);
    }

    /// <summary>
    /// Refuses a remote's address that is empty or carries a login (<c>https://user:token@host/x</c>): the login is a credential, given as a secret
    /// reference and presented through libgit2's callback, never written in an address that ends up in <c>.git/config</c> or a log.
    /// </summary>
    public static void RefuseLogin(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) throw new GitRemoteException("A git remote needs an address.");
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && !string.IsNullOrEmpty(uri.UserInfo) && (uri.Scheme is "http" or "https" || uri.UserInfo.Contains(':')))
            throw new GitRemoteException($"The git remote '{Redact(url)}' has a login in its address; remove it and give the login as a secret reference.");
    }

    /// <summary>
    /// Makes an existing repository follow a remote: sets <c>origin</c> to <paramref name="url"/>, fetches it, and brings the two together without losing a commit.
    /// When the remote has no <paramref name="branch"/> yet, or its branch is behind the repository's, the repository's branch is pushed there; when the
    /// repository is behind, its checkout moves forward to the remote's branch; when both have commits the other lacks, nothing changes, <c>origin</c> is put
    /// back as it was, and the refusal says so. The checkout must hold nothing that is not committed.
    /// </summary>
    /// <param name="directory">The repository's folder (a checkout).</param>
    /// <param name="url">The remote's address.</param>
    /// <param name="branch">The remote's branch the repository follows; the branch the checkout is on when null.</param>
    /// <param name="credential">The login for a remote that needs one.</param>
    /// <param name="beforeConnect">Given the address before anything connects (the outbound list's check).</param>
    public static GitAttachResult Attach(string directory, string url, string? branch, GitCredential? credential = null, Action<string>? beforeConnect = null)
    {
        RefuseLogin(url);
        var session = new CredentialSession(credential);
        using var repo = new Repository(directory);
        if (repo.Head.Tip is not { } tip) throw new GitRemoteException("The repository has no commit yet, so there is nothing to follow a remote with.");
        if (repo.RetrieveStatus(new StatusOptions { IncludeUntracked = false }).IsDirty)
            throw new GitRemoteException("The repository's checkout has changes that are not committed, so it was not given a remote.");
        var name = branch ?? repo.Head.FriendlyName;
        var before = repo.Network.Remotes["origin"]?.Url;
        try
        {
            beforeConnect?.Invoke(url);
            if (before is null) repo.Network.Remotes.Add("origin", url);
            else repo.Network.Remotes.Update("origin", r => r.Url = url);
            var remote = repo.Network.Remotes["origin"];
            Commands.Fetch(repo, remote.Name, remote.FetchRefSpecs.Select(r => r.Specification), new FetchOptions { CredentialsProvider = session.Handler }, null);
            var tracked = repo.Branches[$"origin/{name}"];
            if (tracked?.Tip.Sha == tip.Sha) return new GitAttachResult(tip.Sha, name, GitAttachOutcome.Same);
            if (tracked is null || repo.ObjectDatabase.FindMergeBase(tracked.Tip, tip)?.Sha == tracked.Tip.Sha)
            {
                if (Path.IsPathFullyQualified(url) && !Directory.Exists(url))
                    throw new GitRemoteException($"The remote folder '{url}' does not exist.");
                // a connection of its own presents the login once more: the remote asking again within one connection is its refusal
                session = new CredentialSession(credential);
                repo.Network.Push(remote, $"{repo.Head.CanonicalName}:refs/heads/{name}", new PushOptions { CredentialsProvider = session.Handler });
                return new GitAttachResult(tip.Sha, name, GitAttachOutcome.Pushed);
            }
            if (repo.ObjectDatabase.FindMergeBase(tracked.Tip, tip)?.Sha == tip.Sha)
            {
                var local = repo.Branches[name] ?? repo.CreateBranch(name, tracked.Tip);
                Commands.Checkout(repo, local);
                repo.Reset(ResetMode.Hard, tracked.Tip);
                return new GitAttachResult(tracked.Tip.Sha, name, GitAttachOutcome.Updated);
            }
            throw new GitRemoteException($"The remote's branch '{name}' and the project both have commits the other does not, so the project was not given this remote. Make a new project from the remote instead, or give it an empty remote.");
        }
        catch (Exception ex) when (ex is LibGit2SharpException || CredentialSession.IsRefusal(ex) || ex is GitRemoteException)
        {
            // the repository keeps the remote it had: nothing was pushed or moved
            if (before is null) { if (repo.Network.Remotes["origin"] is not null) repo.Network.Remotes.Remove("origin"); }
            else repo.Network.Remotes.Update("origin", r => r.Url = before);
            if (ex is GitRemoteException) throw;
            var reason = session.Explain(ex) ?? credential?.Scrub(Redact(ex.Message)) ?? Redact(ex.Message);
            throw new GitRemoteException($"The repository could not follow '{Redact(url)}': {reason}", ex);
        }
    }

    /// <summary>The address without anything that looks like a password in it (<c>https://user:secret@host/x</c>).</summary>
    public static string Redact(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && !string.IsNullOrEmpty(uri.UserInfo) ? url.Replace(uri.UserInfo, "***") : url;
}
