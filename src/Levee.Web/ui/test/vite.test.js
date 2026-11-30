import assert from 'node:assert/strict';
import { existsSync, mkdirSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { after, describe, it } from 'node:test';
import { build } from 'vite';
import levee from '../vite.js';

const fixtures = join(dirname(fileURLToPath(import.meta.url)), 'fixtures');
const outputs = [];
after(() => outputs.forEach((dir) => rmSync(dir, { recursive: true, force: true })));

/** @param {string[]} [shared] the shared Web projects the web's build lists in .levee/shared.json, relative to the fixture */
async function built(fixture, web = '.', shared = []) {
  const webRoot = mkdtempSync(join(tmpdir(), 'levee-vite-'));
  outputs.push(webRoot);
  const root = join(fixtures, fixture, web, 'ui');
  const levees = join(root, '.levee');
  if (shared.length > 0) {
    mkdirSync(levees, { recursive: true });
    writeFileSync(join(levees, 'shared.json'), JSON.stringify({ projects: shared.map((project) => join(fixtures, fixture, project)) }));
  }
  process.env.LEVEE_WEB_ROOT = webRoot;
  try {
    await build({ root, configFile: false, logLevel: 'silent', plugins: [levee()] });
  } finally {
    delete process.env.LEVEE_WEB_ROOT;
    rmSync(levees, { recursive: true, force: true });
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

  it("builds a shared Web project's element as a chunk of its own, loaded by its tag", async () => {
    const dist = await built('shared', 'App.Site', ['App.Web']);
    const manifest = JSON.parse(readFileSync(join(dist, '.vite', 'manifest.json'), 'utf8'));
    const [key, element] = Object.entries(manifest).find(([name]) => name.endsWith('App.Web/ui/src/elements/acme-time.ts')) ?? [];
    assert.ok(element?.isDynamicEntry, `the shared element is a chunk the loader imports, never the entry's: ${Object.keys(manifest).join(', ')}`);
    assert.ok(!(manifest['src/main.ts'].imports ?? []).includes(key));
  });

  it('loads a tag two shared Web projects define from the first, as the build types it', async () => {
    const app = mkdtempSync(join(tmpdir(), 'levee-shared-'));
    outputs.push(app);
    const ui = join(app, 'Web', 'ui');
    mkdirSync(join(ui, '.levee'), { recursive: true });
    const projects = ['SharedA', 'SharedB'].map((name) => join(app, name));
    for (const project of projects) {
      mkdirSync(join(project, 'ui', 'src', 'elements'), { recursive: true });
      writeFileSync(join(project, 'ui', 'src', 'elements', 'x-time.ts'), 'export default class XTime {}\n');
    }
    writeFileSync(join(ui, '.levee', 'shared.json'), JSON.stringify({ projects }));
    const [config, sharing] = levee();
    config.config({ root: ui }, { command: 'build' });
    const listed = sharing.load('\0virtual:levee/shared-elements');
    assert.equal(listed.match(/"x-time"/g)?.length, 1, listed);
    assert.ok(listed.includes('SharedA/ui/src/elements/x-time.ts'), listed);
  });

  it("holds a shared Web project's elements to the rules", async () => {
    await assert.rejects(built('shared-bad', 'App.Site', ['App.Web']), (error) => {
      assert.match(error.message, /acme-bad\.ts\(3,1\): error LEVEE028: /);
      return true;
    });
  });
});
