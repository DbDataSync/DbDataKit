// Starts or stops wslc-watch.ps1 (action.yml says why it is a node action).
const fs = require('fs');
const path = require('path');
const { execFileSync } = require('child_process');

const folder = 'C:\\wslc-watch';
const tokenFolder = 'C:\\wslc-watch-token';
const script = path.join(process.env.GITHUB_WORKSPACE, 'Shared', 'tests', 'DbDataKit.Sandbox.WslcProbe', 'wslc-watch.ps1');

if ((process.env.INPUT_STOP || 'false') === 'true') {
  execFileSync('pwsh', ['-NoProfile', '-NonInteractive', '-File', script, '-Mode', 'stop', '-Out', folder], { stdio: 'inherit' });
} else {
  fs.mkdirSync(tokenFolder, { recursive: true });
  const tokenFile = path.join(tokenFolder, 'runtime.json');
  fs.writeFileSync(tokenFile, JSON.stringify({
    token: process.env.ACTIONS_RUNTIME_TOKEN,
    resultsUrl: process.env.ACTIONS_RESULTS_URL,
    attempt: process.env.GITHUB_RUN_ATTEMPT || '1',
  }));
  // only Administrators and SYSTEM read the token's folder
  execFileSync('icacls', [tokenFolder, '/inheritance:r', '/grant:r', '*S-1-5-32-544:(OI)(CI)F', '*S-1-5-18:(OI)(CI)F'], { stdio: 'inherit' });
  execFileSync('pwsh', ['-NoProfile', '-NonInteractive', '-File', script, '-Mode', 'start', '-Out', folder, '-TokenFile', tokenFile], { stdio: 'inherit' });
}
