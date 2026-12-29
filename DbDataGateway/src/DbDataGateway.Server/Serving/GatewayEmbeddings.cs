using DbDataGateway.Server.Configuration;
using DbDataKit.Connections;
using DbDataKit.Connections.Bindings;
using DbDataKit.Knowledge;
using DbDataKit.Knowledge.Onnx;
using DbDataKit.State;
using Microsoft.Extensions.AI;

namespace DbDataGateway.Server.Serving;

/// <summary>
/// The embedding model the knowledge module of this instance embeds with. The channel chooses it in the slot <c>embeddings</c> of the group's bindings file (<c>gateway/bindings.yaml</c>, under the kind <c>embedding-model</c> and the name
/// <c>knowledge</c>), as <c>connection/model</c>, the way the console binds its own models. The one connection a Gateway offers is <c>builtin</c>: the models the product runs in this process, whose files the group publishes to the channel as the
/// definition <c>embedding-model</c>. The files are written from the group's state into <c>folder</c> (each checked against the hash the product records, so a substituted file is never loaded), so embedding needs no network, no key and no
/// outside service. With the slot unbound the index answers by words; with a binding that cannot be used (a model this program does not offer, its files not published to the channel, a version refused) it answers by words too, and
/// <see cref="Problem"/> says why.
/// A model that is replaced or unbound is released only when the last call that was embedding with it ends, so a pass that is embedding never has its model taken away under it.
/// Design: docs/knowledge.md#the-gateways-knowledge-module
/// </summary>
/// <param name="store">The group's definitions.</param>
/// <param name="publisher">Where the files of a version are listed, and the group's bindings.</param>
/// <param name="payloads">Where the files of a version are kept.</param>
/// <param name="folder">Where this instance keeps the files of the model it runs (a folder per version, under its data folder).</param>
/// <param name="channel">The channel this instance serves.</param>
/// <param name="gate">What the instance checks of a version before it uses it (its signature against the group's trust store): the sentence that refuses it, or null.</param>
/// <param name="load">Opens a model whose version is published: by default it writes the files into the folder given, checks them and runs them with ONNX Runtime; a test gives its own.</param>
/// <param name="log">Told of a model that could not be released cleanly while another error was on its way out.</param>
public sealed class GatewayEmbeddings(DefinitionStore store, DefinitionPublisher publisher, PayloadStore payloads, string folder, string channel = DefinitionStore.Production,
    Func<DefinitionVersion, string?>? gate = null, Func<string, BuiltInModel, IEmbeddingGenerator<string, Embedding<float>>>? load = null, ILogger? log = null) : IDisposable
{
    /// <summary>The name the knowledge module's slots are bound under, with the kind <see cref="ModelFiles.Kind"/>. No model is published under it: a model is published under its name in the catalog.</summary>
    public const string Holder = GatewayModules.Knowledge;

    /// <summary>The slot that chooses the model of a channel's knowledge index.</summary>
    public const string Slot = BindingsLoader.EmbeddingsSlot;

    private readonly Lock _gate = new();
    private (string Name, int Version, EmbeddingBinding Binding, SharedModel Model)? _loaded;
    private string? _problem;

    /// <summary>Why the index of the channel is not embedded although its slot is bound (a model not offered, its files not published here, a version refused, files that do not check), or null.</summary>
    public string? Problem { get { lock (_gate) return _problem; } }

    /// <summary>
    /// The model a value of the slot names, or why the slot cannot be bound to it: the value is <c>connection/model</c>, the connection is <c>builtin</c> (a Gateway keeps no connections to outside model providers) and the model is one
    /// the catalog offers.
    /// </summary>
    public static (BuiltInModel? Model, string? Problem) Resolve(string boundTo)
    {
        var slash = boundTo.IndexOf('/', StringComparison.Ordinal);
        var offered = string.Join(", ", BuiltInEmbeddingModels.Offered.Select(m => m.Id));
        if (slash <= 0 || slash == boundTo.Length - 1)
            return (null, $"The slot '{Slot}' names a model as connection/model, such as {BuiltInEmbeddingModels.MiniLm}; '{boundTo}' is not one.");
        if (boundTo[..slash] != ModelProviderSpec.BuiltIn)
            return (null, $"The slot '{Slot}' names the connection '{boundTo[..slash]}', and a Gateway has one model connection, '{ModelProviderSpec.BuiltIn}': the models it runs in its own process ({offered}).");
        if (BuiltInEmbeddingModels.Find(boundTo) is not { } model)
            return (null, $"'{ModelProviderSpec.BuiltIn}' does not offer the model '{boundTo[(slash + 1)..]}'. It offers {offered}.");
        return (model, null);
    }

    /// <summary>The model bound to the channel now, opened once per version, or null (words only).</summary>
    public EmbeddingBinding? Current()
    {
        lock (_gate)
        {
            string? bound;
            try { bound = publisher.ChannelBindingsOf(channel, ModelFiles.Kind, Holder).Slots.GetValueOrDefault(Slot); }
            catch (InvalidDataException ex)
            {
                // recovery: a bindings file that does not read binds nothing; the health says why and the next call reads it again
                return WordsOnly($"The bindings file does not read, so the slot '{Slot}' of {channel} binds nothing: {ex.Message}");
            }
            if (bound is null) return WordsOnly(null);
            var (model, refused) = Resolve(bound);
            if (model is null) return WordsOnly($"{refused} The index of {channel} answers by words meanwhile.");
            var name = ModelFiles.NameOf(model);
            if (store.Current(ModelFiles.Kind, name, channel) is not { } version)
                return WordsOnly($"The slot '{Slot}' of {channel} binds {model.Id}, and its files are not published to {channel}: publish them as the definition {ModelFiles.Kind} named {name}. The index answers by words meanwhile.");
            if (_loaded is { } loaded && loaded.Name == name && loaded.Version == version.Version)
            {
                _problem = null;
                return loaded.Binding;
            }
            Unload();
            try
            {
                var opened = Open(version, model);
                _loaded = (name, version.Version, new EmbeddingBinding(opened, model.Id), opened);
                _problem = null;
                return _loaded.Value.Binding;
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or InvalidOperationException or Microsoft.ML.OnnxRuntime.OnnxRuntimeException)
            {
                // recovery: the index answers by words, the health says why, and the next call tries the version again
                _problem = $"The embedding model {model.Id} version {version.Version} published to {channel} cannot be used here: {ex.Message} The index answers by words meanwhile.";
                return null;
            }
        }
    }

    private EmbeddingBinding? WordsOnly(string? problem)
    {
        Unload();
        _problem = problem;
        return null;
    }

    private SharedModel Open(DefinitionVersion version, BuiltInModel model)
    {
        if (gate?.Invoke(version) is { } refused) throw new InvalidOperationException(refused);
        var target = Path.Combine(folder, version.Name, $"v{version.Version}");
        var generator = (load ?? ((path, m) => Restored(version, m, path)))(target, model);
        try
        {
            // the folders of other versions and models are not needed once this one opens
            var others = Directory.Exists(folder) ? Directory.EnumerateDirectories(folder).SelectMany(Directory.EnumerateDirectories) : [];
            foreach (var other in others.Where(d => !string.Equals(Path.GetFullPath(d), Path.GetFullPath(target), StringComparison.Ordinal)))
                try { Directory.Delete(other, recursive: true); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* recovery: a folder still open or not ours to remove is tried again when the next version opens */ }
            return new SharedModel(generator, model.Id);
        }
        catch (Exception first)
        {
            SharedModel.DisposeQuietly(generator, first, log);
            throw;
        }
    }

    // the files of the version from the group's state, written and checked unless the folder already holds them
    private IEmbeddingGenerator<string, Embedding<float>> Restored(DefinitionVersion version, BuiltInModel model, string target)
    {
        if (BuiltInEmbeddingModels.Verify(target, model).Count > 0) ModelFiles.Restore(publisher, payloads, model, version.Version, target);
        return new OnnxEmbeddingGenerator(target, model);
    }

    private void Unload()
    {
        _loaded?.Model.Retire();
        _loaded = null;
    }

    public void Dispose()
    {
        lock (_gate) Unload();
    }

    /// <summary>
    /// A model the module embeds with, counted while a call uses it: retiring it (a binding or a version changed) releases the model at once when nothing is embedding, or when the last call ends. A call that starts after it was retired is
    /// refused, and the embedder records that as the model being unavailable, so no chunk's attempts are used up; the next pass embeds with the model bound now. A caller's <see cref="Dispose"/> does nothing: the binding owns the model.
    /// </summary>
    private sealed class SharedModel(IEmbeddingGenerator<string, Embedding<float>> inner, string modelId) : IEmbeddingGenerator<string, Embedding<float>>
    {
        private readonly Lock _gate = new();
        private int _calls;
        private bool _retired;
        private bool _released;

        public async Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(IEnumerable<string> values, EmbeddingGenerationOptions? options = null, CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                if (_retired) throw new ObjectDisposedException(modelId, $"The embedding model {modelId} is no longer bound to this channel; the next pass embeds with the model bound now.");
                _calls++;
            }
            try { return await inner.GenerateAsync(values, options, cancellationToken).ConfigureAwait(false); }
            finally { Leave(); }
        }

        public object? GetService(Type serviceType, object? serviceKey = null) =>
            serviceKey is null && serviceType.IsInstanceOfType(this) ? this : inner.GetService(serviceType, serviceKey);

        public void Dispose() { }

        public void Retire()
        {
            lock (_gate)
            {
                _retired = true;
                if (_calls > 0) return;
            }
            Release();
        }

        private void Leave()
        {
            lock (_gate)
            {
                _calls--;
                if (!_retired || _calls > 0) return;
            }
            Release();
        }

        private void Release()
        {
            lock (_gate)
            {
                if (_released) return;
                _released = true;
            }
            inner.Dispose();
        }

        /// <summary>Releases a model while <paramref name="first"/> is on its way out: a failure of its own is logged, never thrown in the first one's place.</summary>
        public static void DisposeQuietly(IDisposable model, Exception first, ILogger? log)
        {
            try { model.Dispose(); }
            catch (Exception ex)
            {
                // recovery: the first error goes on to the caller; this one is only logged
                log?.LogWarning(ex, "The embedding model could not be released after an error ({First}).", first.Message);
            }
        }
    }
}
