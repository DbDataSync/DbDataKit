# DbDataKit.Testing.State.Core

The test state library without a test framework: each test gets a state database of its own on the run's engine, made, named, reached and dropped
here. An xunit v3 suite references `DbDataKit.Testing.State`, which adds the theory data. An xunit v2 suite (Sync, Build) references this package
directly. How to use both: [DbDataKit.Testing.State](../DbDataKit.Testing.State/README.md).
