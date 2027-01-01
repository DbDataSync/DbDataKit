using Xunit;

// One test at a time in this assembly — see DbDataKit.Sync.Drivers.Postgres.Tests/AssemblyInfo.cs's
// identical comment. This project's tests create/drop a database on the same real Postgres container.
[assembly: Xunit.v3.Parallelization(Mode = Xunit.Sdk.ParallelMode.None)]
