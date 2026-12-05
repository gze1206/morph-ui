const kinds = new Set(['panel', 'row', 'column', 'grid', 'label', 'button', 'icon']);
const textKinds = new Set(['label', 'button']);
const stackKinds = new Set(['row', 'column']);
const assetIds = new Set([
  'button', 'corner', 'gold', 'health-bar', 'health-fill', 'hero-portrait', 'panel-frame-small',
]);
const limits = {
  sourceBytes: 65536,
  tokens: 8192,
  literalLength: 1024,
  depth: 24,
  nodes: 512,
  outputBytes: 131072,
};
const utf8 = new TextEncoder();

class DslError extends Error {
  constructor(code, message, offset) {
    super(message);
    this.code = code;
    this.offset = offset;
  }
}

function fail(token, code, message) {
  throw new DslError(code, message, token.offset);
}

function readString(source, offset) {
  for (let end = offset + 1; end < source.length; end++) {
    if (end - offset - 1 > limits.literalLength * 6) {
      fail({ offset }, 'literal-limit', 'String literal exceeds the length limit.');
    }
    if (source[end] === '\\') {
      end++;
    } else if (source[end] === '"') {
      const next = end + 1;
      let value;
      try {
        value = JSON.parse(source.slice(offset, next));
      } catch (error) {
        if (!(error instanceof SyntaxError)) throw error;
        fail({ offset }, 'unexpected-character', 'Expected a valid JSON string literal.');
      }
      if (value.length > limits.literalLength) {
        fail({ offset }, 'literal-limit', 'Decoded string exceeds the length limit.');
      }
      return { token: { type: 'string', value, offset }, next };
    }
  }
  fail({ offset }, 'unexpected-character', 'Expected a closing quote.');
}

