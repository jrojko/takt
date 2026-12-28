import assert from "node:assert/strict";
import { test } from "node:test";
import { instancesOf, TaktAutomationClient, PendingBuildSources, resultOf } from "../../src/mosaic/automation";


test('rejects non-absolute executable paths', () => {
  assert.throws(() => new TaktAutomationClient({ executable: 'TaktAutomation.exe' }), /absolute/);
});

test('preserves structured failed builds and errors other than unsupported', async () => {
  const c: any = new TaktAutomationClient({ executable: process.execPath });
  const failed = { schemaVersion: 1, ok: false, command: 'build', result: { outcome: 'rejected', reason: 'hostVeto' }, error: null };
  c.run = async () => failed;
  assert.deepEqual(await c.build(), failed);
  const ambiguous = { ...failed, result: null, error: { name: 'InstanceAmbiguous', message: 'Select an instance' } };
  c.run = async () => ambiguous;
  assert.deepEqual(await c.build(), ambiguous);
  const unsupported = { ...failed, result: null, error: { name: 'Unsupported', message: 'This Mosaic profile lacks simulator support' } };
  c.run = async () => unsupported;
  assert.deepEqual(await c.simulatorStatus({ instance: 'abc' }), unsupported);
});

test('pre-aborted calls do not execute a process', async () => {
  const c: any = new TaktAutomationClient({ executable: process.execPath });
  await assert.rejects(() => c.build({ signal: AbortSignal.abort() }), { kind: 'aborted' });
});

test('commands preserve selectors and multiple changed-file arguments', async () => {
  const c: any = new TaktAutomationClient({ executable: process.execPath });
  const seen: string[][] = [];
  c.run = async (args: string[]) => { seen.push(args); return { schemaVersion: 1, ok: true, command: 'build', result: {}, error: null }; };
  await c.build({ group: 'C:\\work\\K_group.mpr', instance: 'abc', changedFiles: ['a.st', 'b.st'] });
  assert.deepEqual(seen[0], ['--json', 'build', '--changed', 'a.st', '--changed', 'b.st', '--instance', 'abc', '--group', 'C:\\work\\K_group.mpr']);
});


test('a guarded build keeps both the selected group and project even when an instance was selected', async () => {
  const c: any = new TaktAutomationClient({ executable: process.execPath });
  const expected = { groupPath: 'C:\\my project\\group.mpr', projectName: 'A' };
  const seen: string[][] = [];
  c.run = async (args: string[]) => { seen.push(args); return { ok: false, error: { name: 'StaleProject', message: 'B' } }; };
  const response = await c.build({ expected, instance: 'abc', changedFiles: ['a.st'] });
  assert.equal(response.error.name, 'StaleProject');
  assert.deepEqual(seen, [['--json', 'build', 'for', expected.groupPath, 'A', '--changed', 'a.st', '--instance', 'abc']]);
});

test('retry failed builds with saved files; success clears only the captured revisions in this project', () => {
  const pending = new PendingBuildSources();
  const sources = new Set(['a', 'b']);
  pending.save('a', 'A.st');
  pending.save('b', 'B.st');
  pending.save('c', 'C.st');
  for (const outcome of ['compileFailed', 'rejected']) {
    const batch = pending.capture(sources);
    assert.deepEqual(batch.changedFiles, ['A.st', 'B.st']);
    batch.finish(outcome);
  }
  const retry = pending.capture(sources);
  assert.deepEqual(retry.changedFiles, ['A.st', 'B.st']);
  pending.save('a', 'A.st');
  retry.finish('succeeded');
  assert.deepEqual(pending.capture(sources).changedFiles, ['A.st']);
  assert.deepEqual(pending.capture(new Set(['c'])).changedFiles, ['C.st']);
});

test('instances result of the v1 CLI is checked', () => {
  const item = { instanceId: 'a', pid: 1, capabilities: ['build', 'project'], project: null };
  const env = (result: unknown): any => ({ schemaVersion: 1, ok: true, command: 'instances', result, error: null });
  assert.deepEqual(instancesOf(env({ instances: [item] })), [item]);
  assert.deepEqual(instancesOf(env({ instances: [] })), []);
  assert.throws(() => instancesOf(env({ instances: [{ pid: 1 }] })), /Unexpected/);
  assert.throws(() => instancesOf({ ...env(null), ok: false, error: { name: 'InternalError', message: 'x' } }), { message: 'x' });
});

