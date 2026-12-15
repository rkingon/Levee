import assert from 'node:assert/strict';
import { existsSync, mkdirSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { after, describe, it } from 'node:test';
import { build, createServer } from 'vite';
import levee from '../vite.js';

const fixtures = join(dirname(fileURLToPath(import.meta.url)), 'fixtures');
const outputs = [];
after(() => outputs.forEach((dir) => rmSync(dir, { recursive: true, force: true })));

/**
 * @param {string[]} [shared] the shared Web projects the web's build lists in .levee/shared.json, relative to the fixture
 * @param {{ key: string, file: string, width: number, height: number }[]} [images] the component images it lists in
 * .levee/images.json, each file relative to the fixture
 */
async function built(fixture, web = '.', shared = [], images = []) {
  const webRoot = mkdtempSync(join(tmpdir(), 'levee-vite-'));
  outputs.push(webRoot);
  const root = join(fixtures, fixture, web, 'ui');
  const levees = join(root, '.levee');
  if (shared.length > 0) {
    mkdirSync(levees, { recursive: true });
    writeFileSync(join(levees, 'shared.json'), JSON.stringify({ projects: shared.map((project) => join(fixtures, fixture, project)) }));
  }
  if (images.length > 0) {
    mkdirSync(levees, { recursive: true });
    writeFileSync(join(levees, 'images.json'), JSON.stringify({ images: images.map((image) => ({ ...image, file: join('..', '..', '..', image.file) })) }));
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

  describe("a component's images", () => {
    const images = [
      { key: 'App.Site/Components/hero.jpg', file: 'App.Site/Components/hero.jpg', width: 1200, height: 800 },
      { key: 'App.Web/Components/ticket #1.png', file: 'App.Web/Components/ticket #1.png', width: 700, height: 300 },
      { key: 'App.Web/Components/logo.svg', file: 'App.Web/Components/logo.svg', width: 48, height: 24 },
    ];

    it('builds each in AVIF and WebP at the widths up to its own, its fallback in its own format, all listed for the host', async () => {
      const dist = await built('images', 'App.Site', ['App.Web'], images);
      const catalog = JSON.parse(readFileSync(join(dist, '.vite', 'images.json'), 'utf8'));

      const hero = catalog['App.Site/Components/hero.jpg'];
      assert.deepEqual([hero.width, hero.height, hero.type], [1200, 800, 'image/jpeg']);
      assert.deepEqual(hero.sources.map((s) => s.type), ['image/avif', 'image/webp']);
      for (const source of hero.sources) assert.deepEqual(source.srcset.map((c) => c.width), [320, 640, 960, 1200]);
      assert.match(hero.src, /^assets\/hero-1200-[\w-]+\.jpg$/);
      const files = [hero.src, ...hero.sources.flatMap((s) => s.srcset.map((c) => c.file))];
      for (const file of files) assert.ok(existsSync(join(dist, file)), file);
      // Turned by its EXIF as the page lays it out, not as it's stored.
      const { default: sharp } = await import('sharp');
      const widest = await sharp(join(dist, hero.sources[1].srcset.at(-1).file)).metadata();
      assert.deepEqual([widest.width, widest.height], [1200, 800]);

      const ticket = catalog['App.Web/Components/ticket #1.png'];
      assert.deepEqual(ticket.sources[0].srcset.map((c) => c.width), [320, 640, 700]);
      assert.match(ticket.src, /\.png$/);
      // An SVG is copied as it is: no width of it is another file.
      const logo = catalog['App.Web/Components/logo.svg'];
      assert.deepEqual(logo.sources, []);
      assert.equal(readFileSync(join(dist, logo.src), 'utf8'), readFileSync(join(fixtures, 'images', 'App.Web', 'Components', 'logo.svg'), 'utf8'));
    });

    it("refuses a size other than the one the web's build listed", async () => {
      const resized = images.map((image) => (image.file.endsWith('.png') ? { ...image, width: 701 } : image));
      await assert.rejects(built('images', 'App.Site', ['App.Web'], resized), /ticket #1\.png is 700 by 300 as Vite reads it, but the web's build listed it 701 by 300/);
    });

    it("refuses a web that shows images but doesn't list sharp, naming its package manager", async () => {
      const app = mkdtempSync(join(tmpdir(), 'levee-images-'));
      outputs.push(app);
      const ui = join(app, 'Web', 'ui');
      mkdirSync(join(ui, 'src'), { recursive: true });
      mkdirSync(join(ui, '.levee'), { recursive: true });
      writeFileSync(join(ui, 'package.json'), JSON.stringify({ type: 'module' }));
      writeFileSync(join(app, 'pnpm-lock.yaml'), '');
      writeFileSync(join(ui, 'src', 'main.ts'), "import 'levee';\n");
      writeFileSync(join(ui, 'src', 'main.css'), '');
      writeFileSync(join(ui, '.levee', 'images.json'), JSON.stringify({ images: [{ ...images[0], file: join(fixtures, 'images', images[0].file) }] }));
      process.env.LEVEE_WEB_ROOT = join(app, 'wwwroot');
      try {
        await assert.rejects(build({ root: ui, configFile: false, logLevel: 'silent', plugins: [levee()] }),
          /images beside its components \(App\.Site\/Components\/hero\.jpg\), which its Vite build encodes with sharp, but ui\/package\.json doesn't list it\. Fix: add it to ui\/package\.json's devDependencies \(pnpm add -D sharp in ui\/\)/);
      } finally {
        delete process.env.LEVEE_WEB_ROOT;
      }
    });

    it('serves each as it is in development, at the key the host asks for under its base', async () => {
      const ui = join(fixtures, 'images', 'App.Site', 'ui');
      const levees = join(ui, '.levee');
      mkdirSync(levees, { recursive: true });
      writeFileSync(join(levees, 'images.json'), JSON.stringify({ images: images.map((image) => ({ ...image, file: join('..', '..', '..', image.file) })) }));
      const server = await createServer({ root: ui, configFile: false, logLevel: 'silent', plugins: [levee()], server: { port: 0 } });
      try {
        await server.listen();
        const { port } = /** @type {import('node:net').AddressInfo} */ (server.httpServer.address());
        const asked = await fetch(`http://127.0.0.1:${port}/_vite/@levee/images/App.Web/Components/${encodeURIComponent('ticket #1.png')}`);
        assert.equal(asked.status, 200);
        assert.equal(asked.headers.get('content-type'), 'image/png');
        assert.deepEqual(Buffer.from(await asked.arrayBuffer()), readFileSync(join(fixtures, 'images', 'App.Web', 'Components', 'ticket #1.png')));
        assert.equal((await fetch(`http://127.0.0.1:${port}/_vite/@levee/images/App.Web/Components/gone.png`)).status, 404);
      } finally {
        await server.close();
        rmSync(levees, { recursive: true, force: true });
      }
    });

    it('serves them under the base the host moved Vite to', async () => {
      const ui = join(fixtures, 'images', 'App.Site', 'ui');
      const levees = join(ui, '.levee');
      mkdirSync(levees, { recursive: true });
      writeFileSync(join(levees, 'images.json'), JSON.stringify({ images: images.map((image) => ({ ...image, file: join('..', '..', '..', image.file) })) }));
      process.env.LEVEE_VITE_BASE = '/_dev/vite/';
      const server = await createServer({ root: ui, configFile: false, logLevel: 'silent', plugins: [levee()], server: { port: 0 } });
      try {
        await server.listen();
        const { port } = /** @type {import('node:net').AddressInfo} */ (server.httpServer.address());
        assert.equal(server.config.base, '/_dev/vite/');
        const asked = await fetch(`http://127.0.0.1:${port}/_dev/vite/@levee/images/App.Web/Components/${encodeURIComponent('ticket #1.png')}`);
        assert.equal(asked.status, 200);
        assert.equal(asked.headers.get('content-type'), 'image/png');
      } finally {
        delete process.env.LEVEE_VITE_BASE;
        await server.close();
        rmSync(levees, { recursive: true, force: true });
      }
    });
  });
});
