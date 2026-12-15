using DbDataKit.Hosting.Certificates;

namespace DbDataGateway.Server.Tls;

/// <summary>
/// The shared protected password file with the format identifiers the Gateway wrote when it kept the certificate's password beside the PFX: read once,
/// when that file is moved into the secret store (<see cref="CertificateProvider.CreateSetup"/>). See <see cref="DbDataKit.Hosting.Certificates.ProtectedPasswordFile"/>.
/// </summary>
public sealed class ProtectedPasswordFile(string path, IReadOnlyList<string> identities)
    : DbDataKit.Hosting.Certificates.ProtectedPasswordFile(path, identities, "dbdatagateway-secret-v1", "DbDataGateway.Tls.PfxPassword.v1");
