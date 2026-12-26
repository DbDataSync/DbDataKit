# One Windows sign-in through the host service's front, with the credentials the process has (run it as an ordinary domain user on dc1, or with
# Invoke-AsDomainUser.ps1 of the ssas_client role). It writes what it got to C:\ctr8\signin.out; the front's name is the first line of the script.
$ErrorActionPreference = 'Continue'
$o = 'C:\ctr8\signin.out'
Remove-Item $o -ErrorAction SilentlyContinue
function Say($t) { Add-Content $o $t }
[Net.ServicePointManager]::ServerCertificateValidationCallback = { $true }
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
$url = 'https://srv1.lab.test:7820/-/identity/upstream/windows'
$jar = New-Object Net.CookieContainer
$req = [Net.HttpWebRequest]::Create($url)
$req.UseDefaultCredentials = $true
$req.CookieContainer = $jar
$req.AllowAutoRedirect = $true
$req.UserAgent = 'lab-check'
try {
  $r = $req.GetResponse()
  Say "status $([int]$r.StatusCode) final=$($r.ResponseUri) authenticated=$($r.IsAuthenticated) mutual=$($r.IsMutuallyAuthenticated)"
  $sr = New-Object IO.StreamReader($r.GetResponseStream()); Say ($sr.ReadToEnd()); $sr.Close()
  Say "cookies: $(($jar.GetCookies($r.ResponseUri) | % { $_.Name }) -join ',')"
} catch {
  Say "ERROR $($_.Exception.Message)"
  if ($_.Exception.Response) { $x=$_.Exception.Response; Say "status $([int]$x.StatusCode)"; $sr = New-Object IO.StreamReader($x.GetResponseStream()); Say ($sr.ReadToEnd()) }
}
Say '--- klist'; Say ((klist) -join "`n")
