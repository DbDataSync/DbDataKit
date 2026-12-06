# The spike's settings. Fill in the test domain's part before .\spike.ps1 install; with -NoDomain it may stay empty. A check whose server is left
# empty is skipped and says so. No password goes in this file: spike.ps1 run asks for the service account's password when it needs it.
@{
    # The machine
    SessionMemoryMB       = 4096        # the wslc session's memory, shared by every container (S12 fills it on purpose)
    SessionCpus           = 2
    DownloadMB            = 1024        # the size of S17's download through the front and directly
    HostLoopbackName      = 'spike-host' # the name containers use for the Windows host's loopback
    CertificateThumbprint = ''          # a certificate in LocalMachine\My for the front's HTTPS port; empty: install makes a self-signed one

    # The ports; change one only if something else on the machine uses it
    Ports                 = @{ FrontHttp = 18480; FrontHttps = 18443; Control = 18481; HostLoopback = 18482; ServiceAHttp = 18490; ServiceAH2c = 18491; ServiceANegotiate = 18492; ServiceBHttp = 18493 }

    # The test domain
    Domain                = ''          # the domain's DNS name, such as 'test.example.com'
    Realm                 = ''          # the Kerberos realm; empty: the domain in capitals
    ServiceAccount        = ''          # the service account's sAMAccountName, such as 'svc-dbdatakit' (its AES keys enabled: msDS-SupportedEncryptionTypes = 24)
    ServiceAccountKvno    = 0           # its key version number; 0: read with kvno (needs the SPN below)
    SpnHost               = ''          # the host name of the SPN HTTP/<SpnHost> registered on the service account (setspn -S HTTP/<SpnHost> <account>)
    Salt                  = ''          # empty: the realm in capitals followed by the account name, as Active Directory makes it
    SecondMachine         = ''          # the second machine's name, for the record

    # The optional servers, each signed in to with the service account's ticket
    SqlServer             = ''          # host or host,port of a SQL Server with a login for the service account
    PostgresHost          = ''          # a PostgreSQL with GSSAPI
    PostgresDatabase      = 'postgres'
    PostgresUser          = ''          # the PostgreSQL role the service account maps to; empty: the account name
    IisUrl                = ''          # an address on an IIS site with Windows authentication, such as 'http://web.test.example.com/'
    LdapUser              = ''          # the account whose groups LDAP is asked for; empty: the service account

    # SSAS through an ODBC driver on this machine, read from a container through host loopback (S22); empty: skipped
    OdbcConnectionString  = ''          # such as 'Driver={<the driver's name>};Server=ssas.test.example.com;...'
    SsasMdx               = ''          # an MDX query, such as 'SELECT [Measures].DefaultMember ON 0 FROM [Model]'
    SsasDax               = ''          # a DAX query, such as 'EVALUATE ROW("x", 1)'
    SsasDmv               = 'SELECT * FROM $SYSTEM.DISCOVER_SESSIONS'
}
