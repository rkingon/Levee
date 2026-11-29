// Levee's Vite plugin, copied into a web's ui/.levee by its build (nothing ships to npm). The web's vite.config.ts:
//
//   import tailwindcss from '@tailwindcss/vite';
//   import { defineConfig } from 'vite';
//   import levee from './.levee/vite.js';
//
//   export default defineConfig({ plugins: [levee(), tailwindcss()] });
//
// It sets where the web's entries are and where they're built and served (the host reads the same places), aliases
// 'levee' to the runtime, loads the elements of the app's shared Web projects the web references (as its build lists them
// in .levee/shared.json), and holds the web's scripts and theirs to Levee's rules, each failing with its LEVEE id and its Fix.
import { existsSync, readdirSync, readFileSync } from 'node:fs';
import { dirname, join, relative, resolve, sep } from 'node:path';
import { fileURLToPath } from 'node:url';
import { gzipSync } from 'node:zlib';
import { normalizePath, searchForWorkspaceRoot } from 'vite';
import { checkBudget, checkCssImport, checkModule, format, tagsIn } from './checks.js';

const here = dirname(fileURLToPath(import.meta.url));

/** Where the host links and serves them (Levee.Web's ViteLayout holds the same). */
const layout = { script: 'src/main.ts', styles: 'src/main.css', buildBase: '/dist/', devBase: '/_vite/' };

/** The shared projects' elements by tag, which the runtime's loader imports (runtime/virtual.d.ts). */
const sharedElements = 'virtual:levee/shared-elements';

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
  let shared = [];
  /** @type {string[]} */
  const problems = [];

  /** @type {import('vite').Plugin} */
  const config = {
    name: 'levee:config',
    config(user, { command }) {
      root = resolve(user.root ?? process.cwd());
      build = command === 'build';
      shared = sharedProjects(root);
      const webRoot = process.env.LEVEE_WEB_ROOT ?? resolve(root, '..', 'wwwroot');
      const port = Number(process.env.LEVEE_VITE_PORT) || undefined;
      if (!build) exitWithHost();
      return {
        base: build ? layout.buildBase : layout.devBase,
        resolve: { alias: [{ find: /^levee$/, replacement: join(here, 'runtime', 'index.ts') }] },
        server: { host: '127.0.0.1', port, strictPort: port !== undefined, fs: { allow: [searchForWorkspaceRoot(root), ...shared] } },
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

  /** @type {import('vite').Plugin} */
  const sharing = {
    name: 'levee:shared',
    resolveId(id) {
      return id === sharedElements ? `\0${sharedElements}` : null;
    },
    load(id) {
      if (id !== `\0${sharedElements}`) return null;
      const entries = shared
        .flatMap((project) => elementFiles(project))
        .map((file) => `  ${JSON.stringify(tagOf(file))}: () => import(${JSON.stringify(normalizePath(file))}).then((m) => m.default),`);
      return `export default {\n${entries.join('\n')}\n};\n`;
    },
    configureServer(server) {
      const dirs = shared.map((project) => join(project, 'ui', 'src', 'elements'));
      if (dirs.length === 0) return;
      // An element file added or removed changes what the loader knows, which only a reload of the page picks up.
      server.watcher.add(dirs);
      const changed = (file) => {
        if (!dirs.includes(dirname(file))) return;
        const listed = server.moduleGraph.getModuleById(`\0${sharedElements}`);
        if (listed !== undefined) server.moduleGraph.invalidateModule(listed);
        server.ws.send({ type: 'full-reload' });
      };
      server.watcher.on('add', changed);
      server.watcher.on('unlink', changed);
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
      if (importer === undefined || !/\.[cm]?[jt]s($|\?)/.test(importer) || !own(root, shared, importer)) return null;
      const problem = checkCssImport(source, importer);
      if (problem !== null) report(this, [problem]);
      return null;
    },
    transform(code, id) {
      const file = id.split('?')[0];
      if (!/\.[cm]?[jt]s$/.test(file) || file.endsWith('.d.ts') || !own(root, shared, file)) return null;
      const elements = uis(root, shared).map((ui) => join(ui, 'src', 'elements') + sep).find((dir) => file.startsWith(dir));
      const element = elements !== undefined && !file.slice(elements.length).includes(sep) ? file.slice(elements.length).replace(/\.[cm]?[jt]s$/, '') : null;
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
          tag: c.facadeModuleId && /[\\/]elements[\\/][a-z0-9-]+\.ts$/.test(c.facadeModuleId) ? tagOf(c.facadeModuleId) : null,
        }));
      const found = checkBudget(chunks, pages(root, shared), budget);
      if (found.length > 0) this.error(found.map(format).join('\n'));
    },
  };

  return [config, sharing, rules, size];
}

const tagOf = (file) => file.replace(/^.*[\\/]|\.ts$/g, '');

/** The app's shared Web projects this web references, as its build wrote them: none before its first build, or outside one. */
function sharedProjects(root) {
  const listed = join(root, '.levee', 'shared.json');
  if (!existsSync(listed)) return [];
  const { projects } = JSON.parse(readFileSync(listed, 'utf8'));
  return Array.isArray(projects) ? projects.map((project) => resolve(project)) : [];
}

/** The web's Vite project and each shared project's ui, whose src the rules hold. */
const uis = (root, shared) => [root, ...shared.map((project) => join(project, 'ui'))];

/** A Web project's element files, ui/src/elements/<tag>.ts, in a stable order. */
function elementFiles(project) {
  const dir = join(project, 'ui', 'src', 'elements');
  if (!existsSync(dir)) return [];
  return readdirSync(dir)
    .filter((name) => /^[a-z][a-z0-9]*(-[a-z0-9]+)+\.ts$/.test(name))
    .sort()
    .map((name) => join(dir, name));
}

/** The web's own scripts and its shared projects': under a src of theirs, never packages or Levee's runtime. */
function own(root, shared, file) {
  return uis(root, shared).some((ui) => {
    const path = relative(ui, file);
    return path.startsWith(`src${sep}`) && !path.split(sep).includes('node_modules');
  });
}

/**
 * Each page's tags: a component's own markup's and its layout's. A layout (a component with @Body, or the root with <html>)
 * is on every page, so its tags are added to each, and so are a shared project's, whose components any page may show.
 */
function pages(root, shared) {
  const markup = razor(resolve(root, '..'));
  const everywhere = [
    ...markup.filter((m) => /@Body\b|<html[\s>]/.test(m.text)).flatMap((m) => tagsIn(m.text)),
    ...shared.flatMap((project) => razor(project)).flatMap((m) => tagsIn(m.text)),
  ];
  return markup.filter((m) => /^@page\b/m.test(m.text)).map((m) => ({ file: m.file, tags: [...new Set([...tagsIn(m.text), ...everywhere])] }));
}

/** A project's .razor files and their text. */
function razor(project) {
  const files = [];
  const read = (dir) => {
    for (const entry of readdirSync(dir, { withFileTypes: true })) {
      if (['bin', 'obj', 'node_modules', 'ui', 'wwwroot'].includes(entry.name) || entry.name.startsWith('.')) continue;
      const path = join(dir, entry.name);
      if (entry.isDirectory()) read(path);
      else if (entry.name.endsWith('.razor')) files.push(path);
    }
  };
  if (existsSync(project)) read(project);
  return files.map((file) => ({ file: relative(process.cwd(), file), text: readFileSync(file, 'utf8') }));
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