test('start and simulator commands use the published CLI selectors and explicit deployment options', async () => {
  const client: any = new TaktAutomationClient({ executable: process.execPath });
  const seen: string[][] = [];
  client.run = async (args: string[]) => { seen.push(args); return { schemaVersion: 1, ok: true, command: args[1], result: {}, error: null }; };
  await client.start({ mosaic: 'C:\\Mosaic 2026.1\\Application', group: 'C:\\Demo\\Simulation.mpr', project: 'Simulation', dismissStartupDialogs: true });
  await client.simulatorStatus({ instance: 'abc' });
  await client.simulatorConnect({ instance: 'abc' });
  await client.simulatorDeploy('fresh-build', { instance: 'abc' });
  assert.deepEqual(seen, [
    ['--json', 'start', '--mosaic', 'C:\\Mosaic 2026.1\\Application', '--project', 'Simulation', '--dismiss-startup-dialogs', '--group', 'C:\\Demo\\Simulation.mpr'],
    ['--json', 'simulator', 'status', '--instance', 'abc'],
    ['--json', 'simulator', 'connect', '--instance', 'abc'],
    ['--json', 'simulator', 'deploy', 'fresh-build', '--restart', 'cold', '--method', 'standard', '--if-program-name-differs', 'replace', '--instance', 'abc'],
  ]);
});

test('opens the requested project on startup and targets editor restoration', async () => {
  const client: any = new TaktAutomationClient({ executable: process.execPath });
  const seen: string[][] = [];
  client.run = async (args: string[]) => { seen.push(args); return { schemaVersion: 1, ok: true, command: args[1], result: {}, error: null }; };
  const selection = { instance: 'abc' };
  await client.start({ mosaic: 'C:\\Mosaic', group: 'C:\\Demo\\Simulation.mpr', project: 'Simulation', dismissStartupDialogs: true, monitor: 'secondary' });
  await client.projectOpen('C:\\Demo\\Simulation.mpr', 'Simulation', selection);
  await client.simulatorConnect(selection);
  await client.simulatorDeploy('fresh-build', selection);
  await client.editorWindow();
  await client.returnToEditor({ window: '123456', pid: 42 }, { instance: 'abc' });
  assert.deepEqual(seen, [
    ['--json', 'start', '--mosaic', 'C:\\Mosaic', '--project', 'Simulation', '--dismiss-startup-dialogs', '--monitor', 'secondary', '--group', 'C:\\Demo\\Simulation.mpr'],
    ['--json', 'project', 'open', 'C:\\Demo\\Simulation.mpr', '--project', 'Simulation', '--instance', 'abc'],
    ['--json', 'simulator', 'connect', '--instance', 'abc'],
    ['--json', 'simulator', 'deploy', 'fresh-build', '--restart', 'cold', '--method', 'standard', '--if-program-name-differs', 'replace', '--instance', 'abc'],
    ['--json', 'editor', 'current'],
    ['--json', 'editor', 'restore', '--editor-window', '123456', '--editor-pid', '42', '--instance', 'abc'],
  ]);
});

test('an upload names the build, the address, the restart and the method; another program is replaced only on request', async () => {
  const client: any = new TaktAutomationClient({ executable: process.execPath });
  const seen: string[][] = [];
  client.run = async (args: string[]) => { seen.push(args); return { ok: true, result: {}, error: null }; };
  await client.plcDeploy('b1', '192.0.2.22:61682', 'warm', false, { instance: 'abc' });
  await client.plcDeploy('b1', '192.0.2.22:61682', 'cold', true, { instance: 'abc' });
  await client.simulatorHalt({ instance: 'abc' });
  await client.simulatorRun('none', { instance: 'abc' });
  assert.deepEqual(seen, [
    ['--json', 'plc', 'deploy', 'b1', '--target-address', '192.0.2.22:61682', '--restart', 'warm', '--method', 'standard', '--instance', 'abc'],
    ['--json', 'plc', 'deploy', 'b1', '--target-address', '192.0.2.22:61682', '--restart', 'cold', '--method', 'standard', '--if-program-name-differs', 'replace', '--instance', 'abc'],
    ['--json', 'simulator', 'halt', '--instance', 'abc'],
    ['--json', 'simulator', 'run', '--restart', 'none', '--instance', 'abc'],
  ]);
});

test('a failure keeps the message of TaktAutomation and its envelope', () => {
  const envelope: any = { ok: false, command: 'x', result: { operationId: 'op' }, error: { name: 'Timeout', message: 'Čekání skončilo.' } };
  assert.throws(() => resultOf(envelope), (error: any) => error.message === 'Čekání skončilo.' && error.envelope === envelope);
});
