using System.Runtime.CompilerServices;

// These types moved to DbDataKit.Jobs.Api, the contract package a job compiles against; the forwards let a package built against an
// older DbDataKit.Jobs find them there.
[assembly: TypeForwardedTo(typeof(DbDataKit.Jobs.IRun))]
[assembly: TypeForwardedTo(typeof(DbDataKit.Jobs.RunnerWorkItem))]
[assembly: TypeForwardedTo(typeof(DbDataKit.Jobs.WorkFinish))]
[assembly: TypeForwardedTo(typeof(DbDataKit.Jobs.WorkSubject))]
[assembly: TypeForwardedTo(typeof(DbDataKit.Jobs.WorkSnapshot))]
