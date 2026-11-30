import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import { copyFileSync, mkdirSync, mkdtempSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { after, describe, it } from 'node:test';
import { checkWeb, format, rules } from '../checks.js';

const here = dirname(fileURLToPath(import.meta.url));
const fixtures = join(here, 'fixtures');
const made = [];
after(() => made.forEach((dir) => rmSync(dir, { recursive: true, force: true })));

/** A web of its own files, in a directory of its own: { 'ui/src/main.ts': '...' }. */
function web(files) {
  const dir = mkdtempSync(join(tmpdir(), 'levee-check-'));
  made.push(dir);
  for (const [path, text] of Object.entries(files)) {
    mkdirSync(dirname(join(dir, path)), { recursive: true });
    writeFileSync(join(dir, path), text);
  }
  return dir;
}

const ids = (problems) => problems.map((p) => rules[p.rule].id).sort();

describe("checkWeb: a web's scripts without a bundle, as dotnet build holds them", () => {
  it('passes a web that keeps the rules', () => assert.deepEqual(checkWeb(join(fixtures, 'good', 'ui')), []));

  it('raises what vite build does, at the file where it is, said from the project', () => {
    const problems = checkWeb(join(fixtures, 'bad', 'ui'));
    assert.deepEqual(ids(problems), ['LEVEE028', 'LEVEE031', 'LEVEE033']);
    assert.ok(problems.every((p) => p.file === join(fixtures, 'bad', 'ui', 'src', 'elements', 'x-bad.ts')));
    assert.match(format(problems[0]), /x-bad\.ts\(\d+,\d+\): error LEVEE0\d\d: ui\/src\/elements\/x-bad\.ts /);
  });

  it("holds the shared Web projects the web's build lists", () => {
    const dir = web({ 'App.Site/ui/src/main.ts': `import 'levee';\n` });
    mkdirSync(join(dir, 'App.Site', 'ui', '.levee'), { recursive: true });
    writeFileSync(join(dir, 'App.Site', 'ui', '.levee', 'shared.json'), JSON.stringify({ projects: [join(fixtures, 'shared-bad', 'App.Web')] }));
    const problems = checkWeb(join(dir, 'App.Site', 'ui'));
    assert.deepEqual(ids(problems), ['LEVEE028', 'LEVEE033']);
    assert.match(format(problems[0]), /acme-bad\.ts\(3,1\): error LEVEE028: \.\.\/\.\.\/.*App\.Web\/ui\/src\/elements\/acme-bad\.ts /);
  });

  it('raises a stylesheet a script imports, which no bundler resolves here', () =>
    assert.deepEqual(ids(checkWeb(join(web({ 'ui/src/lib/money.ts': `import './money.css';\nexport const a = 1;\n` }), 'ui'))), ['LEVEE026']));

  it('holds an element file to its shape', () =>
    assert.deepEqual(ids(checkWeb(join(web({ 'ui/src/elements/x-money.ts': `export const a = 1;\n` }), 'ui'))), ['LEVEE030']));

  it("leaves packages, declarations and tests alone", () =>
    assert.deepEqual(
      checkWeb(join(web({
        'ui/src/main.ts': `import 'levee';\n`,
        'ui/src/node_modules/chart/index.js': `document.body.append(document.createElement('canvas')); fetch('/a');\n`,
        'ui/node_modules/chart/index.js': `fetch('/a');\n`,
        'ui/src/types.d.ts': `declare const a: number;\n`,
        'ui/src/elements/x-money.test.ts': `fetch('/a');\n`,
      }), 'ui')),
      [],
    ));
});

describe('check.js', () => {
  const copied = () => {
    const dir = web({ 'ui/src/lib/a.ts': `export const a = 1;\n` });
    const levee = join(dir, 'ui', '.levee');
    mkdirSync(levee);
    for (const file of ['check.js', 'checks.js', 'rules.json']) copyFileSync(join(here, '..', file), join(levee, file));
    return dir;
  };

  it("says the rules didn't run when there's no Vite to parse with, exiting 3", () => {
    const dir = copied();
    const ran = spawnSync(process.execPath, [join(dir, 'ui', '.levee', 'check.js'), join(dir, 'ui')], { encoding: 'utf8' });
    assert.equal(ran.status, 3, ran.stdout + ran.stderr);
    assert.match(ran.stdout, /packages aren't installed/);
  });

  it('prints each problem as MSBuild reads an error, exiting 1', () => {
    const ran = spawnSync(process.execPath, [join(here, '..', 'check.js'), join(fixtures, 'bad', 'ui')], { encoding: 'utf8' });
    assert.equal(ran.status, 1, ran.stdout + ran.stderr);
    assert.equal(ran.stdout.trim().split('\n').filter((line) => /^\/.*x-bad\.ts\(\d+,\d+\): error LEVEE0\d\d: /.test(line) || /^[A-Z]:\\/.test(line)).length, 3);
  });

  it('exits 0 for a web that keeps the rules', () =>
    assert.equal(spawnSync(process.execPath, [join(here, '..', 'check.js'), join(fixtures, 'good', 'ui')]).status, 0));
});
