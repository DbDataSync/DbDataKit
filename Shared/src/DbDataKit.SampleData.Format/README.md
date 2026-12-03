# DbDataKit.SampleData.Format

The table file of sample data and seeds, read without an engine. `DbDataKit.SampleData` describes the file
(its README, "Table files") and loads it into DuckDB.

This library holds:

- `TableFile.Read(text, file, diagnostics)` and `TableFile.Parse(text, file)`: the reader. Each problem is a diagnostic at its line.
- `TableFile.Shape(name, model)`: the table shape the file fills, from a model or from the file's typed `columns`.
- `TableShape` and `ColumnShape`: a table's columns, their DuckDB types and its key.
- `SampleDataException`: the error of sample data, with the file and the line in its message.

It references `DbDataKit.Config.Yaml` alone. It does not open a database or a file. A library that must not reach a data source reads table
files here: the semantic layer reads the table block of an ad hoc table with it and checks each value against its column's type in its own code.
