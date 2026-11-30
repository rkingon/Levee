// Levee's rules over a web's scripts: what a module does as it loads, how an element is made, and what it may touch. Each
// problem names a rule by its descriptor's name in rules.json, written from Levee's analyzers, so the plugin, the build's
// .NET rules and `dotnet levee explain` say the same thing.
import { existsSync, readdirSync, readFileSync } from 'node:fs';
import { basename, dirname, join, posix, relative, resolve as resolvePath, sep } from 'node:path';
import { fileURLToPath } from 'node:url';
import { parseAst } from 'vite';

/** @typedef {{ rule: string, file: string, line: number, column: number, args: string[] }} Problem */

const here = dirname(fileURLToPath(import.meta.url));

/** @type {Record<string, { id: string, title: string, message: string }>} */
export const rules = JSON.parse(readFileSync(join(here, 'rules.json'), 'utf8'));

/** A problem as the build prints it: MSBuild reads `file(line,col): error LEVEEnnn: message` as an error of its own. */
export function format(problem) {
  const rule = rules[problem.rule];
  if (rule === undefined) throw new Error(`rules.json has no ${problem.rule}: the web's .levee is from another Levee.Web.`);
  const message = rule.message.replace(/\{\{|\}\}|\{(\d+)\}/g, (hole, index) =>
    hole === '{{' ? '{' : hole === '}}' ? '}' : (problem.args[Number(index)] ?? '…'));
  return `${problem.file}(${problem.line},${problem.column}): error ${rule.id}: ${message}`;
}

const tagName = /^[a-z][a-z0-9]*(-[a-z0-9]+)+$/;

/** x-money's class is XMoney. */
export const className = (tag) => tag.split('-').map((part) => part.charAt(0).toUpperCase() + part.slice(1)).join('');

/** Globals a module mustn't touch as it loads, and whose listeners outlive an element. */
const globals = new Set(['document', 'window', 'globalThis', 'self', 'localStorage', 'sessionStorage', 'navigator', 'location', 'history', 'customElements']);
const constructible = new Set(['Map', 'Set', 'WeakMap', 'WeakSet', 'RegExp']);

function position(code, offset) {
  let line = 1;
  let column = 1;
  for (let i = 0; i < offset && i < code.length; i++) {
    if (code.charCodeAt(i) === 10) {
      line++;
      column = 1;
    } else column++;
  }
  return { line, column };
}

/** What a node says, as the source wrote it: its first line, cut short. */
/** A node's source as the fix writes it again, when it's one short line; null otherwise, for a placeholder. */
function whole(code, node) {
  if (node === undefined || node.type === 'SpreadElement') return null;
  const text = code.slice(node.start, node.end).trim();
  return text.length > 0 && text.length <= 60 && !text.includes('\n') ? text : null;
}

function said(code, node) {
  const text = code.slice(node.start, node.end).split('\n')[0].trim();
  return text.length > 60 ? `${text.slice(0, 57)}...` : text;
}

function walk(node, visit, parent = null) {
  if (node === null || typeof node !== 'object') return;
  if (Array.isArray(node)) {
    for (const child of node) walk(child, visit, parent);
    return;
  }
  const typed = typeof node.type === 'string';
  if (typed) visit(node, parent);
  for (const key of Object.keys(node)) {
    if (key !== 'parent' && key !== 'type') walk(node[key], visit, typed ? node : parent);
  }
}

const unwrap = (node) =>
  node && ['TSAsExpression', 'TSSatisfiesExpression', 'TSNonNullExpression', 'TSTypeAssertion', 'ParenthesizedExpression'].includes(node.type) ? unwrap(node.expression) : node;

/** `a.b.c` as text when it's a chain of names, else null. */
function path(node) {
  node = unwrap(node);
  if (node?.type === 'Identifier') return node.name;
  if (node?.type === 'ThisExpression') return 'this';
  if (node?.type === 'MetaProperty') return `${node.meta.name}.${node.property.name}`;
  if (node?.type === 'MemberExpression' && !node.computed) {
    const object = path(node.object);
    return object === null ? null : `${object}.${node.property.name}`;
  }
  return null;
}

const rootOf = (name) => name.split('.')[0];

