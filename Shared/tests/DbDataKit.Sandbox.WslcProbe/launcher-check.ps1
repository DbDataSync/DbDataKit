# Checks the sandbox launcher on wslc on this machine, run as an administrator:
#   1. builds our runtime image (dist/images/Dockerfile.runtime) with the wslc command and saves it to a file;
#   2. runs the launcher as this account on a pipe of its own (wslc-probe launcher): isolation, the time limit, an image that runs as root refused;
#   3. installs dbdatakit-sandbox as the Windows service DbDataSandbox under NT SERVICE\DbDataSandbox, gives it the image as a file in its images
#      folder, starts it and sends it the same runs through its pipe (wslc-probe client);
#   4. with -RunnerTests, runs the Runner's test of a task written for hosted connections in that service's wslc container: the task reaches its
#      slot through the Runner over the launcher's relay, and has no network, no login and no file outside its folders (SandboxedTaskTests).
# Each run writes <Root>\out\<mode>-<account>.txt; the script prints every file and fails when a check did not pass. It removes the service and
# the launcher's folder when it ends. Every command it runs has a time limit (wslc-host.ps1), and it prints what the host's virtual machines
# hold before and after the checks.
param(
    [Parameter(Mandatory)] [string] $Probe,       # the published wslc-probe.exe
    [Parameter(Mandatory)] [string] $Launcher,    # the published dbdatakit-sandbox.exe (Windows build)
    [Parameter(Mandatory)] [string] $Dockerfile,  # dist/images/Dockerfile.runtime
    [string] $RunnerTests,                          # the built DbDataKit.Runner.Execution.Tests.exe; step 4 runs only with it
    [string] $RunnerTestArguments = '',             # the job's retry and report options, given to that suite
    [string] $Root = 'C:\wslcprobe'
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'wslc-host.ps1')
$wslc = (Get-Command wslc).Source
$failures = [System.Collections.Generic.List[string]]::new()
$image = 'dbdatakit-sandbox-dotnet:ci'
$imageFile = Join-Path $Root 'dotnet.tar'
$launcherRoot = Join-Path $env:ProgramData 'DbDataKit\sandbox'
New-Item -ItemType Directory -Force (Join-Path $Root 'out') | Out-Null

function Show([string] $file) {
    if (Test-Path $file) { "--- $file"; Get-Content $file } else { "--- ${file}: not written" }
}

function Passed([string] $file) {
    (Test-Path $file) -and ((Get-Content $file | Where-Object { $_ -like 'result: *' } | Select-Object -Last 1) -eq 'result: pass')
}

