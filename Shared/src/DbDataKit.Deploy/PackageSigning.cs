using DbDataKit.Runner.Client;
using DbDataKit.State.Api;

namespace DbDataKit.Deploy;

/// <summary>
/// The signature of a Runner package's version, made as it is published (<c>RunnerPublishClient.PublishAsync</c>): the version is signed by
/// <see cref="VersionSigner"/> (<see cref="DefinitionSigning"/>, over the build record too when one is sent). The console's signer is the suite's
/// signer, whose publisher key every Runner group's policy names, so the Runner checks it with no key of its own.
/// Design: docs/publishing.md#who-signs-a-version
/// </summary>
public static class PackageSigning
{
    /// <summary>The definition kind of a Runner package.</summary>
    public const string Kind = DbDataKit.Runner.PackageManifest.DefinitionKind;

    public static PackageSigner For(VersionSigner signer) => async (package, manifest, files, build, ct) =>
        await DefinitionSigning.SignAsync(signer, Kind, package, manifest, files, build, ct);
}

/// <summary>Who deploys: the id written as the owner of what is sent (the console's), and what signs each version.</summary>
public sealed record DeployPublisher(string Id, VersionSigner? Signer);
