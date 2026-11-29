import assert from 'node:assert/strict';
import { existsSync, mkdtempSync, readFileSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { after, describe, it } from 'node:test';
import { build } from 'vite';
import levee from '../vite.js';

const fixtures = join(dirname(fileURLToPath(import.meta.url)), 'fixtures');
const outputs = [];
after(() => outputs.forEach((dir) => rmSync(dir, { recursive: true, force: true })));

async function built(fixture) {
  const webRoot = mkdtempSync(join(tmpdir(), 'levee-vite-'));
  outputs.push(webRoot);
  process.env.LEVEE_WEB_ROOT = webRoot;
  try {
    await build({ root: join(fixtures, fixture, 'ui'), configFile: false, logLevel: 'silent', plugins: [levee()] });
  } finally {
    delete process.env.LEVEE_WEB_ROOT;
  }
  return join(webRoot, 'dist');
}

describe('levee()', () => {
  it('builds the entries the host links, an element as a chunk of its own', async () => {
    const dist = await built('good');
    const manifest = JSON.parse(readFileSync(join(dist, '.vite', 'manifest.json'), 'utf8'));
    assert.ok(manifest['src/main.ts']?.isEntry);
    assert.ok(manifest['src/main.css']?.file.endsWith('.css'));
    assert.ok(manifest['src/elements/x-hello.ts']?.isDynamicEntry, 'an element loads when its tag shows, never with the entry');
    assert.ok(!(manifest['src/main.ts'].imports ?? []).includes('src/elements/x-hello.ts'));
    assert.ok(existsSync(join(dist, manifest['src/main.ts'].file)));
  });

  it("fails the build with every rule a web's scripts break, as MSBuild reads them", async () => {
    await assert.rejects(built('bad'), (error) => {
      assert.match(error.message, /x-bad\.ts\(3,1\): error LEVEE028: /);
      assert.match(error.message, /x-bad\.ts\(3,1\): error LEVEE033: /);
      assert.match(error.message, /x-bad\.ts\(7,5\): error LEVEE031: /);
      return true;
    });
  });
});
