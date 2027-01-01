# DbDataKit.Connections.FlightSql

An Arrow Flight SQL client shaped as ADO.NET: `FlightSqlConnection`, `FlightSqlCommand`, `FlightSqlDataReader`, `FlightSqlParameter`.

- `FlightSqlSettings`: address (host and port, or `grpc://`, `grpc+tcp://`, `grpc+tls://`, `http(s)://`), authentication (none, basic through the Flight handshake, or a bearer token), certificate validation, call headers for a gateway's data source and result compression, and prepared or inline parameters.
- `FlightSqlFailureMapper` maps a gRPC status to the shared failure kinds (`IFailureMapper`).
- Inline parameters need the caller to say how a value is written as a literal in the engine behind the server (`Func<object?, string>`); prepared parameters bind Arrow values and never become SQL text.
- Prepared parameters go to the server in a `DoPut`, and the server's answer is read while the batch is written. A server that cannot bind
  values (some proxies) refuses the `DoPut` with `Unimplemented`, often before it has read the batch; the command then sends the values as
  literals, and every later command on that connection does so at once. Example: a proxy that refuses `DoPut` gets
  `SELECT * FROM orders WHERE customer = 'o''brien'` for `customer = @name`.
- The reader reads `DoGet` itself so LZ4 and Zstd batches decode. `FlightSqlDataReader.ReadBatchesAsync` hands the rows not read yet over as
  the server's own record batches, with `ArrowSchema` as their columns, for a caller that wants Arrow.
- `FlightSqlMetadataReader` makes the catalog calls (`GetCatalogs`, `GetDbSchemas`, `GetTables`, `GetPrimaryKeys`, `GetImportedKeys`,
  `GetSqlInfo`). A call the server does not offer returns null.
- `FlightSqlComposer.ReadEndpoint` reads the host and port of a login value, which the Runner checks against its outbound list.

A product turns its own connection settings into a `FlightSqlSettings`; nothing here knows about any product's configuration.

Where the line is (owner review 13b, A19): this is a query client. Build's login grammar (`ca_file`, `header.<name>`; the shared `FlightSqlLoginValue` reads it and refuses `token_env` and `token_command`, naming the option) is parsed in Build into a `FlightSqlSettings` (the settings carry the CA file and call headers), and the catalog calls (tables, columns, keys through Flight SQL's metadata calls) stay in the product that needs them, as in Sync's driver. A product adds its own sign-in forms in front of the settings; it does not add them here.
