# Runs the semantic suite's published test program against the lab's Analysis Services as the server administrator user: Invoke-AsDomainUser.ps1 starts
# it with that user's credentials for the network, so Analysis Services sees LAB\<user> and Kerberos is used. The suite fails instead of skipping its
# Analysis Services tests (DBDATAKIT_TEST_REQUIRE_SSAS). Ends with the suite's own summary line; the log and the TRX file stay in <SuiteDir>\results.
param(
    [Parameter(Mandatory = $true)] [string] $User,
    [Parameter(Mandatory = $true)] [string] $Password,
    [Parameter(Mandatory = $true)] [string] $Domain,
    [Parameter(Mandatory = $true)] [string] $Server,
    [string] $SuiteDir = 'C:\lab\ssas-suite',
    [string] $Dir = 'C:\lab\ssas',
    [int] $TimeoutSeconds = 3000
)
$ErrorActionPreference = 'Stop'
. (Join-Path $Dir 'Invoke-AsDomainUser.ps1')

$results = Join-Path $SuiteDir 'results'
Remove-Item $results -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Path $results -Force | Out-Null
$log = Join-Path $results 'suite.log'

# The settings the suite reads are plain names, no secret: the connection string has no catalog, and the suite deploys the model itself.
$command = 'cmd.exe /c "set DBDATAKIT_TEST_SSAS=Data Source={0}&& set DBDATAKIT_TEST_REQUIRE_SSAS=true&& DbDataKit.Semantic.Tests.exe --report-xunit-trx --report-xunit-trx-filename ssas.trx --retry-failed-tests 1 --retry-failed-tests-max-tests 20 --results-directory results > results\suite.log 2>&1"' -f $Server
$code = Invoke-AsDomainUser -User $User -Domain $Domain -Password $Password -CommandLine $command -WorkingDirectory $SuiteDir -TimeoutSeconds $TimeoutSeconds
$summary = Get-Content $log -ErrorAction SilentlyContinue | Select-String -Pattern 'Test run summary|total:|failed:|succeeded:|skipped:|duration:' | ForEach-Object { $_.Line.Trim() }
$tail = (Get-Content $log -Tail 25 -ErrorAction SilentlyContinue) -join "`n"
if ($code -ne 0) { throw "The suite ended with exit code $code.`n$tail" }
$Ansible.Result = @{ exit_code = $code; summary = ($summary -join "`n") }
$Ansible.Changed = $false
