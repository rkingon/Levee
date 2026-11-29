// Levee's Vite plugin, copied into a web's ui/.levee by its build (nothing ships to npm). The web's vite.config.ts:
//
//   import tailwindcss from '@tailwindcss/vite';
//   import { defineConfig } from 'vite';
//   import levee from './.levee/vite.js';
//
//   export default defineConfig({ plugins: [levee(), tailwindcss()] });
//
// It sets where the web's entries are and where they're built and served (the host reads the same places), aliases
// 'levee' to the runtime, and holds the web's scripts to Levee's rules, each failing with its LEVEE id and its Fix.
import { existsSync, readdirSync, readFileSync } from 'node:fs';
import { dirname, join, relative, resolve, sep } from 'node:path';
import { fileURLToPath } from 'node:url';
import { gzipSync } from 'node:zlib';
import { checkBudget, checkCssImport, checkModule, format, tagsIn } from './checks.js';

const here = dirname(fileURLToPath(import.meta.url));

/** Where the host links and serves them (Levee.Web's ViteLayout holds the same). */
const layout = { script: 'src/main.ts', styles: 'src/main.css', buildBase: '/dist/', devBase: '/_vite/' };

/**
 * @param {{ scriptBudget?: number }} [options] `scriptBudget`: the most script, in KB gzipped, one page may load (its
 * entry and the elements its tags load), 40 unless the web says otherwise.
 * @returns {import('vite').Plugin[]}
 */
export default function levee(options = {}) {
  const budget = options.scriptBudget ?? 40;
  let root = process.cwd();
  let build = false;
  /** @type {string[]} */
  const problems = [];

  /** @type {import('vite').Plugin} */
  const config = {
    name: 'levee:config',
    config(user, { command }) {
      root = resolve(user.root ?? process.cwd());
      build = command === 'build';
      const webRoot = process.env.LEVEE_WEB_ROOT ?? resolve(root, '..', 'wwwroot');
      const port = Number(process.env.LEVEE_VITE_PORT) || undefined;
      if (!build) exitWithHost();
      return {
        base: build ? layout.buildBase : layout.devBase,
        resolve: { alias: [{ find: /^levee$/, replacement: join(here, 'runtime', 'index.ts') }] },
        server: { host: '127.0.0.1', port, strictPort: port !== undefined },
        build: {
          outDir: join(webRoot, layout.buildBase.replaceAll('/', '')),
          emptyOutDir: true,
          manifest: true,
          rolldownOptions: {
            // The stylesheet is an entry of its own, so the head links it: CSS a script imports paints late.
            input: [resolve(root, layout.script), resolve(root, layout.styles)],
            // htmx carries an eval it reaches only with allowEval, which the runtime turns off.
            checks: { eval: false },
          },
        },
      };
    },
  };

  const report = (context, found) => {
    if (found.length === 0) return;
    const said = found.map((p) => format({ ...p, file: relative(process.cwd(), p.file) || p.file }));
    if (build) problems.push(...said);
    else context.error(said.join('\n'));
  };

  /** @type {import('vite').Plugin} */
  const rules = {
    name: 'levee:rules',
    enforce: 'pre',
    resolveId(source, importer) {
      if (importer === undefined || !/\.[cm]?[jt]s($|\?)/.test(importer) || !own(root, importer)) return null;
      const problem = checkCssImport(source, importer);
      if (problem !== null) report(this, [problem]);
      return null;
    },
    transform(code, id) {
      const file = id.split('?')[0];
      if (!/\.[cm]?[jt]s$/.test(file) || file.endsWith('.d.ts') || !own(root, file)) return null;
      const elements = join(root, 'src', 'elements') + sep;
      const element = file.startsWith(elements) && !file.slice(elements.length).includes(sep) ? file.slice(elements.length).replace(/\.[cm]?[jt]s$/, '') : null;
      report(this, checkModule(code, file, { entry: file === resolve(root, layout.script), element }));
      return null;
    },
    buildEnd() {
      if (problems.length > 0) this.error(`Levee's rules refuse ${problems.length} thing${problems.length === 1 ? '' : 's'} in this web's scripts:\n${problems.join('\n')}`);
    },
  };

  /** @type {import('vite').Plugin} */
  const size = {
    name: 'levee:budget',
    apply: 'build',
    generateBundle(_, bundle) {
      const chunks = Object.values(bundle)
        .filter((c) => c.type === 'chunk')
        .map((c) => ({
          fileName: c.fileName,
          size: gzipSync(c.code).length,
          imports: c.imports,
          entry: c.isEntry && c.facadeModuleId === resolve(root, layout.script),
          tag: c.facadeModuleId && /[\\/]elements[\\/][a-z0-9-]+\.ts$/.test(c.facadeModuleId) ? c.facadeModuleId.replace(/^.*[\\/]|\.ts$/g, '') : null,
        }));
      const found = checkBudget(chunks, pages(root), budget);
      if (found.length > 0) this.error(found.map(format).join('\n'));
    },
  };

  return [config, rules, size];
}

/** The web's own scripts: under the Vite project's src, never its packages or Levee's runtime. */
function own(root, file) {
  const path = relative(root, file);
  return path.startsWith(`src${sep}`) && !path.split(sep).includes('node_modules');
}

/**
 * Each page's tags: a component's own markup's and its layout's. A layout (a component with @Body, or the root with <html>)
 * is on every page, so its tags are added to each.
 */
function pages(root) {
  const web = resolve(root, '..');
  const files = [];
  const read = (dir) => {
    for (const entry of readdirSync(dir, { withFileTypes: true })) {
      if (['bin', 'obj', 'node_modules', 'ui', 'wwwroot'].includes(entry.name) || entry.name.startsWith('.')) continue;
      const path = join(dir, entry.name);
      if (entry.isDirectory()) read(path);
      else if (entry.name.endsWith('.razor')) files.push(path);
    }
  };
  if (existsSync(web)) read(web);
  const markup = files.map((file) => ({ file: relative(process.cwd(), file), text: readFileSync(file, 'utf8') }));
  const layouts = markup.filter((m) => /@Body\b|<html[\s>]/.test(m.text)).flatMap((m) => tagsIn(m.text));
  return markup.filter((m) => /^@page\b/m.test(m.text)).map((m) => ({ file: m.file, tags: [...new Set([...tagsIn(m.text), ...layouts])] }));
}

/** Started by the host (LEVEE_HOST_PID): Vite exits when the host does, however it died, so none is left behind. */
function exitWithHost() {
  const host = Number(process.env.LEVEE_HOST_PID);
  if (!host) return;
  setInterval(() => {
    try {
      process.kill(host, 0);
    } catch {
      process.exit(0);
    }
  }, 1000).unref();
}