/** Whether evaluating it, as the module loads, does nothing but make a value. */
function pure(node) {
  node = unwrap(node);
  if (node === null || node === undefined) return true;
  switch (node.type) {
    case 'Literal':
    case 'ArrowFunctionExpression':
    case 'FunctionExpression':
    case 'MetaProperty':
      return true;
    case 'Identifier':
      return !globals.has(node.name);
    case 'TemplateLiteral':
      return node.expressions.every(pure);
    case 'ArrayExpression':
      return node.elements.every((element) => element === null || pure(element.type === 'SpreadElement' ? element.argument : element));
    case 'ObjectExpression':
      return node.properties.every((p) => (p.type === 'SpreadElement' ? pure(p.argument) : (!p.computed || pure(p.key)) && pure(p.value)));
    case 'UnaryExpression':
      return node.operator !== 'delete' && pure(node.argument);
    case 'BinaryExpression':
    case 'LogicalExpression':
      return pure(node.left) && pure(node.right);
    case 'ConditionalExpression':
      return pure(node.test) && pure(node.consequent) && pure(node.alternate);
    case 'MemberExpression': {
      const name = path(node);
      return name !== null && !globals.has(rootOf(name)) && pure(node.object);
    }
    case 'ClassExpression':
      return classSideEffect(node) === null;
    case 'NewExpression': {
      const callee = path(node.callee);
      return callee !== null && (constructible.has(callee) || callee.startsWith('Intl.')) && node.arguments.every(pure);
    }
    case 'CallExpression': {
      const callee = path(node.callee);
      return (callee === 'Symbol' || callee === 'Object.freeze') && node.arguments.every(pure);
    }
    default:
      return false;
  }
}

/** What a class runs as it's declared: a static block, or a static field whose value isn't pure. */
function classSideEffect(node) {
  for (const member of node.body.body) {
    if (member.type === 'StaticBlock') return member;
    if ((member.type === 'PropertyDefinition' || member.type === 'AccessorProperty') && member.static && !pure(member.value)) return member;
  }
  return null;
}

const declarations = new Set([
  'FunctionDeclaration', 'TSTypeAliasDeclaration', 'TSInterfaceDeclaration', 'TSModuleDeclaration', 'TSEnumDeclaration',
  'TSDeclareFunction', 'EmptyStatement',
]);

/** The top-level statements that run something as the module loads, each with what it runs. */
function sideEffects(program, code, entry) {
  const found = [];
  const declaration = (node) => {
    if (node === null || declarations.has(node.type)) return;
    if (node.type === 'ClassDeclaration') {
      const effect = classSideEffect(node);
      if (effect !== null) found.push([effect, said(code, effect)]);
      return;
    }
    if (node.type === 'VariableDeclaration') {
      if (node.declare) return;
      if (node.kind !== 'const') {
        found.push([node, `${said(code, node)} (module state, shared by every element and never reset)`]);
        return;
      }
      for (const declarator of node.declarations) if (!pure(declarator.init)) found.push([declarator.init, said(code, declarator.init)]);
      return;
    }
    found.push([node, said(code, node)]);
  };
  for (const statement of program.body) {
    switch (statement.type) {
      case 'ImportDeclaration':
        // A bare import runs a module for what it does; only the entry pulls in the runtime (or an htmx extension) that way.
        if (!entry && statement.importKind !== 'type' && statement.specifiers.length === 0 && !/\.css($|\?)/.test(statement.source.value)) {
          found.push([statement, said(code, statement)]);
        }
        break;
      case 'ExportNamedDeclaration':
        declaration(statement.declaration);
        break;
      case 'ExportDefaultDeclaration':
        if (statement.declaration.type === 'ClassDeclaration' || statement.declaration.type === 'FunctionDeclaration') declaration(statement.declaration);
        else if (!pure(statement.declaration)) found.push([statement.declaration, said(code, statement.declaration)]);
        break;
      case 'ExportAllDeclaration':
      case 'TSExportAssignment':
        break;
      default:
        declaration(statement);
    }
  }
  return found;
}

const renders = new Set(['attachShadow', 'insertAdjacentHTML', 'setHTMLUnsafe', 'createContextualFragment', 'parseHTMLUnsafe']);
const fetches = new Set(['XMLHttpRequest', 'EventSource', 'WebSocket']);
const everywhere = new Set(['document', 'window', 'globalThis', 'self', 'document.body', 'document.documentElement', 'this.ownerDocument']);
const creates = new Set(['createElement', 'createElementNS']);
const inserts = new Set(['append', 'appendChild', 'prepend', 'replaceChildren', 'insertBefore', 'before', 'after', 'replaceWith', 'insertAdjacentElement']);
const fetchName = /^((window|globalThis|self)\.)?fetch$/;

