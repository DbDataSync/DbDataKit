using DbDataKit.Knowledge;
using DbDataKit.Knowledge.Onnx;
using DbDataKit.State;
using Microsoft.Extensions.AI;

namespace DbDataGateway.Server.Serving;

/// <summary>
/// The embedding model the knowledge module of this instance embeds with: the built-in model whose files the group publishes to the instance's channel as the definition <c>embedding-model</c>. Publishing the model to a channel is what binds it there;
/// retiring it unbinds it. The files are written from the group's state into <c>folder</c> (each checked against the hash the product records, so a substituted file is never loaded) and run in this process, so embedding needs no
/// network, no key and no outside service. With no model published the index answers by words; with more than one, by words too, and <see cref="Problem"/> names them.
/// Design: docs/knowledge.md#the-gateways-knowledge-module
/// </summary>
/// <param name="store">The group's definitions.</param>
/// <param name="publisher">Where the files of a version are listed.</param>
/// <param name="payloads">Where the files of a version are kept.</param>
/// <param name="folder">Where this instance keeps the files of the model it runs (a folder per version, under its data folder).</param>
/// <param name="channel">The channel this instance serves.</param>
/// <param name="gate">What the instance checks of a version before it uses it (its signature against the group's trust store): the sentence that refuses it, or null.</param>
/// <param name="load">Opens a model from its folder; the built-in ONNX runtime unless a test says otherwise.</param>
public sealed class GatewayEmbeddings(DefinitionStore store, DefinitionPublisher publisher, PayloadStore payloads, string folder, string channel = DefinitionStore.Production,
    Func<DefinitionVersion, string?>? gate = null, Func<string, BuiltInModel, IEmbeddingGenerator<string, Embedding<float>>>? load = null) : IDisposable
{
    private readonly Lock _gate = new();
    private (string Name, int Version, EmbeddingBinding Binding)? _loaded;
    private string? _problem;

    /// <summary>Why the index of the channel is not embedded although a model is published (two models, a version refused, files that do not check), or null.</summary>
    public string? Problem { get { lock (_gate) return _problem; } }

    /// <summary>The model bound to the channel now, opened once per version, or null (words only).</summary>
    public EmbeddingBinding? Current()
    {
        lock (_gate)
        {
            var published = store.CurrentOfKind(ModelFiles.Kind, channel);
            if (published.Count != 1)
            {
                Unload();
                _problem = published.Count == 0 ? null
                    : $"{published.Count} embedding models are published to {channel} ({string.Join(", ", published.Select(p => p.Name))}), and a channel's index is embedded with one: retire all but one. The index answers by words meanwhile.";
                return null;
            }
            var version = published[0];
            if (_loaded is { } loaded && loaded.Name == version.Name && loaded.Version == version.Version) return loaded.Binding;
            Unload();
            try
            {
                _loaded = (version.Name, version.Version, Open(version));
                _problem = null;
                return _loaded.Value.Binding;
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or InvalidOperationException or Microsoft.ML.OnnxRuntime.OnnxRuntimeException)
            {
                // recovery: the index answers by words, the health says why, and the next call tries the version again
                _problem = $"The embedding model {version.Name} version {version.Version} published to {channel} cannot be used here: {ex.Message} The index answers by words meanwhile.";
                return null;
            }
        }
    }

    private EmbeddingBinding Open(DefinitionVersion version)
    {
        if (gate?.Invoke(version) is { } refused) throw new InvalidOperationException(refused);
        var model = BuiltInEmbeddingModels.Offered.FirstOrDefault(m => ModelFiles.NameOf(m) == version.Name)
            ?? throw new InvalidDataException($"This program does not offer the model '{version.Name}' (it offers {string.Join(", ", BuiltInEmbeddingModels.Offered.Select(m => m.Id))}).");
        var target = Path.Combine(folder, version.Name, $"v{version.Version}");
        if (BuiltInEmbeddingModels.Verify(target, model).Count > 0) ModelFiles.Restore(publisher, payloads, model, version.Version, target);
        // the folders of other versions are not needed once this one opens
        var generator = (load ?? ((path, m) => new OnnxEmbeddingGenerator(path, m)))(target, model);
        foreach (var other in Directory.EnumerateDirectories(folder).SelectMany(Directory.EnumerateDirectories).Where(d => !string.Equals(Path.GetFullPath(d), Path.GetFullPath(target), StringComparison.Ordinal)))
            try { Directory.Delete(other, recursive: true); }
            catch (IOException) { /* recovery: a folder still open is removed when the next version opens */ }
        return new EmbeddingBinding(generator, model.Id);
    }

    private void Unload()
    {
        _loaded?.Binding.Generator.Dispose();
        _loaded = null;
    }

    public void Dispose()
    {
        lock (_gate) Unload();
    }
}
