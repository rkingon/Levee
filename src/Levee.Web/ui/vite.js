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
// in .levee/shared.json), holds the web's scripts and theirs to Levee's rules, each failing with its LEVEE id and its Fix,
// and builds the images beside their components (.levee/images.json) into the variants <Picture> renders.
import { createReadStream, existsSync, readdirSync, readFileSync } from 'node:fs';
import { createRequire } from 'node:module';
import { basename, dirname, extname, join, relative, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import { gzipSync } from 'node:zlib';
import { normalizePath, searchForWorkspaceRoot } from 'vite';
import { checkBudget, checkCssImport, checkModule, format, own, pageTags, scriptOf, sharedProjects, uis } from './checks.js';

const here = dirname(fileURLToPath(import.meta.url));

/** Where the host links and serves them (Levee.Web's ViteLayout holds the same). */
const layout = { script: 'src/main.ts', styles: 'src/main.css', build: 'dist' };

/** Where pages reach Vite in development: where the host says (its o.Paths.DevelopmentAssets), Levee's default run alone. */
const devBase = () => process.env.LEVEE_VITE_BASE || '/_vite/';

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
        // Relative once built, so a stylesheet's url() and a chunk's import resolve beside the file, under whatever the web is mounted at.
        base: build ? './' : devBase(),
        resolve: { alias: [{ find: /^levee$/, replacement: join(here, 'runtime', 'index.ts') }] },
        server: { host: '127.0.0.1', port, strictPort: port !== undefined, fs: { allow: [searchForWorkspaceRoot(root), ...shared] } },
        build: {
          outDir: join(webRoot, layout.build),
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

  /** @type {{ key: string, width: number, height: number, src: string, type: string, sources: { type: string, srcset: { ref: string, width: number }[] }[] }[]} */
  let encoded = [];

  /** @type {import('vite').Plugin} */
  const images = {
    name: 'levee:images',
    configureServer(server) {
      // Before Vite's own middleware, which would strip its base: the host forwards <base>@levee/images/<key> as it is.
      server.middlewares.use((req, res, next) => {
        const path = (req.url ?? '').split('?')[0];
        const prefix = [`${devBase()}${imagePath}`, `/${imagePath}`].find((p) => path.startsWith(p));
        if (prefix === undefined) return next();
        let key;
        try {
          key = path.slice(prefix.length).split('/').map(decodeURIComponent).join('/');
        } catch {
          key = null;
        }
        const image = key === null ? undefined : componentImages(root).find((i) => i.key === key);
        if (image === undefined || !existsSync(image.file)) {
          res.statusCode = 404;
          res.end();
          return;
        }
        res.setHeader('Content-Type', mediaTypes[extname(image.file).toLowerCase()] ?? 'application/octet-stream');
        res.setHeader('Cache-Control', 'no-cache');
        createReadStream(image.file).pipe(res);
      });
    },
    async buildStart() {
      encoded = [];
      if (!build) return;
      const listed = componentImages(root);
      if (listed.length === 0) return;
      const sharp = encoder(root, listed);
      for (const image of listed) encoded.push(await encode(this, sharp, image));
    },
    generateBundle() {
      if (!build || encoded.length === 0) return;
      const catalog = Object.fromEntries(encoded.map((image) => [image.key, {
        width: image.width,
        height: image.height,
        src: this.getFileName(image.src),
        type: image.type,
        sources: image.sources.map((source) => ({ type: source.type, srcset: source.srcset.map((c) => ({ file: this.getFileName(c.ref), width: c.width })) })),
      }]));
      this.emitFile({ type: 'asset', fileName: '.vite/images.json', source: `${JSON.stringify(catalog, null, 2)}\n` });
    },
  };

  return [config, sharing, rules, size, images];
}

/** Where the host asks Vite for a component image in development, under its base: the key's segments, each URI-encoded. */
const imagePath = '@levee/images/';

const mediaTypes = { '.png': 'image/png', '.jpg': 'image/jpeg', '.jpeg': 'image/jpeg', '.webp': 'image/webp', '.gif': 'image/gif', '.svg': 'image/svg+xml' };

/** The widths a raster image is built at, up to its own; its own is the last, at most the ladder's largest. */
const ladder = [320, 640, 960, 1280, 1920, 2560];

/** The component images the web's build listed: its own and its shared Web projects', each file relative to .levee. */
function componentImages(root) {
  const listed = join(root, '.levee', 'images.json');
  if (!existsSync(listed)) return [];
  const { images } = JSON.parse(readFileSync(listed, 'utf8'));
  return Array.isArray(images) ? images.map((image) => ({ ...image, file: resolve(root, '.levee', image.file) })) : [];
}

/** sharp, from the web's own packages, once the web declares it: a copy hoisted from elsewhere in the workspace is no web's. */
function encoder(root, listed) {
  const manifest = JSON.parse(readFileSync(join(root, 'package.json'), 'utf8'));
  const fix = `Fix: add it to ui/package.json's devDependencies (${manager(root)} add -D sharp in ui/) and commit the lockfile.`;
  const shown = listed.slice(0, 3).map((image) => image.key).join(', ') + (listed.length > 3 ? ', and more' : '');
  if (manifest.dependencies?.sharp === undefined && manifest.devDependencies?.sharp === undefined) {
    throw new Error(`This web shows images beside its components (${shown}), which its Vite build encodes with sharp, but ui/package.json doesn't list it. ${fix}`);
  }
  try {
    return createRequire(join(root, 'package.json'))('sharp');
  } catch (error) {
    throw new Error(`This web's ui/package.json lists sharp, which its Vite build encodes the images beside its components with, but it doesn't load (${String(error?.message ?? error).split('\n')[0]}). ${fix}`);
  }
}

/** The package manager whose lockfile is nearest from ui/ up, for a Fix to name. */
function manager(root) {
  for (let dir = root; ; dir = dirname(dir)) {
    if (existsSync(join(dir, 'pnpm-lock.yaml')) || existsSync(join(dir, 'pnpm-workspace.yaml'))) return 'pnpm';
    if (existsSync(join(dir, 'package-lock.json'))) return 'npm';
    if (existsSync(join(dir, 'yarn.lock'))) return 'yarn';
    if (dirname(dir) === dir) return 'pnpm';
  }
}

/**
 * An image's files, each emitted as an asset Vite names for its content: a raster one in AVIF and WebP at each width of the
 * ladder up to its own, and in its own format at its largest; an SVG, a GIF or an animated WebP as it is.
 */
async function encode(context, sharp, image) {
  const extension = extname(image.file).toLowerCase();
  const name = basename(image.file, extname(image.file));
  const source = readFileSync(image.file);
  const emit = (file, buffer) => context.emitFile({ type: 'asset', name: file, source: buffer });
  const whole = { key: image.key, width: image.width, height: image.height, type: mediaTypes[extension] };
  if (extension === '.svg' || extension === '.gif') return { ...whole, src: emit(`${name}${extension}`, source), sources: [] };
  const metadata = await sharp(source).metadata();
  if ((metadata.pages ?? 1) > 1) return { ...whole, src: emit(`${name}${extension}`, source), sources: [] };
  const turned = (metadata.orientation ?? 1) >= 5;
  const [width, height] = turned ? [metadata.height, metadata.width] : [metadata.width, metadata.height];
  if (width !== image.width || height !== image.height) {
    context.error(`${image.key} is ${width} by ${height} as Vite reads it, but the web's build listed it ${image.width} by ${image.height}: the build that wrote ui/.levee/images.json read another file. Fix: build the web again (dotnet build), then run its Vite build.`);
  }
  const largest = Math.min(width, ladder[ladder.length - 1]);
  const widths = [...new Set([...ladder.filter((w) => w < largest), largest])];
  const sized = (w) => sharp(source).rotate().resize({ width: w });
  const sources = [];
  for (const [type, format, options] of [['image/avif', 'avif', { quality: 50 }], ['image/webp', 'webp', { quality: 75 }]]) {
    const srcset = [];
    for (const w of widths) srcset.push({ ref: emit(`${name}-${w}.${format}`, await sized(w)[format](options).toBuffer()), width: w });
    sources.push({ type, srcset });
  }
  const fallback = extension === '.png' ? sized(largest).png({ compressionLevel: 9 })
    : extension === '.webp' ? sized(largest).webp({ quality: 80 })
    : sized(largest).jpeg({ quality: 80, mozjpeg: true });
  return { ...whole, src: emit(`${name}-${largest}${extension === '.jpeg' ? '.jpg' : extension}`, await fallback.toBuffer()), sources };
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
