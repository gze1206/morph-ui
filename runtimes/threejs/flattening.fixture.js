export function flatteningFixture() {
  const panel = (id, x, y, width, height, props = {}) => ({
    id, kind: 'panel', layout: {x, y, width, height}, ...props,
  });
  const lower = panel('example/outer/inner/lower', -2.25, 2, 24, 20, {
    style: {background: '#ff0000'}, events: {click: 'lower.click'},
  });
  const upper = panel('example/outer/inner/upper', 5.75, 4, 24, 20, {
    style: {background: '#0000ff80'}, events: {click: 'upper.click'},
  });
  const inner = panel('example/outer/inner', 5, -2, 4, 4, {children: [lower, upper]});
  const outer = panel('example/outer', -0.5, 5, 1, 1, {style: {}, children: [inner]});
  const root = panel('example', 3, 4, 30, 30, {
    style: {clip: true},
    bind: {visible: 'open'},
    children: [outer],
  });
  const document = {version: 1, name: 'Flattening', viewport: {width: 64, height: 48}, root};
  return {document, outer, inner, lower, upper};
}
