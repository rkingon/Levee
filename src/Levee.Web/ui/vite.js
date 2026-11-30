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
import { dirname, join, relative, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import { gzipSync } from 'node:zlib';
import { normalizePath, searchForWorkspaceRoot } from 'vite';
import { checkBudget, checkCssImport, checkModule, format, own, pageTags, scriptOf, sharedProjects, uis } from './checks.js';

const here = dirname(fileURLToPath(import.meta.url));

/** Where the host links and serves them (Levee.Web's ViteLayout holds the same). */
const layout = { script: 'src/main.ts', styles: 'src/main.css', buildBase: '/dist/', devBase: '/_vite/' };

/** The shared projects' elements by tag, which the runtime's loader imports (runtime/virtual.d.ts). */
const sharedElements = 'virtual:levee/shared-elements';

/**
 * @param {{ scriptBudget?: number }} [options] `scriptBudget`: the most script, in KB gzipped, one page may load (its
 * entry and the elements its tags load, through its layouts, components, and fragments fetched or pushed), 40 unless the
 * web says otherwise.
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
      // A tag two shared projects define is the first one's, as the build types it (ui/.levee/elements.d.ts).
      const first = new Map();
      for (const file of shared.flatMap((project) => elementFiles(project))) if (!first.has(tagOf(file))) first.set(tagOf(file), file);
      const entries = [...first].map(([tag, file]) => `  ${JSON.stringify(tag)}: () => import(${JSON.stringify(normalizePath(file))}).then((m) => m.default),`);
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
      report(this, checkModule(code, file, scriptOf(root, shared, file)));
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

/** A Web project's element files, ui/src/elements/<tag>.ts, in a stable order. */
function elementFiles(project) {
  const dir = join(project, 'ui', 'src', 'elements');
  if (!existsSync(dir)) return [];
  return readdirSync(dir)
    .filter((name) => /^[a-z][a-z0-9]*(-[a-z0-9]+)+\.ts$/.test(name))
    .sort()
    .map((name) => join(dir, name));
}

/** Each page's tags, through its layouts, the components it renders and the fragments it loads or its stream sends it. */
function pages(root, shared) {
  const [web, ...theirs] = [resolve(root, '..'), ...shared].map(sources);
  return pageTags(web.razor, theirs.flatMap((project) => project.razor), [web, ...theirs].flatMap((project) => project.code));
}

/** A project's .razor files, each with its code-behind's text (X.razor.cs), where a fragment's URL may be made; and its C#. */
function sources(project) {
  const razor = [];
  const code = [];
  const read = (dir) => {
    for (const entry of readdirSync(dir, { withFileTypes: true })) {
      if (['bin', 'obj', 'node_modules', 'ui', 'wwwroot'].includes(entry.name) || entry.name.startsWith('.')) continue;
      const path = join(dir, entry.name);
      if (entry.isDirectory()) read(path);
      else if (entry.name.endsWith('.razor')) razor.push(path);
      else if (entry.name.endsWith('.cs')) code.push(path);
    }
  };
  if (existsSync(project)) read(project);
  const text = (file) => readFileSync(file, 'utf8');
  return {
    razor: razor.map((file) => ({ file: relative(process.cwd(), file), text: text(file) + (existsSync(`${file}.cs`) ? `\n${text(`${file}.cs`)}` : '') })),
    code: code.map((file) => ({ file: relative(process.cwd(), file), text: text(file) })),
  };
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