/** Whether a name stands for a global or a part of one, which a module may name again to reach it another way. */
const reachesGlobal = (name) => globals.has(rootOf(name)) || name === 'fetch' || name === 'this.ownerDocument' || name.startsWith('this.ownerDocument.');

/** `a.b.c` as text, its first name read as what the module made it stand for. */
function resolve(node, aliases) {
  const name = path(node);
  if (name === null) return null;
  const root = rootOf(name);
  return aliases.has(root) ? aliases.get(root) + name.slice(root.length) : name;
}

/**
 * The names a module gives a global or part of one, and what each stands for: `const d = document`, `const f = window.fetch`,
 * `const { fetch } = globalThis`. Read by name wherever it's declared, so a rule holds however the global is reached.
 */
function aliasesOf(program) {
  const aliases = new Map();
  const declarators = [];
  walk(program, (node) => {
    if (node.type === 'VariableDeclarator' && node.init) declarators.push(node);
  });
  const learn = (local, target) => {
    if (local?.type !== 'Identifier' || aliases.has(local.name)) return false;
    aliases.set(local.name, target);
    return true;
  };
  // An alias of an alias is known once the first is: read them again until nothing more is learned.
  for (let learned = true; learned; ) {
    learned = false;
    for (const declarator of declarators) {
      const target = resolve(declarator.init, aliases);
      if (target === null || !reachesGlobal(target)) continue;
      if (declarator.id.type === 'Identifier') learned = learn(declarator.id, target) || learned;
      else if (declarator.id.type === 'ObjectPattern') {
        for (const p of declarator.id.properties) {
          if (p.type !== 'Property' || p.computed || p.key.type !== 'Identifier') continue;
          learned = learn(p.value.type === 'AssignmentPattern' ? p.value.left : p.value, `${target}.${p.key.name}`) || learned;
        }
      }
    }
  }
  return aliases;
}

/** The identifiers a module binds (declared names, parameters): each names a value rather than reads one. */
function bindingsOf(program) {
  const bindings = new Set();
  const bind = (pattern) =>
    walk(pattern, (node) => {
      if (node.type === 'Identifier') bindings.add(node);
    });
  walk(program, (node) => {
    if (node.type === 'VariableDeclarator') bind(node.id);
    else if (node.type === 'FunctionDeclaration' || node.type === 'FunctionExpression' || node.type === 'ArrowFunctionExpression') bind([node.id, node.params]);
    else if (node.type === 'ClassDeclaration' || node.type === 'ClassExpression') bind(node.id);
    else if (node.type === 'CatchClause') bind(node.param);
    else if (node.type.startsWith('Import') && node.type.endsWith('Specifier')) bind(node.local);
  });
  return bindings;
}

const expressionTypes = new Set(['TSAsExpression', 'TSSatisfiesExpression', 'TSNonNullExpression', 'TSTypeAssertion']);

/** Whether a name is read as a value where it stands: not called, made, declared, a property's name, or a type. */
function readAsValue(node, parent, bindings) {
  if (parent === null || bindings.has(node)) return false;
  switch (parent.type) {
    case 'CallExpression':
    case 'NewExpression':
      return parent.callee !== node;
    case 'MemberExpression':
      return parent.object === node || parent.computed;
    case 'Property':
    case 'MethodDefinition':
    case 'PropertyDefinition':
      return parent.value === node || parent.computed;
    // An alias is held where it's used: what it stands for is read through it there.
    case 'VariableDeclarator':
      return false;
    default:
      return !parent.type.startsWith('TS') || expressionTypes.has(parent.type);
  }
}

/** A call making an element, `document.createElement('li')`, however the document is reached; else null. */
function creation(node) {
  const call = unwrap(node);
  const callee = unwrap(call?.callee);
  return call?.type === 'CallExpression' && callee?.type === 'MemberExpression' && !callee.computed && creates.has(callee.property.name) ? call : null;
}

/** The method a `fetch(url, { method: 'POST' })` sends when it writes one other than GET, so its fix posts; else null. */
function sends(call) {
  const options = unwrap(call.arguments[1]);
  if (options?.type !== 'ObjectExpression') return null;
  const method = options.properties.find((p) => p.type === 'Property' && !p.computed && (p.key.name ?? p.key.value) === 'method');
  const value = unwrap(method?.value);
  return value?.type === 'Literal' && typeof value.value === 'string' && !/^(get|head)$/i.test(value.value) ? value.value.toUpperCase() : null;
}

/**
 * Whether a node is the code of a LeveeElement, where `this` is the element (`this.on`, `this.signal`): in an instance
 * member of a class extending it, and in no function there that takes a `this` of its own.
 */
