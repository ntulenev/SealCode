/** @typedef {{target: string, side: 'top'|'right'|'bottom'|'left', fraction?: number}} Anchor */
/** @typedef {{startAnchor?: Anchor, endAnchor?: Anchor, id: string, type: string, x: number, y: number, width: number, height: number, text: string}} Shape */
export const shapeTypes = ['rectangle', 'arrow', 'bidirectional-arrow', 'line', 'text', 'database', 'queue', 'ellipse', 'diamond'];

/** Validates untrusted shared data before rendering it in the SVG workspace.
 * @param {unknown} value
 * @returns {value is Shape} */
export function isShape(value) {
  const s = /** @type {Shape} */ (value);
  return !!s && typeof s.id === 'string' && s.id.length <= 100 &&
    [s.startAnchor, s.endAnchor].every(a => a === undefined || (isArrow(s.type) && a &&
      typeof a.target === 'string' && a.target.length <= 100 && sides.includes(a.side) &&
      (a.fraction === undefined || (Number.isFinite(a.fraction) && a.fraction > 0 && a.fraction < 1)))) &&
    shapeTypes.includes(s.type) && typeof s.text === 'string' && s.text.length <= 4000 &&
    [s.x, s.y, s.width, s.height].every((n) => Number.isFinite(n) && Math.abs(n) <= 1e7);
}

/** @type {Anchor['side'][]} */
const sides = ['top', 'right', 'bottom', 'left'];

/** @param {string} type */
export function isArrow(type) {
  return type === 'arrow' || type === 'bidirectional-arrow';
}

/** Project a position on the bounding box onto the visible outline.
 * @param {Shape} shape @param {Anchor['side']} side @param {number} fraction */
function port(shape, side, fraction = 0.5) {
  const b = bounds(shape);
  const horizontal = side === 'top' || side === 'bottom';
  let dx = horizontal ? 2 * fraction - 1 : side === 'left' ? -1 : 1;
  let dy = horizontal ? (side === 'top' ? -1 : 1) : 2 * fraction - 1;
  if (shape.type === 'ellipse' || shape.type === 'diamond') {
    const scale = shape.type === 'ellipse' ? Math.hypot(dx, dy) : Math.abs(dx) + Math.abs(dy);
    dx /= scale;
    dy /= scale;
  } else if (shape.type === 'database') {
    const rim = b.height ? 2 * Math.min(16, b.height / 5) / b.height : 0;
    dy *= horizontal ? 1 - rim * (1 - Math.sqrt(1 - dx * dx)) : 1 - rim;
  }
  return { x: b.x + (1 + dx) * b.width / 2, y: b.y + (1 + dy) * b.height / 2 };
}

/** @typedef {{x:number, y:number, anchor:Anchor}} AnchorPoint */
/** @param {Shape[]} shapes @returns {AnchorPoint[]} */
export function anchorPoints(shapes) {
  const points = [];
  for (const shape of shapes) {
    if (isArrow(shape.type) || shape.type === 'line') continue;
    for (const side of sides) {
      const length = Math.abs(side === 'top' || side === 'bottom' ? shape.width : shape.height);
      // Subdivision keeps existing slots available as a block grows.
      let divisions = 2;
      while (divisions < 64 && length >= divisions * 80) divisions *= 2;
      for (let i = 1; i < divisions; i++) {
        const fraction = i / divisions;
        const anchor = fraction === 0.5 ? { target: shape.id, side } : { target: shape.id, side, fraction };
        points.push({ ...port(shape, side, fraction), anchor });
      }
    }
  }
  return points;
}

/** @param {Shape} shape @param {(id: string) => unknown} getTarget */
export function resolveArrow(shape, getTarget) {
  if (!shape.startAnchor && !shape.endAnchor) return shape;
  /** @param {Anchor} anchor */
  function endpoint(anchor) {
    const block = anchor && getTarget(anchor.target);
    return isShape(block) && !isArrow(block.type) && block.type !== 'line' ? port(block, anchor.side, anchor.fraction) : null;
  }
  const start = endpoint(shape.startAnchor) ?? shape;
  const end = endpoint(shape.endAnchor) ?? { x: shape.x + shape.width, y: shape.y + shape.height };
  return { ...shape, x: start.x, y: start.y, width: end.x - start.x, height: end.y - start.y };
}

/** @param {Shape[]} shapes */
export function resolveArrows(shapes) {
  const targets = new Map(shapes.map(s => [s.id, s]));
  return shapes.map(shape => resolveArrow(shape, id => targets.get(id)));
}

/** @param {Shape[]} shapes @param {number} offset @param {() => string} newId */
export function copyShapes(shapes, offset, newId) {
  const copies = shapes.map(() => newId());
  const ids = new Map();
  shapes.forEach((shape, i) => ids.set(shape.id, ids.has(shape.id) ? null : copies[i]));
  return resolveArrows(shapes).map((shape, i) => {
    const copy = { ...shape, id: copies[i], x: shape.x + offset, y: shape.y + offset };
    for (const key of /** @type {const} */ (['startAnchor', 'endAnchor'])) {
      const anchor = shape[key];
      if (anchor && ids.get(anchor.target)) copy[key] = { ...anchor, target: ids.get(anchor.target) };
      else delete copy[key];
    }
    return copy;
  });
}

/** @param {Shape} shape */
export function bounds(shape) {
  return {
    x: Math.min(shape.x, shape.x + shape.width),
    y: Math.min(shape.y, shape.y + shape.height),
    width: Math.abs(shape.width), height: Math.abs(shape.height)
  };
}

/** @param {Shape} shape */
export function normalizeShape(shape) {
  return ['arrow', 'bidirectional-arrow', 'line'].includes(shape.type) ? shape : { ...shape, ...bounds(shape) };
}

/** The origin is local to a binding, so undo never tracks a remote participant.
 * @param {import('yjs').Doc} doc
 * @param {() => void} render */
export function bindWhiteboard(doc, render) {
  const scope = doc.getMap('whiteboard');
  scope.observe(render);
  render();
  return { scope, destroy: () => scope.unobserve(render) };
}
