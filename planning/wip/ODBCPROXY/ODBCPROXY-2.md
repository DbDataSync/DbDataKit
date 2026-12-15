# ODBCPROXY-2 work in progress

Built so far: the proxy's two programs in the service table (ports 7880-7884 and 7885-7889, spare now 7890-7899), the product folder
DbDataOdbcProxy/ (project files, settings, server host started), FileServerSettings for joined consoles without a state database.

Not built yet: the command line, the service registration, the console's join products, the Scoop hooks, the CI job, docs.

Choices (to resolve before ready):
- two services of the same code, the variant from the process bitness (dbdatakit-proxy-x64 in a 64-bit process).
- no state database: paired consoles in server.yaml, joined consoles in server-settings.json.
- the management API listens on every address (the console is on another machine): proposal.
- a firewall rule scoped to the service at install: proposal.