function elementCode(program) {
  const bases = new Set();
  for (const statement of program.body) {
    if (statement.type === 'ImportDeclaration' && statement.source.value === 'levee') {
      for (const s of statement.specifiers) if (s.type === 'ImportSpecifier' && (s.imported.name ?? s.imported.value) === 'LeveeElement') bases.add(s.local.name);
    }
  }
  const scopes = [];
  walk(program, (node, parent) => {
    if ((node.type === 'ClassDeclaration' || node.type === 'ClassExpression') && unwrap(node.superClass)?.type === 'Identifier' && bases.has(unwrap(node.superClass).name)) {
      for (const member of node.body.body) if (!member.static && (member.type === 'MethodDefinition' || member.type === 'PropertyDefinition')) scopes.push({ node: member, element: true });
    } else if ((node.type === 'FunctionExpression' || node.type === 'FunctionDeclaration') && parent?.type !== 'MethodDefinition') {
      scopes.push({ node, element: false });
    }
  });
  return (node) =>
    scopes.filter((s) => s.node.start <= node.start && node.end <= s.node.end).reduce((inner, s) => (inner === null || s.node.start >= inner.node.start ? s : inner), null)?.element === true;
}

/**
 * The problems in one of the web's modules (`ui/src/**`): its top level, how it defines elements, what it renders, fetches
 * and listens to; an element file's shape besides. `entry` is src/main.ts, which may import the runtime for its effects.
 * `imports` holds what it imports to LEVEE026 too, for a check no bundler resolves the imports of.
 *
 * @param {string} code @param {string} file @param {{ entry?: boolean, element?: string | null, imports?: boolean }} [what]
 * @returns {Problem[]}
 */
