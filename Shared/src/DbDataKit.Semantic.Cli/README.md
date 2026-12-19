# DbDataKit.Semantic.Cli

The `semantic` noun of a command line (J15): written once, mounted by a product with the way it connects.

```
semantic describe <model>
semantic query   <model> (--sql "..." | --request '{...}') [--max-rows N]
semantic explain <model> (--sql "..." | --request '{...}')
semantic members <model> <attribute> [--search TEXT] [--limit N]
```

Each verb sends one statement to the model's source (semantic SQL, or a request of kind `describe`, `query`, `explain` or `members`) through an `ISemanticSession`, which the product opens from its own connection options (`SemanticConnect`). The server runs the statement as the caller, so the caller's access is all there is; the verbs add nothing to it.

Every verb answers the same document in `--format json`: `model`, `columns` (name, type), `rows`, `row_count`, `truncated` and the server's `notes` (`qis.status` and the like). The `data` schema is closed, so an agent can rely on it.

The credential is asked for when a verb runs (`SemanticCredential`): with `--user`, the password of that user; without it, a personal access token
or an access token of the identity home. At a terminal the prompt hides what is typed (the suite's one prompt, `HiddenInput` in `DbDataKit.Cli`);
otherwise the verb reads one line of standard input, so a script pipes the credential in. It is never an argument, an environment variable or a
setting. A verb is refused, naming the variable, while `DBDATAKIT_GATEWAY_PASSWORD` or `DBDATAKIT_GATEWAY_TOKEN` is set, so a credential left in an
environment is never read. Example: `pass show gateway-token | dbdatakit-gateway semantic describe sales --address https://gateway.example.com:7821`
runs as the person the token names; with `DBDATAKIT_GATEWAY_TOKEN` still exported it answers "The environment variable DBDATAKIT_GATEWAY_TOKEN is no
longer read: ...", and nothing is sent.
