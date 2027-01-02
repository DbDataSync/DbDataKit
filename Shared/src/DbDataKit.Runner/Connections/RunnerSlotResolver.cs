using DbDataKit.Connections;
using DbDataKit.Connections.Http;
using DbDataKit.Jobs;
using DbDataKit.Kerberos;
using DbDataKit.Runner.Protocol.Server;
using DbDataKit.Runner.Staging;
using DbDataKit.Secrets;
using DbDataKit.State;

namespace DbDataKit.Runner.Connections;

/// <summary>
/// Resolves connection slots on the runner (plan 28c section 6, E02). A slot of a manifest is bound <b>per channel</b> by <c>definition_binding</c> to the name of a <c>connection/1</c> (<see cref="IConnectionCatalog"/>) whose
/// secrets are references into the runner's secret store (<see cref="ISecretResolver"/>): a package never holds a value. Three uses:
/// <list type="bullet">
/// <item><see cref="Handles"/>, when a run starts: slot to connection name by the rule a publish checks (<see cref="DefinitionPublisher.ResolveSlots(string, string, string, IReadOnlyList{DefinitionSlot})"/>): the task's own channel's binding, and for a read slot the channel does not bind, the binding of the production channel it reads from; a slot with neither is refused naming the slot and the channel.</item>
/// <item><see cref="EnvironmentAsync(IReadOnlyDictionary{string, string}, IReadOnlyList{ConnectionSlot}, IReadOnlyCollection{string}, CancellationToken)"/>, for the slots that declare an injection form: the variables of <see cref="SlotEnvironmentFormats"/> (<c>build-login</c>:
/// <c>DBDATAKIT_BUILD_&lt;SLOT&gt;_READ|WRITE</c>), written by the runner into the child's environment and nowhere else. Every value is registered with the redactor. A read slot that reads production's binding
/// (<see cref="ReadLoginOnly"/>) gets its read login only: no <c>WRITE</c> variable.</item>
/// <item><see cref="ResolveAsync"/>, for a task that asks through the protocol: a <see cref="ConnectionGrant"/> for one role. A read request never gets the write login, and a write request on a read-only connection is refused.</item>
/// </list>
/// A secret that is not in the store is a <see cref="SlotResolutionException"/> naming the slot, the connection and the reference, never a fallback to another role.
/// The connections come from the catalog: the runner's own directory of files, then the copies the console handed over (<see cref="StoredConnectionCatalog"/>, plan 27a IX23); the runner never reads the console's folder, and a copy's secrets resolve here like any other.
/// </summary>
/// <param name="publisher">The bindings of each channel.</param>
/// <param name="catalog">The connections.</param>
/// <param name="secrets">The runner's secrets, which the connections' references resolve against.</param>
/// <param name="redactor">Every value revealed is registered with it.</param>
/// <param name="kerberos">The runner's Kerberos accounts, from which a task whose connections name one gets that account's ticket (<see cref="CredentialAsync"/>); null: a connection that names one is refused.</param>
/// <param name="signIn">Gets a ticket from a keytab (MIT's kinit unless a test gives another).</param>
/// <param name="providers">The engines whose connection strings this runner writes, for a <c>build-login</c> slot bound to a connection whose login is a user and a password (<see cref="BuildLoginAsync"/>); null: such a slot is refused, naming the engine.</param>
public sealed class RunnerSlotResolver(DefinitionPublisher publisher, IConnectionCatalog catalog, ISecretResolver secrets, IRedactor? redactor = null,
    KerberosProcessAccount.Source? kerberos = null, KerberosSignInStep? signIn = null, ProviderRegistry? providers = null) : ISlotResolver
{
    /// <summary>The scope a refused bind names for a slot of a package in a channel (<c>bindings/runner/&lt;package&gt;/&lt;slot&gt;/&lt;channel&gt;</c>), which the caller passes back to confirm that the channel's binding uses production's connection.</summary>
    public static string ProductionBindingScope(string package, string slot, string channel) => $"bindings/runner/{package}/{slot}/{channel}";

    /// <summary>The definition this runner has under <paramref name="connection"/> (a file or a copy), or null when it has none or it does not load.</summary>
    public ConnectionDefinition? Known(string connection)
    {
        try { return catalog.Find(connection); }
        catch (InvalidDataException) { return null; }
    }

    /// <summary>
    /// The whole connection string a connection keeps as a secret (<c>connection_string_secret</c> of the connection or of its default login), revealed through this runner's secret providers and
    /// registered with the redactor; null when it keeps none or the reference does not parse. Used to compare the address the string names with the one stored with the connection.
    /// </summary>
    /// <exception cref="SecretNotFoundException">No provider holds the secret.</exception>
    public async Task<string?> WholeStringAsync(ConnectionDefinition definition, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(definition);
        var reference = definition.ConnectionStringSecret ?? definition.LoginFor(LoginRole.Default)?.ConnectionStringSecret;
        if (!SecretRef.TryParse(reference, out var parsed)) return null;
        using var value = await secrets.ResolveAsync(parsed, ct).ConfigureAwait(false);
        redactor?.Register(value);
        return value.RevealString();
    }

    /// <summary>The install's channels list, which says which channels are production; the host sets it from its <c>lifecycles/default.yaml</c>.</summary>
    public Func<DbDataKit.Dialect.ReleaseChannelList> ReleaseChannels { get; init; } = () => DbDataKit.Dialect.ReleaseChannelList.Default;

    public IReadOnlyDictionary<string, string> Handles(TaskRef task, IReadOnlyList<ConnectionSlot> slots)
    {
        var handles = new Dictionary<string, string>(StringComparer.Ordinal);
        if (slots.Count == 0) return handles;
        // the publish's rule, so a version that publishes in a channel runs there: a read slot the channel does not bind reads its production channel's binding
        var resolved = publisher.ResolveSlots(PackageActivator.Kind, task.Package, task.Channel, [.. slots.Select(s => new DefinitionSlot(s.Name, Access: s.Access))]);
        var unbound = resolved.Where(r => r.Source == SlotSource.Missing).Select(r => $"'{r.Slot}'").ToList();
        if (unbound.Count > 0)
            throw new SlotResolutionException($"The task {task} needs the connection {(unbound.Count == 1 ? "slot" : "slots")} {string.Join(", ", unbound)} bound in channel '{task.Channel}', and {(unbound.Count == 1 ? "it has" : "they have")} no binding there.");
        RefuseProductionBindings(task, [.. slots.Where(s => resolved.Any(r => r.Slot == s.Name && r.Source == SlotSource.Own))], resolved.ToDictionary(r => r.Slot, r => r.BoundTo!, StringComparer.Ordinal));
        foreach (var slot in resolved) handles[slot.Slot] = slot.BoundTo!;
        return handles;
    }

    /// <summary>The connection the channel binds the slot to by the rule <see cref="Handles"/> follows (a read slot the channel leaves unbound reads its production channel's binding), or null; a name only, nothing is revealed.</summary>
    public string? BindingOf(TaskRef task, string slot)
    {
        ArgumentNullException.ThrowIfNull(task);
        var resolved = publisher.ResolveSlots(PackageActivator.Kind, task.Package, task.Channel, [new DefinitionSlot(slot)]);
        return resolved.FirstOrDefault(r => r.Slot == slot && r.Source != SlotSource.Missing)?.BoundTo;
    }

    /// <summary>
    /// At the moment a run starts, so a binding written by hand is held to it as much as one made through the API: a task in a channel that is not production does not get the connection that any
    /// production channel of the install's channels list binds the same slot to, because what it sends or writes would reach production's far side, unless the channel's binding carries an administrator's confirmation for that slot
    /// (<c>production_confirmed</c> of the group's <c>bindings.yaml</c>). This is the backstop of the rule the bind refuses first (409 until confirmed). A slot with no binding in the channel is refused by
    /// <see cref="Handles"/> already. A read slot that reads its production channel's binding (it has none of its own) is not checked here: that read is the channel's design.
    /// </summary>
    private void RefuseProductionBindings(TaskRef task, IReadOnlyList<ConnectionSlot> slots, IReadOnlyDictionary<string, string> bound)
    {
        var channels = ReleaseChannels();
        if (DbDataKit.Dialect.ReleaseChannelNames.IsProduction(channels, task.Channel)) return;
        var confirmed = publisher.ChannelBindingsOf(task.Channel, PackageActivator.Kind, task.Package).ProductionConfirmed;
        foreach (var productionChannel in channels.ProductionChannels)
        {
            var production = publisher.Bindings(productionChannel, PackageActivator.Kind, task.Package).ToDictionary(b => b.Slot, b => b.BoundTo, StringComparer.Ordinal);
            foreach (var slot in slots)
            {
                if (!production.TryGetValue(slot.Name, out var prod) || !string.Equals(prod, bound[slot.Name], StringComparison.Ordinal)) continue;
                if (confirmed.ContainsKey(slot.Name)) continue;
                throw new SlotResolutionException($"The task {task} would use the connection '{prod}' for the slot '{slot.Name}' in channel '{task.Channel}', and that is the connection the production channel '{productionChannel}' uses for it: what the task sends or writes would reach production's far side. "
                    + $"Bind the slot in '{task.Channel}' to a connection of its own (a sandbox), or have an administrator confirm it (package allow-production-binding {task.Package} {slot.Name} {task.Channel} --confirm); the confirmation is written into the channel's binding with who and when.");
            }
        }
    }

    /// <summary>
    /// The read slots the task's channel leaves unbound, which use the binding of the production channel the channel reads from (<see cref="SlotSource.Inherited"/>): slot to that channel. The run gives each its read login only
    /// (<see cref="EnvironmentAsync(IReadOnlyDictionary{string, string}, IReadOnlyList{ConnectionSlot}, IReadOnlyCollection{string}, CancellationToken)"/>, and the protocol's answer to a task that asks for the slot).
    /// Design: docs/channel-bindings.md#a-read-slot-reads-production-when-its-channel-leaves-it-unbound
    /// </summary>
    public IReadOnlyDictionary<string, string> ReadLoginOnly(TaskRef task, IReadOnlyList<ConnectionSlot> slots)
    {
        ArgumentNullException.ThrowIfNull(task);
        ArgumentNullException.ThrowIfNull(slots);
        if (slots.Count == 0) return new Dictionary<string, string>(StringComparer.Ordinal);
        return publisher.ResolveSlots(PackageActivator.Kind, task.Package, task.Channel, [.. slots.Select(s => new DefinitionSlot(s.Name, Access: s.Access))])
            .Where(r => r.Source == SlotSource.Inherited).ToDictionary(r => r.Slot, r => r.Channel, StringComparer.Ordinal);
    }

    public Task<IReadOnlyDictionary<string, string>> EnvironmentAsync(IReadOnlyDictionary<string, string> handles, IReadOnlyList<ConnectionSlot> slots, CancellationToken ct) =>
        EnvironmentAsync(handles, slots, [], ct);

    public async Task<IReadOnlyDictionary<string, string>> EnvironmentAsync(IReadOnlyDictionary<string, string> handles, IReadOnlyList<ConnectionSlot> slots, IReadOnlyCollection<string> readLoginOnly, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(readLoginOnly);
        var variables = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var slot in slots)
        {
            if (slot.Env is null) continue;
            if (!handles.TryGetValue(slot.Name, out var connection)) throw new SlotResolutionException($"The slot '{slot.Name}' has no binding, so its login cannot be put in the task's environment.");
            var readOnly = readLoginOnly.Contains(slot.Name);
            switch (slot.Env)
            {
                case SlotEnvironmentFormats.BuildLogin:
                    foreach (var role in readOnly ? [LoginRole.Read] : new[] { LoginRole.Read, LoginRole.Write })
                    {
                        // a role the connection has no login for gets no variable; a login whose secret is missing is an error, never the other role's login
                        if (role == LoginRole.Write && Definition(slot.Name, connection).Access == AccessMode.Readonly) continue;
                        if (await BuildLoginAsync(slot.Name, connection, role, ct).ConfigureAwait(false) is { } value)
                            variables[LoginEnvironment.Name("build", slot.Name, role)] = value;     // named after the slot: a Build project reads the login of its own connection, whatever the channel binds it to (plan 28c E21)
                    }

                    break;
                default:
                    throw new SlotResolutionException($"The slot '{slot.Name}' names the injection form '{slot.Env}', which this runner does not know.") { AboutConnection = true };
            }
        }

        return variables;
    }

    /// <summary>The Kerberos accounts the connections bound to a task's slots sign in as: account name to the slots and connections that name it.</summary>
    public IReadOnlyDictionary<string, List<string>> KerberosAccountsOf(IReadOnlyDictionary<string, string> handles)
    {
        var accounts = new SortedDictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var (slot, connection) in handles.OrderBy(h => h.Key, StringComparer.Ordinal))
        {
            if (Known(connection) is not { } definition) continue;
            var names = new[] { definition.Auth, definition.ReadLogin, definition.WriteLogin }.Where(l => l is { Mode: AuthMode.Integrated }).Select(l => l!.KerberosAccount)
                .Append(definition.SignIn is { Method: "integrated" } sign ? sign.KerberosAccount : null);
            foreach (var name in names.OfType<string>().Select(n => n.ToLowerInvariant()).Distinct())
            {
                if (!accounts.TryGetValue(name, out var uses)) accounts[name] = uses = [];
                uses.Add($"the slot '{slot}' (connection '{connection}')");
            }
        }
        return accounts;
    }

    /// <summary>
    /// The ticket of the one Kerberos account the task's connections name, for its process: krb5.conf and a ticket cache in a folder of their own on
    /// memory-backed storage, never the keytab. Two accounts (of different principals) are refused naming both, before a process exists.
    /// Design: docs/kerberos.md#the-ticket-of-a-task
    /// </summary>
    public async Task<IRunCredential?> CredentialAsync(TaskRef task, IReadOnlyDictionary<string, string> handles, CancellationToken ct)
    {
        var named = KerberosAccountsOf(handles);
        if (named.Count == 0) return null;
        if (kerberos is null)
            throw new SlotResolutionException($"The task {task} signs in with the Kerberos account '{named.Keys.First()}' ({string.Join(", ", named.First().Value)}), and this runner holds no Kerberos accounts.");
        try
        {
            if (named.Count > 1)
            {
                var principals = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var name in named.Keys)
                    principals[name] = (await kerberos.Accounts.GetAsync(name, ct).ConfigureAwait(false))?.Principal.ToUpperInvariant() ?? name;
                if (principals.Values.Distinct(StringComparer.Ordinal).Count() > 1)
                {
                    var listed = named.Select(n => $"'{n.Key}' ({principals[n.Key]}, for {string.Join(", ", n.Value)})").ToList();
                    throw new SlotResolutionException($"The task {task} would sign in to the domain as {string.Join(" and as ", listed)}. A task's process signs in as one Kerberos account: bind its slots to connections that name the same account, or split the task.");
                }
            }

            var ticket = await KerberosTicket.GetAsync(kerberos, named.Keys.First(), $"the task {task}", signIn, ct).ConfigureAwait(false);
            return new TicketCredential(ticket);
        }
        catch (Exception ex) when (ex is KerberosException or KeyNotFoundException or PlatformNotSupportedException or FormatException or IOException)
        {
            throw new SlotResolutionException($"The task {task} could not get the ticket of the Kerberos account '{named.Keys.First()}': {ex.Message}", ex);
        }
    }

    private sealed class TicketCredential(KerberosTicket ticket) : IRunCredential
    {
        public IReadOnlyDictionary<string, string> Environment => ticket.Environment;

        public TimeSpan RefreshEvery => KerberosTicket.RefreshEvery;

        public Task RefreshAsync(CancellationToken ct) => ticket.RefreshAsync(ct);

        public void Dispose() => ticket.Dispose();
    }

    public async Task<ConnectionGrant> ResolveAsync(string slot, string connection, string role, CancellationToken ct)
    {
        var definition = Definition(slot, connection);
        if (definition.KindName == ConnectionKinds.Http) return await ResolveHttpAsync(slot, connection, role, definition, ct).ConfigureAwait(false);
        if (definition.KindName != ConnectionKinds.Database)
            throw new SlotResolutionException($"The connection '{connection}' bound to the slot '{slot}' is of kind '{definition.KindName}', which a runner slot does not take (a database or an http connection).");
        var loginRole = role switch { "read" => LoginRole.Read, "write" => LoginRole.Write, _ => LoginRole.Default };
        if (loginRole == LoginRole.Write && definition.Access == AccessMode.Readonly)
            throw new SlotResolutionException($"A write login was asked for the slot '{slot}', and the connection '{connection}' it is bound to is read-only.");
        var spec = definition.LoginFor(loginRole);
        string? user = null, password = null, whole = null, token = null;
        var mode = spec?.Mode ?? AuthMode.None;
        if (spec is not null)
        {
            user = spec.User;
            password = await RevealAsync(slot, connection, spec.PasswordSecret, ct).ConfigureAwait(false);
            whole = await RevealAsync(slot, connection, spec.ConnectionStringSecret, ct).ConfigureAwait(false);
            token = await RevealAsync(slot, connection, spec.TokenSecret, ct).ConfigureAwait(false);
        }

        whole ??= spec is null ? await RevealAsync(slot, connection, definition.ConnectionStringSecret, ct).ConfigureAwait(false) : null;
        if (spec is null && whole is null && loginRole != LoginRole.Default)
            throw new SlotResolutionException($"The connection '{connection}' bound to the slot '{slot}' has no {role} login; a {role} request does not fall back to another role.");
        return new ConnectionGrant
        {
            Slot = slot,
            Connection = connection,
            Engine = definition.Engine,
            Role = role,
            Host = definition.Address?.Host,
            Port = definition.Address?.Port,
            Database = definition.Address?.Database,
            ConnectionString = definition.ConnectionString,
            ReadOnly = definition.Access == AccessMode.Readonly,
            AuthMode = mode.ToString().ToLowerInvariant(),
            User = user,
            Password = password,
            ConnectionStringSecret = whole,
            Token = token,
            KerberosAccount = spec?.KerberosAccount,
            Definition = catalog.Text(connection),   // plan 33 SC24: the task that opens the connection itself reads TLS and timeouts from it
        };
    }

    /// <summary>
    /// An http connection (a copy the console sent, plan 27a IX23): the address as the file says it (a template whose secret parts stay out of the grant) and the sign-in method, with every secret of it resolved <b>here</b>, in this runner's store. In the grant,
    /// <c>AuthMode</c> is the method (<c>api_key</c>, <c>basic</c>, <c>oauth2_client_credentials</c>, <c>client_certificate</c>, <c>none</c>), <c>Token</c> the API key or the client secret, <c>Password</c> the password of <c>basic</c>, <c>User</c> its user or the client id.
    /// A task that wants a ready client asks <see cref="OpenHttp"/>: <c>HttpConnections.Create</c> over this runner's secrets.
    /// </summary>
    private async Task<ConnectionGrant> ResolveHttpAsync(string slot, string connection, string role, ConnectionDefinition definition, CancellationToken ct)
    {
        var sign = definition.SignIn;
        var address = definition.Endpoint is { } endpoint && !EndpointTemplate.IsHidden(endpoint) && Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) ? uri : null;
        string? key = null, password = null;
        if (sign is not null)
        {
            key = await RevealAsync(slot, connection, sign.KeySecret ?? sign.ClientSecretSecret, ct).ConfigureAwait(false);
            password = await RevealAsync(slot, connection, sign.PasswordSecret, ct).ConfigureAwait(false);
            await RevealAsync(slot, connection, sign.CertificateSecret, ct).ConfigureAwait(false);
            await RevealAsync(slot, connection, sign.CertificatePasswordSecret, ct).ConfigureAwait(false);
        }

        // every reference of the definition, resolved here and handed over by the reference as written: the task signs in inside its own process (OAuth, a client certificate, an API key in a query) and the manifest and the log never see a value
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (_, reference) in ConnectionSecretReferences.Of(definition))
        {
            var parsed = SecretRef.TryParse(reference, out var r) ? r : null;
            if (parsed is null || await RevealAsync(slot, connection, reference, ct).ConfigureAwait(false) is not { } value) continue;
            values[parsed.ToString()] = value;
        }

        return new ConnectionGrant
        {
            Slot = slot,
            Connection = connection,
            Engine = ConnectionKinds.Http,
            Role = role,
            Host = address?.Host,
            Port = address is null ? null : address.Port,
            ConnectionString = address?.ToString(),
            ReadOnly = false,
            AuthMode = sign?.Method ?? "none",
            User = sign?.User ?? sign?.ClientId,
            Password = password,
            Token = key,
            KerberosAccount = sign?.KerberosAccount,
            HttpDefinition = catalog.Text(connection),
            HttpSecrets = values,
        };
    }

    /// <summary>A client of the http connection bound to a slot, made by <c>DbDataKit.Connections.Http</c> from the runner's copy of the definition and signed in as it says, over this runner's secrets. The caller disposes it.</summary>
    public HttpConnectionClient OpenHttp(string slot, string connection, HttpConnectionOptions? options = null)
    {
        var definition = Definition(slot, connection);
        if (definition.KindName != ConnectionKinds.Http) throw new SlotResolutionException($"The connection '{connection}' bound to the slot '{slot}' is of kind '{definition.KindName}', not http.");
        try { return HttpConnections.Create(definition, secrets, options); }
        catch (SecretNotFoundException ex) { throw new SlotResolutionException($"The login of the connection '{connection}' bound to the slot '{slot}' is not in this runner's secret store: {ex.Message}", ex); }
    }

    /// <summary>The secret references of the connection bound to a slot (a name the runner knows, from a file or a copy) and whether each resolves <b>on this runner</b>; the value is dropped at once. A name this runner does not know has none.</summary>
    public async Task<IReadOnlyList<SecretCheck>> CheckReferencesAsync(ConnectionDefinition definition, CancellationToken ct)
    {
        var list = new List<SecretCheck>();
        foreach (var (path, reference) in ConnectionSecretReferences.Of(definition))
        {
            try
            {
                using var value = await secrets.ResolveAsync(SecretRef.Parse(reference), ct).ConfigureAwait(false);
                list.Add(new SecretCheck(path, reference, true, null));
            }
            catch (SecretNotFoundException ex) { list.Add(new SecretCheck(path, reference, false, ex.Detail ?? $"The secret '{reference}' is not in this runner's secret store, the environment or the credentials directory. Set it on this runner's Packages page in the console, or with `dbdatakit-runner secret set <name>` on its machine.")); }
            catch (Exception ex) when (ex is ArgumentException or FormatException) { list.Add(new SecretCheck(path, reference, false, $"'{reference}' is not a secret reference this runner can parse.")); }
        }

        return list;
    }

    private ConnectionDefinition Definition(string slot, string connection)
    {
        try
        {
            return catalog.Find(connection) ?? throw new SlotResolutionException($"The slot '{slot}' is bound to the connection '{connection}', which this runner does not know (no connection/1 of that name).") { AboutConnection = true };
        }
        catch (InvalidDataException ex)
        {
            throw new SlotResolutionException($"The connection '{connection}' bound to the slot '{slot}' cannot be read: {ex.Message}", ex) { AboutConnection = true };
        }
    }

    /// <summary>
    /// The login of one role as Build reads it from <c>DBDATAKIT_BUILD_&lt;SLOT&gt;_READ|WRITE</c>: a whole connection string. A login kept as a whole string (<c>connection_string_secret</c>) is that string; a login
    /// of a user and a password (<c>password_secret</c>) is written into a connection string by the shared composer of the connection's engine, from the connection's address, TLS, timeouts and properties, with the user and
    /// the password last; a token login is the token. Null when the connection has no login for the role. The whole string is registered with the redactor beside the password.
    /// Design: DbDataRunner/README.md#a-build-login-from-a-connection-with-a-user-and-a-password
    /// </summary>
    private async Task<string?> BuildLoginAsync(string slot, string connection, LoginRole role, CancellationToken ct)
    {
        var definition = Definition(slot, connection);
        var spec = definition.LoginFor(role);
        if (spec is null) return role == LoginRole.Read ? null : await RevealAsync(slot, connection, definition.ConnectionStringSecret, ct).ConfigureAwait(false);
        if (spec.ConnectionStringSecret is { } whole) return await RevealAsync(slot, connection, whole, ct).ConfigureAwait(false);
        if (spec.PasswordSecret is { } reference) return await ComposedLoginAsync(slot, connection, definition, spec, role, reference, ct).ConfigureAwait(false);
        return await RevealAsync(slot, connection, spec.TokenSecret, ct).ConfigureAwait(false);
    }

    private async Task<string> ComposedLoginAsync(string slot, string connection, ConnectionDefinition definition, LoginSpec spec, LoginRole role, string reference, CancellationToken ct)
    {
        if (providers is null || !providers.TryGet(definition.Engine, out var provider))
            throw new SlotResolutionException($"The connection '{connection}' bound to the slot '{slot}' signs in with a user and a password, and this runner cannot write a connection string of the engine '{definition.Engine}' for Build. "
                + "Keep the login as a whole connection string (connection_string_secret) instead.") { AboutConnection = true };
        var password = await RevealAsync(slot, connection, reference, ct).ConfigureAwait(false) ?? "";
        using var login = new ResolvedLogin(role, AuthMode.Sql, SecretRef.Parse(reference).ToAuditString()) { UserName = spec.User, Password = SecretValue.From(password) };
        string text;
        try
        {
            text = provider.Composer.Compose(new ConnectionContext { Definition = definition, Login = login, Role = role });
        }
        catch (ConnectionPolicyException ex)
        {
            throw new SlotResolutionException($"The login of the connection '{connection}' bound to the slot '{slot}' cannot be written as a connection string: {ex.Message}", ex) { AboutConnection = true };
        }

        using (var whole = SecretValue.From(text)) redactor?.Register(whole);
        return text;
    }

    private async Task<string?> RevealAsync(string slot, string connection, string? reference, CancellationToken ct)
    {
        if (reference is null) return null;
        SecretRef parsed;
        try
        {
            parsed = SecretRef.Parse(reference);
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException)
        {
            throw new SlotResolutionException($"The login of the connection '{connection}' bound to the slot '{slot}' names a secret reference that does not parse: {ex.Message}", ex);
        }

        try
        {
            using var value = await secrets.ResolveAsync(parsed, ct).ConfigureAwait(false);
            redactor?.Register(value);
            return value.RevealString();
        }
        catch (SecretNotFoundException ex)
        {
            throw new SlotResolutionException($"The login of the connection '{connection}' bound to the slot '{slot}' is not in this runner's secret store: {ex.Message}", ex);
        }
    }
}

/// <summary>One secret reference of a connection and whether it resolves on this runner; <see cref="Problem"/> says what to do when it does not. Never a value.</summary>
public sealed record SecretCheck(string Path, string Reference, bool Resolves, string? Problem);