export function checkModule(code, file, what = {}) {
  const program = parseAst(code, { lang: file.endsWith('.js') || file.endsWith('.mjs') ? 'js' : 'ts' }, file);
  /** @type {Problem[]} */
  const problems = [];
  const raise = (rule, node, ...args) => problems.push({ rule, file, ...position(code, node.start), args });
  // The element a fix names, where the module is one's file.
  const host = typeof what.element === 'string' && tagName.test(what.element) ? `<${what.element}>` : 'the element';

  for (const [node, text] of sideEffects(program, code, what.entry === true)) raise('WebSideEffect', node, file, text);

  const aliases = aliasesOf(program);
  const bindings = bindingsOf(program);
  const named = (node) => resolve(node, aliases);
  const inElement = elementCode(program);
  // An element made is said once: where it's put in the page, or where it's made when it's put nowhere this module shows.
  const made = new Map();
  walk(program, (node) => {
    if (node.type === 'VariableDeclarator' && node.id.type === 'Identifier' && creation(node.init) !== null) made.set(node.id.name, creation(node.init));
  });
  const creations = [];
  const placed = new Set();

  walk(program, (node, parent) => {
    if (node.type === 'CallExpression') {
      const callee = named(node.callee);
      const member = unwrap(node.callee)?.type === 'MemberExpression' && !unwrap(node.callee).computed ? unwrap(node.callee) : null;
      const method = member?.property.name ?? null;
      if (callee !== null && /^((window|globalThis|self)\.)?customElements\.define$/.test(callee)) {
        const tag = unwrap(node.arguments[0]);
        const defined = tag?.type === 'Literal' && typeof tag.value === 'string' ? tag.value : null;
        raise('WebDefine', node, file, defined !== null ? `<${defined}>` : 'an element', defined ?? '<your-tag>');
      } else if (method !== null && renders.has(method)) {
        raise('WebRenders', node, file, `calls ${method}`, host);
      } else if (callee !== null && /^((window|globalThis|self)\.)?document\.(write|writeln)$/.test(callee)) {
        raise('WebRenders', node, file, `calls ${callee}`, host);
      } else if (method !== null && creates.has(method)) {
        creations.push(node);
      } else if (method !== null && inserts.has(method)) {
        for (const argument of node.arguments) {
          const value = unwrap(argument.type === 'SpreadElement' ? argument.argument : argument);
          const element = creation(value) ?? (value?.type === 'Identifier' ? made.get(value.name) : undefined);
          if (element === null || element === undefined) continue;
          placed.add(element);
          raise('WebRenders', node, file, `builds DOM (${said(code, node)}, an element it made with ${said(code, unwrap(element.callee))})`, host);
        }
      } else if (callee !== null && fetchName.test(callee)) {
        const sent = sends(node);
        raise(sent === null ? 'WebFetches' : 'WebSends', node, file, sent === null ? 'calls fetch' : `calls fetch to ${sent}`, host);
      } else if (callee !== null && /^((window|globalThis|self)\.)?navigator\.sendBeacon$/.test(callee)) {
        raise('WebSends', node, file, 'calls navigator.sendBeacon', host);
      } else if (method === 'addEventListener') {
        const target = named(member.object);
        if (target !== null && everywhere.has(target)) {
          const options = unwrap(node.arguments[2]);
          const signalled =
            options !== undefined &&
            (options.type === 'Identifier' ||
              options.type === 'MemberExpression' ||
              (options.type === 'ObjectExpression' &&
                options.properties.some((p) => p.type === 'SpreadElement' || (p.key?.type === 'Identifier' && p.key.name === 'signal'))));
          if (!signalled) {
            raise(inElement(node) ? 'WebGlobalListener' : 'WebModuleListener', node, file, target,
              whole(code, node.arguments[0]) ?? "'<your-event>'", whole(code, node.arguments[1]) ?? '<yourListener>');
          }
        }
      }
    } else if (node.type === 'NewExpression') {
      const callee = named(node.callee);
      const constructed = callee?.replace(/^(window|globalThis|self)\./, '') ?? null;
      if (constructed !== null && fetches.has(constructed)) raise(constructed === 'XMLHttpRequest' ? 'WebFetches' : 'WebStreams', node, file, `makes a ${constructed}`, host);
      if (callee === 'DOMParser') raise('WebRenders', node, file, 'parses HTML with a DOMParser', host);
    } else if (node.type === 'AssignmentExpression') {
      const left = unwrap(node.left);
      if (left?.type === 'MemberExpression' && !left.computed && (left.property.name === 'innerHTML' || left.property.name === 'outerHTML')) {
        raise('WebRenders', node, file, `sets ${left.property.name}`, host);
      }
    } else if ((node.type === 'Identifier' || node.type === 'MemberExpression') && readAsValue(node, parent, bindings)) {
      // The browser's fetch taken as a value (passed on, bound, kept): what calls it fetches all the same.
      const name = named(node);
      if (name !== null && fetchName.test(name)) raise('WebFetches', node, file, `takes ${said(code, node)}, the browser's fetch,`, host);
    } else if (what.imports === true && ['ImportDeclaration', 'ExportAllDeclaration', 'ExportNamedDeclaration', 'ImportExpression'].includes(node.type)) {
      const source = unwrap(node.source);
      if (source?.type === 'Literal' && typeof source.value === 'string' && node.importKind !== 'type' && node.exportKind !== 'type') {
        const problem = checkCssImport(source.value, file);
        if (problem !== null) problems.push({ ...problem, ...position(code, node.start) });
      }
    }
  });
  for (const node of creations) if (!placed.has(node)) raise('WebRenders', node, file, `builds DOM with ${said(code, unwrap(node.callee))}`, host);

  if (typeof what.element === 'string') problems.push(...checkElement(program, code, file, what.element));
  return problems;
}

/**
 * An element file's shape: a valid tag for a name, its default export a class extending LeveeElement named for the tag, and
 * no HTMLElementTagNameMap of its own, which the build writes for every element (ui/.levee/elements.d.ts).
 */
