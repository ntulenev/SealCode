/** @param {Date} time */
function imageFilename(time) {
  const pad = (/** @type {number} */ value) => String(value).padStart(2, '0');
  const date = [time.getFullYear(), pad(time.getMonth() + 1), pad(time.getDate())].join('-');
  const clock = [time.getHours(), time.getMinutes(), time.getSeconds()].map(pad).join('-');
  return `sealcode-whiteboard_${date}_${clock}.png`;
}

/** Download the diagram as framed in this tab, using the live SVG geometry and theme.
 * @param {SVGSVGElement} svg @param {string} filename */
async function downloadViewport(svg, filename) {
  const width = svg.clientWidth;
  const height = svg.clientHeight;
  const snapshot = /** @type {SVGSVGElement} */ (svg.cloneNode(false));
  snapshot.setAttribute('width', String(width));
  snapshot.setAttribute('height', String(height));
  const style = getComputedStyle(svg);
  snapshot.style.backgroundColor = getComputedStyle(svg.parentElement).backgroundColor;
  snapshot.style.backgroundImage = style.backgroundImage;
  snapshot.style.backgroundSize = style.backgroundSize;

  const layer = svg.firstElementChild;
  const diagram = layer.cloneNode(false);
  snapshot.append(diagram);
  // Detached SVG images have no access to page styles. Freeze the rendered shape styles.
  const properties = ['fill', 'stroke', 'stroke-width', 'stroke-linejoin', 'stroke-linecap',
    'vector-effect', 'font-family', 'font-size', 'font-weight', 'text-anchor'];
  for (const shape of layer.querySelectorAll(':scope > .board-shape')) {
    const copy = /** @type {Element} */ (shape.cloneNode(true));
    diagram.appendChild(copy);
    const originals = [shape, ...shape.querySelectorAll('*')];
    const clones = [copy, ...copy.querySelectorAll('*')];
    originals.forEach((el, i) => {
      const computed = getComputedStyle(el);
      for (const key of properties)
        clones[i].setAttribute(key, computed.getPropertyValue(key));
    });
  }

  const image = new Image();
  const source = new XMLSerializer().serializeToString(snapshot);
  image.src = 'data:image/svg+xml;charset=utf-8,' + encodeURIComponent(source);
  await image.decode();
  const canvas = document.createElement('canvas');
  canvas.width = width;
  canvas.height = height;
  canvas.getContext('2d').drawImage(image, 0, 0);
  const blob = await new Promise((resolve, reject) => canvas.toBlob(
    value => value ? resolve(value) : reject(new Error('PNG encoding failed')), 'image/png'));
  const url = URL.createObjectURL(blob);
  try {
    const link = document.createElement('a');
    link.href = url;
    link.download = filename;
    link.click();
  } finally {
    setTimeout(() => URL.revokeObjectURL(url), 1000);
  }
}

/** @param {HTMLElement} host @param {string} roomId */
export async function mountBoardImageExport(host, roomId) {
  async function allowed() {
    const response = await fetch(`/room/${encodeURIComponent(roomId)}/permissions`, { cache: 'no-store' });
    return response.ok && (await response.json()).CanExportBoardImage === true;
  }
  try {
    if (!await allowed()) return;
  } catch { return; }
  const button = document.createElement('button');
  button.type = 'button';
  button.className = 'ghost';
  button.textContent = '↓ PNG';
  button.title = 'Download visible board as PNG';
  button.setAttribute('aria-label', button.title);
  host.querySelector('.board-controls').append(button);
  const status = host.querySelector('.board-clipboard-status');
  button.addEventListener('click', async () => {
    button.disabled = true;
    status.textContent = '';
    try {
      if (!await allowed()) {
        button.remove();
        status.textContent = 'Sign in as an admin to download a PNG.';
        return;
      }
      await downloadViewport(host.querySelector('.board-canvas'), imageFilename(new Date()));
    } catch {
      status.textContent = 'Could not download the board image. Try again.';
    } finally {
      button.disabled = false;
    }
  });
}
