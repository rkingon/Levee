import assert from 'node:assert/strict';
import { cpSync, mkdirSync, mkdtempSync, rmSync, symlinkSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { after, describe, it } from 'node:test';
import { checkTypes, errors } from '../types.js';

const here = dirname(fileURLToPath(import.meta.url));
const levee = dirname(here);
const made = [];
after(() => made.forEach((dir) => rmSync(dir, { recursive: true, force: true })));

/** A web's ui/ with Levee's .levee as its build copies it in (declaring no element), these packages' node_modules, and its own files. */
function ui(files, { packages = true } = {}) {
  const dir = join(mkdtempSync(join(tmpdir(), 'levee-types-')), 'ui');
  made.push(dirname(dir));
  mkdirSync(join(dir, '.levee'), { recursive: true });
  cpSync(join(levee, 'runtime'), join(dir, '.levee', 'runtime'), { recursive: true });
  cpSync(join(levee, 'tsconfig.base.json'), join(dir, '.levee', 'tsconfig.base.json'));
  writeFileSync(join(dir, '.levee', 'elements.d.ts'), 'export {};\n');
  if (packages) symlinkSync(join(levee, 'node_modules'), join(dir, 'node_modules'), 'junction');
  writeFileSync(join(dir, 'package.json'), '{ "type": "module" }');
  for (const [path, text] of Object.entries(files)) {
    mkdirSync(dirname(join(dir, path)), { recursive: true });
    writeFileSync(join(dir, path), text);
  }
  return dir;
}

const tsconfig = '{ "extends": "./.levee/tsconfig.base.json", "include": ["src"] }';

/** What Levee's generator writes for a web with one HxEvent<Saved>("note-saved"). */
const events = `export {};
interface LeveeWebEvents {
  'note-saved': CustomEvent<{ readonly title: string }>;
}
declare global {
  interface DocumentEventMap extends LeveeWebEvents {}
  interface HTMLElementEventMap extends LeveeWebEvents {}
}
`;

const element = (member) => `import { LeveeElement } from 'levee';

export default class XSaved extends LeveeElement {
  protected connected(): void {
    this.on(document, 'note-saved', (event) => {
      this.textContent = event.detail.${member};
    });
  }
}
`;

describe("checkTypes: a web's TypeScript, as its dotnet build and publish hold it", () => {
  it('passes a listener that reads what the event carries', () =>
    assert.deepEqual(checkTypes(ui({ 'tsconfig.json': tsconfig, '.levee/events.d.ts': events, 'src/elements/x-saved.ts': element('title') })), { exit: 0, said: [] }));

  it("refuses a member the event's detail doesn't have, at its file and line, as MSBuild reads an error", () => {
    const dir = ui({ 'tsconfig.json': tsconfig, '.levee/events.d.ts': events, 'src/elements/x-saved.ts': element('titel') });
    const { exit, said } = checkTypes(dir);
    assert.equal(exit, 1);
    assert.equal(said.length, 1);
    assert.equal(said[0], `${join(dir, 'src', 'elements', 'x-saved.ts')}(6,39): error TS2551: Property 'titel' does not exist on type '{ readonly title: string; }'. Did you mean 'title'?`);
  });

  it("says it didn't run, and the fix, for a web with no tsconfig.json", () => {
    const { exit, said } = checkTypes(ui({ '.levee/events.d.ts': events }));
    assert.equal(exit, 3);
    assert.match(said[0], /^it has no ui\/tsconfig\.json\. Fix: /);
  });

  it('is quiet before the packages are installed, which the script rules already say', () =>
    assert.equal(checkTypes(ui({ 'tsconfig.json': tsconfig }, { packages: false })).exit, 4));

  it("joins a message tsc continues on another line, and places one with no file at the tsconfig", () =>
    assert.deepEqual(
      errors("src/a.ts(1,7): error TS2322: Type 'string' is not assignable to type 'number'.\n  Its detail.\nerror TS18003: No inputs were found.\n", '/w/ui', '/w/ui/tsconfig.json'),
      ["/w/ui/src/a.ts(1,7): error TS2322: Type 'string' is not assignable to type 'number'. Its detail.", '/w/ui/tsconfig.json: error TS18003: No inputs were found.'],
    ));
});