function checkElement(program, code, file, tag) {
  const problems = [];
  const expected = tagName.test(tag) ? className(tag) : '<YourTag>';
  const raise = (node, wrong) => problems.push({ rule: 'WebElementShape', file, ...position(code, node?.start ?? 0), args: [tag, wrong, expected] });
  if (!tagName.test(tag)) {
    raise(null, `isn't named for a custom element's tag, which is a lowercase prefix, a hyphen and a name`);
    return problems;
  }
  const leveeElement = new Set();
  for (const statement of program.body) {
    if (statement.type === 'ImportDeclaration' && statement.source.value === 'levee') {
      for (const s of statement.specifiers) if (s.type === 'ImportSpecifier' && (s.imported.name ?? s.imported.value) === 'LeveeElement') leveeElement.add(s.local.name);
    }
  }
  const exported = program.body.find((s) => s.type === 'ExportDefaultDeclaration');
  let declared = exported?.declaration;
  if (declared?.type === 'Identifier') {
    declared = program.body.map((s) => (s.type === 'ExportNamedDeclaration' ? s.declaration : s)).find((s) => s?.type === 'ClassDeclaration' && s.id?.name === declared.name);
  }
  if (declared?.type !== 'ClassDeclaration' && declared?.type !== 'ClassExpression') {
    raise(exported ?? null, `doesn't default-export a class`);
    return problems;
  }
  const base = unwrap(declared.superClass);
  if (base?.type !== 'Identifier' || !leveeElement.has(base.name)) {
    raise(declared, `default-exports a class that extends ${base ? said(code, base) : 'nothing'}, not LeveeElement from 'levee'`);
  }
  if (declared.id?.name !== expected) raise(declared, `default-exports a class named ${declared.id?.name ?? 'nothing'}, not ${expected}, its tag's name`);
  for (const member of declared.body.body) {
    const name = member.key?.name;
    if (member.type === 'MethodDefinition' && (name === 'connectedCallback' || name === 'disconnectedCallback')) {
      raise(member, `overrides ${name}, which LeveeElement owns: it opens and ends each connection`);
    }
  }
  walk(program, (node) => {
    if (node.type !== 'TSModuleDeclaration' || node.global !== true) return;
    for (const statement of node.body.body) {
      const declared = statement.type === 'ExportNamedDeclaration' ? statement.declaration : statement;
      if (declared?.type === 'TSInterfaceDeclaration' && declared.id.name === 'HTMLElementTagNameMap') {
        problems.push({ rule: 'WebElementTypes', file, ...position(code, statement.start), args: [tag, expected] });
      }
    }
  });
  return problems;
}

/** A stylesheet imported from a script: Vite would inject it when the script runs, after the page painted without it. */
export function checkCssImport(source, importer) {
  if (!/\.(css|scss|sass|less|styl|pcss)($|\?)/.test(source) || /[?&](url|raw)\b/.test(source)) return null;
  return { rule: 'WebScriptCss', file: importer, line: 1, column: 1, args: [importer, source, fromMainCss(source, importer)] };
}

/** A stylesheet's path as ui/src/main.css imports it: a relative one moved to main.css's directory, a package's as it is. */
function fromMainCss(source, importer) {
  const bare = source.replace(/\?.*$/, '');
  const from = importer.split(sep).join('/');
  // The importer is the web's (ui/src/...), or the ui's own (src/...) as a check run from ui/ names it.
  const src = /(^|\/)ui\/src\//.exec(from) ?? /^src\//.exec(from);
  if (!bare.startsWith('.') || src === null) return bare;
  const path = posix.relative(from.slice(0, src.index + src[0].length - 1), posix.join(posix.dirname(from), bare));
  return path.startsWith('.') ? path : `./${path}`;
}

/** @typedef {{ name: string, kind: 'layout' | 'component' | 'fragment' }} Step what renders a tag on a page, from the page down */
/** @typedef {{ file: string, tags: { tag: string, via: Step[] }[] }} Page */

/**
 * The script a page loads: the entry and its static imports, then each element chunk its tags load (`pageTags`); with no
 * markup to read, every element. Over the budget, the message names the heaviest tags and what brings each in.
 *
 * @param {{ fileName: string, size: number, imports: string[], tag: string | null, entry: boolean }[]} chunks gzipped sizes
 * @param {Page[]} pages
 * @param {number} budget KB, gzipped
 * @returns {Problem[]}
 */
export function checkBudget(chunks, pages, budget) {
  const byName = new Map(chunks.map((c) => [c.fileName, c]));
  const closure = (names, into) => {
    for (const name of names) {
      if (into.has(name) || !byName.has(name)) continue;
      into.add(name);
      closure(byName.get(name).imports, into);
    }
    return into;
  };
  const size = (names) => [...names].reduce((sum, name) => sum + byName.get(name).size, 0);
  const kb = (bytes) => (bytes / 1024).toFixed(1);
  const entry = closure(chunks.filter((c) => c.entry).map((c) => c.fileName), new Set());
  const byTag = new Map(chunks.filter((c) => c.tag !== null).map((c) => [c.tag, c]));
  const read = pages.length > 0 ? pages : [{ file: 'every element', tags: [...byTag.keys()].map((tag) => ({ tag, via: [] })) }];
  const problems = [];
  for (const page of read) {
    const loaded = new Set(entry);
    const weighed = [];
    for (const { tag, via } of page.tags) {
      if (!byTag.has(tag)) continue;
      const own = [...closure([byTag.get(tag).fileName], new Set())].filter((name) => !entry.has(name));
      own.forEach((name) => loaded.add(name));
      weighed.push({ tag, via, size: size(own) });
    }
    const total = size(loaded);
    if (total <= budget * 1024) continue;
    weighed.sort((a, b) => b.size - a.size || a.tag.localeCompare(b.tag));
    const heaviest = weighed.slice(0, 3).map(({ tag, via, size }) => `<${tag}> ${kb(size)} KB (${brought(via)})`);
    if (weighed.length > 3) heaviest.push(`${weighed.length - 3} more`);
    const parts = [`the entry ${kb(size(entry))} KB`, ...heaviest].join(', ');
    problems.push({ rule: 'WebBudget', file: page.file, line: 1, column: 1, args: [page.file, kb(total), String(budget), parts, String(Math.ceil(total / 1024))] });
  }
  return problems;
}

