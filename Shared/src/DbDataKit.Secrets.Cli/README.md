# DbDataKit.Secrets.Cli

The shared `secret` commands, framework-free. A product mounts them under its own `secret` noun:
`new SecretCli(resolver, store, admin, references, protect).Execute(args, console)` where `args` are the arguments after `secret`.
`IConsole` abstracts output, stdin and the hidden prompt (`SystemConsole` is the real one). `store` and `admin` are the
`EncryptedFileSecretStore` of `DbDataKit.Secrets.Store`; `references` gives `check` the references in the product's configuration;
`protect` is `DpapiProtector.ToInlineRef` on Windows and absent elsewhere.

**No command prints a secret's value, and none takes one on the command line.** A test runs every command with a sentinel as value and as passphrase and fails if it appears in anything written.

| Command | Behaviour |
|---|---|
| `set <name> [--stdin]` | the value from stdin (when redirected, or `--stdin`) or a hidden, confirmed prompt; a value in argv is a usage error (exit 2) |
| `list [prefix]` | names with when each was written and the key it uses (default prefix `dbdatakit:`) |
| `delete <name>` (`rm`) | delete |
| `check [ref...]` | resolves each reference given, or every one in the configuration; prints `ok` or `not found`, never a value; exits 1 if any does not resolve; DPAPI blobs are elided |
| `rotate-key` | a new data key, every value encrypted again under it, the old key deleted; an interrupted rotation is finished |
| `key-backup <file> [--passphrase-stdin]` | the store's data keys, each sealed under a passphrase (AES-256-GCM, PBKDF2-SHA256), to restore the key on a lost or new machine (plan 22a GP21, format `secret-key/1`); never put in git, keep the passphrase apart |
| `key-restore <file> [--activate] [--passphrase-stdin]` | reads a key backup into this machine's key ring under this machine's own key protection (a key DPAPI bound to another machine is re-keyed); a key the ring has is kept; a wrong passphrase or a changed file is refused before anything is stored |
| `rewrap-keys` | writes every key of the key ring again under the ring's current protection, so a ring wrapped with the host's key opens with the host's new master key; `dbdatakit key rotate` runs it in each service's container ([docs/host-service.md](../../../docs/host-service.md#rotating-the-master-key)) |
| `export <file> [--prefix p] [--passphrase-stdin]` | the secrets, encrypted under a passphrase (asked twice, hidden, or the first line of stdin), to move a server; the store's key is not in the file |
| `import <file> [--overwrite] [--passphrase-stdin]` | read such a file; names already there are kept unless `--overwrite` |
| `protect [--stdin]` | the inline, encrypted form of one value for a single field (Windows: `dpapi:`); prints that form, not the value |

Exit codes: 0 ok, 1 failed or something did not resolve, 2 usage. `set` strips exactly one trailing newline from stdin; other whitespace is kept.
`get --reveal` and `test` of earlier versions are gone (`check` replaces `test`).