function* tokenize(source) {
  const pattern = /([ \t\r\n]+|\/\/[^\r\n]*)|(")|(-?(?:0|[1-9][0-9]*)(?:\.[0-9]+)?(?:[eE][+-]?[0-9]+)?(?![A-Za-z0-9_.-]))|([A-Za-z_][A-Za-z0-9_-]*)|([{};])/y;
  let count = 0;
  while (pattern.lastIndex < source.length) {
    const offset = pattern.lastIndex;
    const match = pattern.exec(source);
    if (!match) fail({ offset }, 'unexpected-character', 'Expected a DSL keyword, name, literal or delimiter.');
    if (match[1]) continue;
    const [, , string, number, word, delimiter] = match;
    if (++count > limits.tokens) fail({ offset }, 'token-limit', 'Too many tokens.');
    if (match[0].length > limits.literalLength) fail({ offset }, 'literal-limit', 'Token exceeds the length limit.');
    if (string !== undefined) {
      const { token, next } = readString(source, offset);
      pattern.lastIndex = next;
      yield token;
    } else if (number !== undefined) {
      yield { type: 'number', value: Number(number), integer: !/[.eE]/.test(number), offset };
    } else if (word !== undefined) {
      yield { type: 'word', value: word, offset };
    } else {
      yield { type: delimiter, value: delimiter, offset };
    }
  }
  yield { type: 'eof', offset: source.length };
}

function isStateKey(value) {
  return /^[A-Za-z_][A-Za-z0-9_.-]*$/.test(value) && !Object.hasOwn(Object.prototype, value);
}

function isTextTemplate(value) {
  const literals = value.replace(/\{([^{}]*)\}/g, (reference, key) => isStateKey(key) ? '' : reference);
  return !/[{}]/.test(literals);
}

function isWireText(value) {
  return !/[\u0000-\u0008\u000b\u000c\u000e-\u001f\uD800-\uDFFF\uFFFE\uFFFF]/u.test(value);
}

const styleProperties = new Map([
  ['background', 'color'], ['color', 'color'], ['imageTint', 'color'],
  ['fontSize', 'positive'], ['clip', 'boolean'], ['image', 'asset'],
  ['textAlign', 'textAlign'], ['verticalAlign', 'verticalAlign'],
]);
const bindingProperties = new Map([
  ['bindWidth', 'width'], ['bindVisible', 'visible'], ['bindImage', 'image'],
]);
const validators = {
  string: ['string', isWireText, 'text representable in UIL consumers'],
  color: ['string', value => /^#[0-9a-f]{6}(?:[0-9a-f]{2})?$/i.test(value), 'a hex color (#RRGGBB or #RRGGBBAA)'],
  event: ['string', value => /^[A-Za-z_][A-Za-z0-9_.:-]*$/.test(value), 'an event name'],
  stateKey: ['string', isStateKey, 'a state key'],
  template: ['string', isTextTemplate, 'text with valid {stateKey} references'],
  asset: ['string', value => assetIds.has(value), 'a registered asset ID'],
  number: ['number', Number.isFinite, 'a finite number'],
  nonnegative: ['number', value => Number.isFinite(value) && value >= 0, 'a finite nonnegative number'],
  positive: ['number', value => Number.isFinite(value) && value > 0, 'a finite positive number'],
  integer: ['integer', value => value >= 0 && value <= 2147483647, 'an integer from 0 to 2147483647'],
  columns: ['integer', value => value > 0 && value <= 2147483647, 'a positive 32-bit integer'],
  boolean: ['word', value => ['true', 'false'].includes(value), 'true or false'],
  textAlign: ['word', value => ['left', 'center', 'right'].includes(value), 'left, center or right'],
  verticalAlign: ['word', value => ['top', 'middle', 'bottom'].includes(value), 'top, middle or bottom'],
};

function parse(tokens) {
  let lookahead;
  let nodeCount = 0;
  const peek = () => lookahead ??= tokens.next().value;
  const take = () => {
    const token = peek();
    lookahead = undefined;
    return token;
  };

  function expect(type, value) {
    const token = peek();
    if (token.type !== type || (value !== undefined && token.value !== value)) {
      fail(token, 'unexpected-token', 'Expected ' + (value ?? type) + '.');
    }
    return take();
  }

  function read(rule) {
    const [type, accepts, description] = validators[rule];
    const token = peek();
    const matchesType = type === 'integer' ? token.type === 'number' && token.integer : token.type === type;
    if (!matchesType || !accepts(token.value)
      || (type === 'string' && !isWireText(token.value))) {
      fail(token, 'invalid-value', 'Expected ' + description + '.');
    }
    take();
    if (rule === 'asset') return '../games/assets/ui/' + token.value + '.png';
    if (rule === 'boolean') return token.value === 'true';
    return token.value;
  }

  function parseNode(parentKind, depth = 1) {
    const token = expect('word');
    if (depth > limits.depth) fail(token, 'depth-limit', 'Node nesting is too deep.');
    if (++nodeCount > limits.nodes) fail(token, 'node-limit', 'Too many nodes.');
    const kind = token.value;
    if (!kinds.has(kind) || (parentKind === undefined && kind !== 'panel')) {
      fail(token, 'invalid-node', parentKind === undefined ? 'The root must be a panel.' : 'Unknown node kind.');
    }
    const name = peek().type === 'word' ? take() : undefined;
    expect('{');
    const node = { token, kind, name, x: 0, y: 0, gap: 0, style: {}, bind: {}, children: [] };
    const seen = new Map();
    const childNames = new Set();

    while (peek().type !== '}') {
      if (peek().type === 'word' && kinds.has(peek().value)) {
        if (kind === 'label' || kind === 'icon') fail(peek(), 'invalid-node', 'This node cannot have children.');
        const child = parseNode(kind, depth + 1);
        if (child.name) {
          if (childNames.has(child.name.value)) fail(child.name, 'duplicate-name', 'Sibling names must be unique.');
          childNames.add(child.name.value);
        }
        node.children.push(child);
        continue;
      }
      const property = expect('word');
      const key = property.value;
      if (seen.has(key)) fail(property, 'duplicate-property', 'A property can only be set once per node.');
      seen.set(key, property);
      if (key === 'size' && kind !== 'grid') {
        node.width = read('nonnegative');
        node.height = read('nonnegative');
      } else if (key === 'at' && !stackKinds.has(parentKind) && parentKind !== 'grid') {
        node.x = read('number');
        node.y = read('number');
      } else if (key === 'gap' && stackKinds.has(kind)) {
        node.gap = read('nonnegative');
      } else if (key === 'cells' && kind === 'grid') {
        node.cellsToken = property;
        node.grid = {
          columns: read('columns'), cellWidth: read('nonnegative'), cellHeight: read('nonnegative'),
          gapX: read('nonnegative'), gapY: read('nonnegative'),
        };
      } else if (key === 'text' && textKinds.has(kind)) {
        node.text = read('string');
      } else if (key === 'iconName' && kind === 'icon') {
        node.icon = read('string');
      } else if (key === 'click' && kind === 'button') {
        node.events = { click: read('event') };
      } else if (key === 'bindText' && textKinds.has(kind)) {
        node.bind.text = read('template');
      } else if (bindingProperties.has(key)) {
        node.bind[bindingProperties.get(key)] = read('stateKey');
      } else if (key === 'imageSlice') {
        node.style.imageSlice = [read('integer'), read('integer'), read('integer'), read('integer')];
      } else if (styleProperties.has(key)) {
        node.style[key] = read(styleProperties.get(key));
      } else {
        fail(property, 'invalid-property', 'This property is not allowed on the node.');
      }
      expect(';');
    }
    for (const property of [kind === 'grid' ? 'cells' : 'size', textKinds.has(kind) ? 'text' : null, kind === 'icon' ? 'iconName' : null]) {
      if (property && !seen.has(property)) fail(peek(), 'missing-property', 'Required property: ' + property + '.');
    }
    if (node.style.imageSlice && node.style.image === undefined && node.bind.image === undefined) {
      fail(seen.get('imageSlice'), 'invalid-property', 'imageSlice requires image or bindImage.');
    }
    expect('}');
    return node;
  }

  expect('word', 'ui');
  const name = expect('word').value;
  const viewport = { width: read('positive'), height: read('positive') };
  expect('{');
  const root = parseNode();
  expect('}');
  expect('eof');
  return { name, viewport, root };
}

function lower(node, parentId, index, x = node.x, y = node.y) {
  const id = parentId + '/' + (node.name ? 'n' + node.name.value : 'i' + index);
  const kind = stackKinds.has(node.kind) ? 'panel' : node.kind;
  const { grid } = node;
  let { width, height } = node;
  if (grid) {
    const rows = Math.ceil(node.children.length / grid.columns);
    width = grid.columns * grid.cellWidth + (grid.columns - 1) * grid.gapX;
    height = rows * grid.cellHeight + Math.max(0, rows - 1) * grid.gapY;
    if (!Number.isFinite(width) || !Number.isFinite(height)) {
      fail(node.cellsToken, 'invalid-layout', 'Calculated grid size must be finite.');
    }
  }
  if (!Number.isFinite(x) || !Number.isFinite(y)) {
    fail(node.token, 'invalid-layout', 'Calculated position must be finite.');
  }

  let cursor = 0;
  const children = node.children.map((child, childIndex) => {
    if (grid) {
      const column = childIndex % grid.columns;
      const row = Math.floor(childIndex / grid.columns);
      const cellX = column === 0 ? 0 : column * (grid.cellWidth + grid.gapX);
      const cellY = row === 0 ? 0 : row * (grid.cellHeight + grid.gapY);
      return lower(child, id, childIndex, cellX, cellY);
    }
    if (!stackKinds.has(node.kind)) return lower(child, id, childIndex);
    const horizontal = node.kind === 'row';
    const output = lower(child, id, childIndex, horizontal ? cursor : 0, horizontal ? 0 : cursor);
    cursor += (horizontal ? output.layout.width : output.layout.height) + node.gap;
    return output;
  });
  const result = { id, kind, layout: { x, y, width, height }, style: node.style, children };
  for (const key of ['text', 'icon', 'events', 'grid']) {
    if (node[key] !== undefined) result[key] = node[key];
  }
  if (Object.keys(node.bind).length > 0) result.bind = node.bind;
  return result;
}

export function compileDsl(source) {
  try {
    if (typeof source !== 'string') fail({ offset: 0 }, 'invalid-source', 'DSL source must be a string.');
    if (source.length > limits.sourceBytes || utf8.encode(source).byteLength > limits.sourceBytes) {
      fail({ offset: 0 }, 'source-limit', 'Source exceeds the UTF-8 byte limit.');
    }
    const { name, viewport, root } = parse(tokenize(source));
    const document = { version: 1, name, viewport, root: lower(root, name, 0) };
    if (utf8.encode(JSON.stringify(document)).byteLength > limits.outputBytes) {
      fail(root.token, 'output-limit', 'UIL document exceeds the UTF-8 byte limit.');
    }
    return { ok: true, document };
  } catch (error) {
    if (!(error instanceof DslError)) throw error;
    const { code, message, offset } = error;
    const lines = typeof source === 'string' ? source.slice(0, offset).split(/\r\n?|\n/) : [''];
    const position = { offset, line: lines.length, column: lines.at(-1).length + 1 };
    return { ok: false, diagnostics: [{ code, message, position }] };
  }
}