/** What brings a tag in, as the message says it: `fragment NoteActivity > component Chart`. */
const brought = (via) => (via.length === 0 ? 'its own markup' : via.map((step) => `${step.kind} ${step.name}`).join(' > '));

const markupComments = /@\*[\s\S]*?\*@|<!--[\s\S]*?-->/g;
const componentTag = /(?<![\w.])<((?:[A-Za-z_]\w*\.)*([A-Z]\w*))(?=[\s/>])/g;
const fragmentUrl = /\b([A-Z]\w*)\s*\.\s*For\s*\(/g;
const followsEvent = /\b(?:Push|Html)\s*=\s*"\s*@?\(?\s*((?:global::)?[\w.]+)/g;
const pushed = /\bLiveEvent\s*\.\s*Push\s*\(\s*((?:global::)?[\w.]+)\s*,\s*(?:(?:global::)?[\w.]+\.)?([A-Z]\w*)\s*\.\s*For\s*\(/g;
const rendered = /\bLiveEvent\s*\.\s*Html\s*\(\s*((?:global::)?[\w.]+)\s*,[^;]*?\bRenderAsync\s*<\s*(?:(?:global::)?[\w.]+\.)?([A-Z]\w*)\s*>/g;

/** An event as markup and C# both name it, its type and field: `NoteEvents.Changed`, however qualified. */
const eventKey = (name) => name.replace(/^global::/, '').split('.').slice(-2).join('.');

/**
 * Each page's tags, each with what brings it in: the page's own markup, its layouts (a component with @Body, or the root
 * with <html>, on every page), every component it renders (`<Name ...>`), every fragment it loads (`Name.For(...)`: an
 * HxRegion's Get, an HxForm's or HxButton's Post, a URL it renders), and what its stream sends a region or a feed that
 * follows an event (`Push="@NoteEvents.Changed"`, `<HxFeed Html="@ReplyEvents.Written">`), as the web's C# says
 * (`LiveEvent.Push(NoteEvents.Changed, NoteList.For(...))`, `LiveEvent.Html(ReplyEvents.Written, await
 * fragments.RenderAsync<Reply>(...))`); and theirs in turn, each component read once. A component is found by its name
 * across the web's markup and its shared projects', every one of that name when several namespaces have it; one no markup
 * defines (Levee.Web's, ASP.NET Core's) brings in nothing.
 *
 * @param {{ file: string, text: string }[]} own the web's .razor files, each with its code-behind's text
 * @param {{ file: string, text: string }[]} [shared] the shared Web projects'
 * @param {{ file: string, text: string }[]} [code] the C# of the web and its shared projects, where a stream says what it sends
 * @returns {Page[]}
 */
export function pageTags(own, shared = [], code = []) {
  /** @type {Map<string, Step[]>} what the web's streams send for each event */
  const sent = new Map();
  const send = (event, step) => sent.set(eventKey(event), [...(sent.get(eventKey(event)) ?? []), step]);
  for (const { text } of code) {
    for (const [, event, name] of text.matchAll(pushed)) send(event, { name, kind: 'fragment' });
    for (const [, event, name] of text.matchAll(rendered)) send(event, { name, kind: 'component' });
  }
  const components = [...own, ...shared].map((m) => {
    const text = m.text.replace(markupComments, '');
    const name = basename(m.file).replace(/\.razor$/, '').replace(/[^\w]/g, '_');
    const renders = [...text.matchAll(componentTag)].map((t) => ({ name: t[2], kind: 'component' }));
    const loads = [...text.matchAll(fragmentUrl)].map((f) => ({ name: f[1], kind: 'fragment' }));
    const follows = [...text.matchAll(followsEvent)].flatMap((f) => sent.get(eventKey(f[1])) ?? []);
    return { file: m.file, name, text, tags: tagsIn(text), uses: [...renders, ...loads, ...follows] };
  });
  const byName = new Map();
  for (const c of components) byName.set(c.name, [...(byName.get(c.name) ?? []), c]);
  const layouts = components.filter((c) => /@Body\b|<html[\s>]/.test(c.text));
  return components
    .filter((c) => own.some((m) => m.file === c.file) && /^[ \t]*@page\b/m.test(c.text))
    .map((page) => {
      const tags = new Map();
      const seen = new Set([page]);
      /** @type {{ component: typeof page, via: Step[] }[]} */
      const queue = [{ component: page, via: [] }];
      for (const layout of layouts) {
        if (seen.has(layout)) continue;
        seen.add(layout);
        queue.push({ component: layout, via: [{ name: layout.name, kind: 'layout' }] });
      }
      // Breadth first, so what a tag is said to come through is the shortest way it does.
      for (let next = queue.shift(); next !== undefined; next = queue.shift()) {
        for (const tag of next.component.tags) if (!tags.has(tag)) tags.set(tag, next.via);
        for (const use of next.component.uses) {
          for (const component of byName.get(use.name) ?? []) {
            if (seen.has(component)) continue;
            seen.add(component);
            queue.push({ component, via: [...next.via, use] });
          }
        }
      }
      return { file: page.file, tags: [...tags].map(([tag, via]) => ({ tag, via })) };
    });
}

/** The custom-element tags markup shows. */
export function tagsIn(markup) {
  return [...new Set([...markup.matchAll(/<([a-z][a-z0-9]*(?:-[a-z0-9]+)+)[\s/>]/g)].map((m) => m[1]))];
}

/** The app's shared Web projects a web references, as its build wrote them: none before its first build, or outside one. */
export function sharedProjects(root) {
  const listed = join(root, '.levee', 'shared.json');
  if (!existsSync(listed)) return [];
  const { projects } = JSON.parse(readFileSync(listed, 'utf8'));
  return Array.isArray(projects) ? projects.map((project) => resolvePath(project)) : [];
}

/** The web's Vite project and each shared project's ui, whose src the rules hold. */
export const uis = (root, shared) => [root, ...shared.map((project) => join(project, 'ui'))];

/** Whether a script is the web's own or a shared project's: under a src of theirs, never a package or Levee's runtime. */
export function own(root, shared, file) {
  return uis(root, shared).some((ui) => {
    const path = relative(ui, file);
    return path.startsWith(`src${sep}`) && !path.split(sep).includes('node_modules');
  });
}

/** What one of the web's scripts is to the rules: its entry (src/main.ts), an element (the tag its file names), or a module. */
export function scriptOf(root, shared, file) {
  const elements = uis(root, shared).map((ui) => join(ui, 'src', 'elements') + sep).find((dir) => file.startsWith(dir));
  const element = elements !== undefined && !file.slice(elements.length).includes(sep) ? file.slice(elements.length).replace(/\.[cm]?[jt]s$/, '') : null;
  return { entry: file === resolvePath(root, 'src', 'main.ts'), element };
}

/** A src's scripts, as a bundle would take them: never a declaration file, a test, or a package installed under it. */
function scriptsIn(dir) {
  if (!existsSync(dir)) return [];
  return readdirSync(dir, { withFileTypes: true })
    .sort((a, b) => a.name.localeCompare(b.name))
    .flatMap((entry) => {
      const path = join(dir, entry.name);
      if (entry.isDirectory()) return entry.name === 'node_modules' || entry.name.startsWith('.') ? [] : scriptsIn(path);
      return /\.[cm]?[jt]s$/.test(entry.name) && !/\.d\.[cm]?ts$/.test(entry.name) && !/\.(test|spec)\.[cm]?[jt]s$/.test(entry.name) ? [path] : [];
    });
}

/**
 * Every script of the web (`root`, its ui/) and of the shared Web projects it references, held to the rules without a
 * bundle, as its dotnet build holds them: each problem's file where it is, said relative to the web's project. A page's
 * budget (LEVEE034) needs the bundle, so it stays vite build's.
 * @returns {Problem[]}
 */
export function checkWeb(root) {
  root = resolvePath(root);
  const shared = sharedProjects(root);
  const project = dirname(root);
  return uis(root, shared).flatMap((ui) =>
    scriptsIn(join(ui, 'src')).flatMap((file) =>
      checkModule(readFileSync(file, 'utf8'), relative(project, file).split(sep).join('/'), { ...scriptOf(root, shared, file), imports: true })
        .map((problem) => ({ ...problem, file }))),
  );
}
