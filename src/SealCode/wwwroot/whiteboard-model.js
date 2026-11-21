/** @typedef {{target: string, side: 'top'|'right'|'bottom'|'left'}} Anchor */
/** @typedef {{startAnchor?: Anchor, endAnchor?: Anchor, id: string, type: string, x: number, y: number, width: number, height: number, text: string}} Shape */
export const shapeTypes = ['rectangle', 'arrow', 'bidirectional-arrow', 'line', 'text', 'database', 'queue', 'ellipse', 'diamond'];

/** Validates untrusted shared data before rendering it in the SVG workspace.
 * @param {unknown} value
 * @returns {value is Shape} */
export function isShape(value) {
  const s = /** @type {Shape} */ (value);
  return !!s && typeof s.id === 'string' && s.id.length <= 100 &&
    [s.startAnchor, s.endAnchor].every(a => a === undefined || (isArrow(s.type) && a &&
      typeof a.target === 'string' && a.target.length <= 100 && sides.includes(a.side))) &&
    shapeTypes.includes(s.type) && typeof s.text === 'string' && s.text.length <= 4000 &&
    [s.x, s.y, s.width, s.height].every((n) => Number.isFinite(n) && Math.abs(n) <= 1e7);
}

/** @type {Anchor['side'][]} */
const sides = ['top', 'right', 'bottom', 'left'];

/** @param {string} type */
export function isArrow(type) {
  return type === 'arrow' || type === 'bidirectional-arrow';
}

/** @param {Shape} shape @param {Anchor['side']} side */
export function port(shape, side) {
  const b = bounds(shape);
  return {
    x: b.x + b.width * (side === 'left' ? 0 : side === 'right' ? 1 : 0.5),
    y: b.y + b.height * (side === 'top' ? 0 : side === 'bottom' ? 1 : 0.5)
  };
}

/** @param {Shape[]} shapes @param {{x:number,y:number}} point @param {number} radius
 * @returns {Anchor | undefined} */
export function nearestAnchor(shapes, point, radius) {
  let anchor;
  for (const shape of shapes) {
    if (isArrow(shape.type) || shape.type === 'line') continue;
    for (const side of sides) {
      const p = port(shape, side);
      const distance = Math.hypot(point.x - p.x, point.y - p.y);
      if (distance <= radius) { radius = distance; anchor = { target: shape.id, side }; }
    }
  }
  return anchor;
}

/** @param {Shape} shape @param {(id: string) => unknown} getTarget */
export function resolveArrow(shape, getTarget) {
  if (!shape.startAnchor && !shape.endAnchor) return shape;
  /** @param {Anchor} anchor */
  function endpoint(anchor) {
    const block = anchor && getTarget(anchor.target);
    return isShape(block) && !isArrow(block.type) && block.type !== 'line' ? port(block, anchor.side) : null;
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