Show-WslcHost 'before the launcher checks'
try {
    "== 1. Build our runtime image with wslc and save it"
    # the Dockerfile reads no file of its folder: it is built alone, as Dockerfile in a folder of its own
    $context = Join-Path $Root 'runtime-image'
    New-Item -ItemType Directory -Force $context | Out-Null
    Copy-Item $Dockerfile (Join-Path $context 'Dockerfile')
    $code = Invoke-Bounded 'wslc build' $wslc @('build', '-t', $image, $context) 600
    if ($code) { throw "wslc build failed ($code)" }
    $code = Invoke-Bounded 'wslc save' $wslc @('save', '-o', $imageFile, $image) 300
    if ($code) { [void](Invoke-Bounded 'wslc save --help' $wslc @('save', '--help') 60); throw "wslc save failed ($code)" }
    "saved $imageFile, $((Get-Item $imageFile).Length) bytes"

    "== 2. The launcher as $env:USERNAME on a pipe of its own"
    [void](Invoke-Bounded 'the probe as the launcher' $Probe @('launcher', $Root, $image, $imageFile) 420)
    $file = Join-Path $Root "out\launcher-$env:USERNAME.txt"
    Show $file
    if (-not (Passed $file)) { $failures.Add('the launcher as this account') }

    "== 3. The launcher as the Windows service DbDataSandbox"
    $settings = Join-Path $launcherRoot 'sandbox.yaml'
    $code = Invoke-Bounded 'dbdatakit-sandbox install' $Launcher @('install', '--serve', "$env:COMPUTERNAME\$env:USERNAME", '--settings', $settings, '--to', (Join-Path $Root 'program')) 120
    if ($code) { throw "dbdatakit-sandbox install failed ($code)" }
    # no runtime image for wslc is published yet: the check gives the service its runtime and the image as a file
    Add-Content $settings "runtimes:`n  dotnet: $image"
    New-Item -ItemType Directory -Force (Join-Path $launcherRoot 'images') | Out-Null
    Copy-Item $imageFile (Join-Path $launcherRoot 'images\dotnet.tar')
    Get-Content $settings
    sc.exe qc DbDataSandbox
    $since = Get-Date
    sc.exe start DbDataSandbox | Out-Host
    $deadline = (Get-Date).AddSeconds(600)
    while (-not (Test-Path '\\.\pipe\dbdatakit-sandbox') -and (Get-Date) -lt $deadline) {
        if ((Get-Service DbDataSandbox).Status -eq 'Stopped') { break }
        Start-Sleep -Seconds 3
    }
    sc.exe queryex DbDataSandbox
    [void](Invoke-Bounded 'the probe as a client of the service' $Probe @('client', $Root, $launcherRoot) 420)
    $file = Join-Path $Root "out\client-$env:USERNAME.txt"
    Show $file
    if (-not (Passed $file)) {
        $failures.Add('the launcher as the Windows service under NT SERVICE\DbDataSandbox')
        "--- application events since $since"
        Get-WinEvent -FilterHashtable @{ LogName = 'Application'; StartTime = $since } -ErrorAction SilentlyContinue |
            Select-Object -First 30 | ForEach-Object { "$($_.TimeCreated) $($_.ProviderName) $($_.Id) $(if ($_.Message) { $_.Message } else { ($_.Properties | ForEach-Object { $_.Value }) -join ' | ' })" }
    }

    if ($RunnerTests) {
        "== 4. A Runner's hosted task in the service's wslc container"
        $env:DBDATAKIT_TEST_SANDBOX_PIPE = 'dbdatakit-sandbox'
        $env:DBDATAKIT_TEST_SANDBOX_ROOT = $launcherRoot
        $since = Get-Date
        $code = Invoke-Bounded "the Runner's hosted task test" $RunnerTests (@('--filter-method', '*In_the_launchers_container_a_hosted_task*') + @($RunnerTestArguments -split ' ' | Where-Object { $_ })) 900
        if ($code) {
            $failures.Add("a Runner's hosted task in the service's wslc container (exit $code)")
            "--- application events since $since"
            Get-WinEvent -FilterHashtable @{ LogName = 'Application'; StartTime = $since } -ErrorAction SilentlyContinue |
                Select-Object -First 30 | ForEach-Object { "$($_.TimeCreated) $($_.ProviderName) $($_.Id) $(if ($_.Message) { $_.Message } else { ($_.Properties | ForEach-Object { $_.Value }) -join ' | ' })" }
        }
    }
}
finally {
    # the service ends its wslc session when it stops; a session whose end does not return keeps it from stopping, so its process is ended
    # after 90 s and the host's state says what was left
    $service = Get-Service DbDataSandbox -ErrorAction SilentlyContinue
    if ($service) {
        sc.exe stop DbDataSandbox 2>&1 | Out-Null
        try { $service.WaitForStatus('Stopped', [TimeSpan]::FromSeconds(90)) }
        catch {
            $process = (Get-CimInstance Win32_Service -Filter "Name='DbDataSandbox'" -ErrorAction SilentlyContinue).ProcessId
            "the service DbDataSandbox did not stop within 90 s; its process $process is ended"
            if ($process) { Stop-Process -Id $process -Force -ErrorAction SilentlyContinue }
        }
        sc.exe delete DbDataSandbox 2>&1 | Out-Null
    }
    Show-WslcHost 'after the launcher checks'
}

if ($failures.Count) { "Failed: $($failures -join '; ')"; exit 1 }
"Every check passed"
