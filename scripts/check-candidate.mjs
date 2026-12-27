// Start only the default, disabled candidate on loopback. No external configuration.
import { createServer } from 'node:net';
import { spawn } from 'node:child_process';
import { once } from 'node:events';
import { tmpdir } from 'node:os';
import { mkdtemp, rm, readFile } from 'node:fs/promises';
import { resolve } from 'node:path';
import { setTimeout as sleep } from 'node:timers/promises';
import assert from 'node:assert/strict';

const dir = resolve(process.argv[2] || 'candidate');
const expected = process.argv[3];
assert.match(expected ?? '', /^[0-9a-f]{40}$/);
assert.equal((await readFile(resolve(dir, 'revision.txt'), 'utf8')).trim(), expected);
const index = await readFile(resolve(dir, 'web/index.html'), 'utf8');
assert.match(index, /<script[^>]+src="\/assets\//);
const settings = JSON.parse(await readFile(resolve(dir, 'host/appsettings.json'), 'utf8'));
assert.equal(settings.Features.Capabilities.DeviceCommunication, false);
assert.ok(!settings.Wes.Identity?.Enabled);
const windows = process.platform === 'win32';
const mode = windows ? 'Production' : 'Testing';
const env = { ASPNETCORE_ENVIRONMENT: mode, DOTNET_ENVIRONMENT: mode };
for (const key of ['PATH', 'SystemRoot', 'TEMP', 'TMP', 'HOME', 'USERPROFILE', 'DOTNET_ROOT']) {
  if (process.env[key]) env[key] = process.env[key];
}
const probe = createServer();
probe.listen(0, '127.0.0.1');
await once(probe, 'listening');
const base = 'http://127.0.0.1:' + probe.address().port;
await new Promise((done) => probe.close(done));
const scratch = await mkdtemp(resolve(tmpdir(), 'wes-check-'));
if (windows) env.Wes__Identity__KeyRingPath = scratch;
else env.HOME = scratch;
const host = spawn('dotnet', ['Wes.Host.dll', '--urls', base], {
  cwd: resolve(dir, 'host'), env, stdio: ['ignore', 'inherit', 'inherit']
});
const stopped = once(host, 'exit');
try {
  for (let attempt = 0; attempt < 90; attempt++) {
    assert.equal(host.signalCode, null);
    assert.equal(host.exitCode, null, 'Host exited unexpectedly');
    const response = await fetch(base + '/health/live', {signal: AbortSignal.timeout(2000)}).catch(() => null);
    if (response?.status === 200) break;
    if (attempt === 89) throw new Error('Host liveness failed');
    await sleep(500);
  }
  const ready = await fetch(base + '/health/ready', {signal: AbortSignal.timeout(10000)});
  assert.equal(ready.status, 503, 'Reassess the readiness contract before enabling deployments');
  assert.equal(host.exitCode, null);
  console.log('Candidate smoke passed. Live 200, readiness 503. Deployment blocked.');
} finally {
  host.kill();
  await stopped;
  await rm(scratch, { recursive: true, force: true });
}
