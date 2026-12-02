# The sandbox launcher's .NET runtime image for wslc on Windows. wslc cannot set a container's account, so the image sets it: every run starts as
# the unprivileged account 65534 ("nobody"), never as root. The base is the image the Linux launcher runs, pinned by the same digest
# (DbDataSandbox/src/DbDataSandbox/runtimes.yaml), and it sets no entry point, so a request's command is the program that runs.
# Design: docs/sandbox.md#windows-wslc
FROM mcr.microsoft.com/dotnet/runtime:10.0@sha256:0a0e20d12b84b081fb737fddb92d8d205edce9ac2dc62796d2aab30f03804498
USER 65534:65534
