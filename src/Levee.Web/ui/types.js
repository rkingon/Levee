// A web's TypeScript checked by its dotnet build and its publish (Levee.Web.targets), with the web's own TypeScript:
// tsc --noEmit -p ui/tsconfig.json, each error said as MSBuild reads one, its file's path whole.
//   node types.js <ui>   exits 1 with errors; 3 when it can't run, saying why and the fix; 4 when no package is installed
import { spawnSync } from 'node:child_process';
import { existsSync, readFileSync, realpathSync } from 'node:fs';
import { createRequire } from 'node:module';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

/** A package's manifest as the web's own code would import it: from ui/ up through each node_modules. */
function installed(ui, name) {
  try {
    return createRequire(join(ui, 'package.json')).resolve(`${name}/package.json`);
  } catch {
    return null;
  }
}

/** tsc's script in the web's TypeScript, or null where the web has none installed. */
export function tsc(ui) {
  const manifest = installed(resolve(ui), 'typescript');
  if (manifest === null) return null;
  const bin = JSON.parse(readFileSync(manifest, 'utf8')).bin;
  return join(dirname(manifest), typeof bin === 'string' ? bin : (bin?.tsc ?? 'bin/tsc'));
}

/**
 * tsc's errors (`--pretty false`) as MSBuild's: `file(line,col): error TSnnnn: message`, the file resolved from where tsc
 * ran, a message tsc continues on indented lines joined onto one, and an error with no file said at the tsconfig.
 */
export function errors(output, ui, tsconfig) {
  const found = [];
  for (const line of output.split(/\r?\n/)) {
    const at = /^(.+?)\((\d+),(\d+)\): error (TS\d+): (.*)$/.exec(line);
    const nowhere = /^error (TS\d+): (.*)$/.exec(line);
    if (at !== null) found.push(`${resolve(ui, at[1])}(${at[2]},${at[3]}): error ${at[4]}: ${at[5]}`);
    else if (nowhere !== null) found.push(`${tsconfig}: error ${nowhere[1]}: ${nowhere[2]}`);
    else if (/^\s+\S/.test(line) && found.length > 0) found[found.length - 1] += ` ${line.trim()}`;
  }
  return found;
}

/** @returns {{ exit: number, said: string[] }} */
export function checkTypes(ui) {
  ui = resolve(ui);
  const tsconfig = join(ui, 'tsconfig.json');
  const script = tsc(ui);
  if (script === null) {
    return installed(ui, 'vite') === null
      ? { exit: 4, said: ["its packages aren't installed"] }
      : { exit: 3, said: [`its packages have no TypeScript. Fix: add it to ui/package.json's devDependencies (pnpm add -D typescript in ui/) and commit the lockfile.`] };
  }
  if (!existsSync(tsconfig)) {
    return { exit: 3, said: [`it has no ui/tsconfig.json. Fix: write one beside its vite.config.ts: { "extends": "./.levee/tsconfig.base.json", "include": ["src"] }.`] };
  }
  const ran = spawnSync(process.execPath, [script, '--noEmit', '-p', tsconfig, '--pretty', 'false'], { cwd: ui, encoding: 'utf8' });
  if (ran.error !== undefined) return { exit: 2, said: [ran.error.message] };
  if (ran.status === 0) return { exit: 0, said: [] };
  const found = errors(`${ran.stdout}\n${ran.stderr}`, ui, tsconfig);
  return found.length > 0 ? { exit: 1, said: found } : { exit: 2, said: [`tsc exited ${ran.status}: ${`${ran.stdout}${ran.stderr}`.trim()}`] };
}

// Node names this module by its real path, a script's argument by the path it was given (/var is /private/var on macOS).
if (process.argv[1] !== undefined && realpathSync(process.argv[1]) === fileURLToPath(import.meta.url)) {
  const ui = process.argv[2];
  if (ui === undefined) {
    console.error('Usage: node types.js <ui>');
    process.exit(2);
  }
  const { exit, said } = checkTypes(ui);
  for (const line of said) console.log(line);
  process.exit(exit);
}
