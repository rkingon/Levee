// A web's packages as the app installs them, for Levee.Web's publish target, which has no walk up a directory tree of its
// own: the manager its lockfile names and where it installs, and Vite's script once it has. The host's PackageManager
// (src/Levee.Web/Vite/PackageManager.cs) answers the same, held to it by PackageManagerTests.
//   node packages.js manager <ui>   prints name|root|lockfile|locked
//   node packages.js vite <ui>      prints vite.js's path, or exits 1
import { existsSync, readdirSync, realpathSync } from 'node:fs';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

const lockfiles = [
  ['pnpm-lock.yaml', 'pnpm'],
  ['package-lock.json', 'npm'],
  ['yarn.lock', 'yarn'],
];

const hasSolution = (dir) => {
  try {
    return readdirSync(dir).some((file) => file.endsWith('.slnx') || file.endsWith('.sln'));
  } catch {
    return false;
  }
};

/**
 * The nearest lockfile from ui up to the app's root (the directory with its solution); a pnpm workspace with no lockfile
 * yet is pnpm's at its root, and nothing at all pnpm's in ui.
 * @returns {{ name: string, root: string, lockfile: string, locked: boolean }}
 */
export function packageManager(ui) {
  for (let dir = resolve(ui); ; dir = dirname(dir)) {
    for (const [file, name] of lockfiles) {
      if (existsSync(join(dir, file))) return { name, root: dir, lockfile: file, locked: true };
    }
    if (existsSync(join(dir, 'pnpm-workspace.yaml'))) return { name: 'pnpm', root: dir, lockfile: 'pnpm-lock.yaml', locked: false };
    if (hasSolution(dir) || dirname(dir) === dir) break;
  }
  return { name: 'pnpm', root: resolve(ui), lockfile: 'pnpm-lock.yaml', locked: false };
}

/** Vite's script from ui: its own node_modules first (pnpm links each package's there), then up to where it was installed. */
export function vite(ui) {
  const root = packageManager(ui).root;
  for (let dir = resolve(ui); ; dir = dirname(dir)) {
    const script = join(dir, 'node_modules', 'vite', 'bin', 'vite.js');
    if (existsSync(script)) return script;
    if (dir === root || dirname(dir) === dir) return null;
  }
}

// Node names this module by its real path, a script's argument by the path it was given (/var is /private/var on macOS).
if (process.argv[1] !== undefined && realpathSync(process.argv[1]) === fileURLToPath(import.meta.url)) {
  const [what, ui] = process.argv.slice(2);
  if (what === 'manager') {
    const found = packageManager(ui);
    console.log([found.name, found.root, found.lockfile, found.locked].join('|'));
  } else if (what === 'vite') {
    const found = vite(ui);
    if (found === null) process.exit(1);
    console.log(found);
  } else {
    console.error('Usage: node packages.js manager|vite <ui>');
    process.exit(2);
  }
}
