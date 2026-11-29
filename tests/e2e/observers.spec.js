import { test, expect } from './fixtures.js';
import { csrf } from './admin-token.js';
import { HubConnectionBuilder, LogLevel } from '@microsoft/signalr';

async function setup(browser, isolatedHost, kind = 'code', observerSettings = {}, withGuestLink = true, extraSettings = {}) {
  const { baseURL } = await isolatedHost({ ConnectionStrings: { SealCode: '' }, Observers: { Enabled: true, ...observerSettings }, ...extraSettings });
  const owner = await browser.newContext({ baseURL });
  const login = await owner.request.post('/admin/login', { headers: await csrf(owner.request), form: { name: 'BrowserAdmin', password: 'browser-pass' } });
  expect(login.ok()).toBe(true);
  const created = await owner.request.post('/admin/rooms', { headers: await csrf(owner.request), data: { Name: 'Guest presentation', Kind: kind, Language: 'sql' } });
  const { RoomId: id } = await created.json();
  let link;
  if (withGuestLink) {
    const response = await owner.request.post(`/room/${id}/observer-link`, { headers: await csrf(owner.request) });
    expect(response.ok()).toBe(true);
    link = (await response.json()).Url;
  }
  const guests = await browser.newContext({ baseURL });
  const editor = await owner.newPage();
  await editor.goto(`/room/${id}`);
  await editor.locator('#displayNameInput').fill('Presenter');
  await editor.locator('#joinBtn').click();
  await expect(editor.locator('#joinOverlay')).toBeHidden();
  const guest = await guests.newPage();
  return { owner, guests, editor, guest, id, link, baseURL };
}

for (const kind of ['code', 'whiteboard']) {
  test(`anonymous ${kind} participants do not request private guest-link controls or log browser errors`, async ({ browser, isolatedHost }) => {
    const { owner, guests, editor, guest, id } = await setup(browser, isolatedHost, kind);
    try {
      const errors = [];
      const managementRequests = [];
      guest.on('pageerror', error => errors.push(error.message));
      guest.on('console', message => { if (message.type() === 'error') errors.push(message.text()); });
      guest.on('request', request => { if (request.url().endsWith('/observer-link')) managementRequests.push(request.url()); });
      const permissions = guest.waitForResponse(response => response.url().endsWith('/permissions'));
      await guest.goto(`/room/${id}`);
      await guest.locator('#displayNameInput').fill('Anonymous participant'); await guest.locator('#joinBtn').click();
      await expect(guest.locator('#joinOverlay')).toBeHidden();
      const discovery = await permissions;
      expect(discovery.status()).toBe(200); expect((await discovery.json()).CanDelete).toBe(false);
      await expect(guest.locator('.observer-link')).toHaveCount(0);
      if (kind === 'code') {
        await guest.evaluate(() => window.monaco.editor.getModels()[0].setValue('SELECT 401;'));
        await expect(editor.locator('.view-lines')).toContainText('SELECT 401;');
      } else {
        await guest.locator('[data-tool="rectangle"]').click();
        const box = await guest.locator('.board-canvas').boundingBox();
        await guest.mouse.move(box.x + 140, box.y + 180); await guest.mouse.down();
        await guest.mouse.move(box.x + 260, box.y + 250); await guest.mouse.up();
        await expect(editor.locator('[data-shape-id]')).toHaveCount(1);
      }
      expect(managementRequests).toEqual([]); expect(errors).toEqual([]);
      // The authenticated management endpoint remains private; discovery does not grant access.
      expect((await guests.request.get(`/room/${id}/observer-link`)).status()).toBe(401);
    } finally { await guests.close(); await owner.close(); }
  });
}

test('guest code link is live, read-only, counted separately and revoked by its owner', async ({ browser, isolatedHost }) => {
  const { owner, guests, editor, guest, id, link } = await setup(browser, isolatedHost);
  try {
    const errors = [];
    guest.on('pageerror', error => errors.push(error.message));
    await guest.goto(link);
    await expect(guest.locator('#watchStatus')).toHaveText('Live · Read only');
    await expect(editor.locator('#observerCount')).toHaveText('👁 1');
    await expect(editor.locator('#participantsList li')).toHaveCount(1);
    await editor.evaluate(() => window.monaco.editor.getModels()[0].setValue('SELECT 42;'));
    await expect(guest.locator('.view-lines')).toContainText('SELECT 42;');
    await guest.screenshot({ path: 'output/observer-review/code-dark.png', fullPage: true });
    await guest.setViewportSize({ width: 390, height: 844 });
    await guest.getByRole('button', { name: 'Switch to light theme' }).click();
    await guest.screenshot({ path: 'output/observer-review/code-mobile-light.png', fullPage: true });
    await guest.locator('.monaco-editor textarea').focus();
    await guest.keyboard.type('FORBIDDEN');
    await guest.keyboard.press('Control+z');
    await expect(guest.locator('.view-lines')).not.toContainText('FORBIDDEN');
    await expect(guest.locator('#deleteRoom')).toHaveCount(0);
    await expect(guest.locator('#languageSelect')).toHaveCount(0);
    expect(await guest.content()).not.toContain(id);
    const insecure = await guests.request.post(`/room/${id}/observer-link`);
    expect(insecure.ok()).toBe(false);
    const forbidden = await guests.request.get(`/room/${id}/observer-link`);
    expect(forbidden.status()).toBe(401);
    await guest.reload();
    await expect(guest.locator('#watchStatus')).toHaveText('Live · Read only');
    await expect(guest.locator('.view-lines')).toContainText('SELECT 42;');
    const revoke = await owner.request.delete(`/room/${id}/observer-link`, { headers: await csrf(owner.request) });
    expect(revoke.ok()).toBe(true);
    await expect(editor.locator('#observerCount')).toBeHidden();
    await expect(guest.locator('#watchStatus')).not.toHaveText('Live · Read only');
    await guest.reload();
    await expect(guest.locator('#watchStatus')).toContainText('unavailable');
    expect(errors).toEqual([]);
  } finally { await guests.close(); await owner.close(); }
});

test('whiteboard guest receives shapes and can pan without drawing or editing labels', async ({ browser, isolatedHost }) => {
  const { owner, guests, editor, guest, link } = await setup(browser, isolatedHost, 'whiteboard');
  try {
    await guest.goto(link);
    await expect(guest.locator('#watchStatus')).toHaveText('Live · Read only');
    await editor.locator('[data-tool="rectangle"]').click();
    const box = await editor.locator('.board-canvas').boundingBox();
    await editor.mouse.move(box.x + 140, box.y + 180);
    await editor.mouse.down(); await editor.mouse.move(box.x + 260, box.y + 250); await editor.mouse.up();
    await expect(guest.locator('[data-shape-id]')).toHaveCount(1);
    await guest.screenshot({ path: 'output/observer-review/whiteboard-dark.png', fullPage: true });
    await expect(guest.locator('[data-tool="rectangle"]')).toBeDisabled();
    await expect(guest.locator('[data-tool="pan"]')).toBeEnabled();
    await guest.locator('.board-canvas').focus();
    await guest.keyboard.press('Control+a'); await guest.keyboard.press('Delete'); await guest.keyboard.press('Enter');
    await expect(guest.getByRole('textbox', { name: 'Element label' })).toHaveCount(0);
    await expect(guest.locator('[data-shape-id]')).toHaveCount(1);
    await expect(editor.locator('[data-shape-id]')).toHaveCount(1);
  } finally { await guests.close(); await owner.close(); }
});

test('full whiteboard fits editors and read-only guests on desktop and mobile', async ({ browser, isolatedHost }, testInfo) => {
  test.setTimeout(120_000);
  const { owner, guests, editor, guest, id, link, baseURL } = await setup(browser, isolatedHost, 'whiteboard');
  const observers = [];
  try {
    const names = ['Anastasia Konstantinova', 'Christopher Montgomery', 'Marianna Alexandrovna', 'AlexandriaMontgomery'.repeat(3) + 'Rose'];
    for (const name of names) {
      const page = await guests.newPage();
      await page.goto(`/room/${id}`);
      await page.locator('#displayNameInput').fill(name);
      await page.locator('#joinBtn').click();
      await expect(page.locator('#connectionStatus')).toHaveText('connected');
    }
    await guest.goto(link);
    await expect(guest.locator('#watchStatus')).toHaveText('Live · Read only');
    // The other 19 guests use the real observer hub without launching extra renderers.
    const capability = new URL(link, baseURL).hash.slice(1);
    for (let i = 1; i < 20; i++) {
      const viewer = new HubConnectionBuilder().withUrl(baseURL + '/observerHub').configureLogging(LogLevel.None).build();
      observers.push(viewer);
      viewer.on('ObserverMessage', () => {});
      await viewer.start();
      await viewer.invoke('JoinObserver', capability);
    }
    await editor.locator('[data-tool="rectangle"]').click();
    const board = await editor.locator('.board-canvas').boundingBox();
    await editor.mouse.move(board.x + 110, board.y + 120);
    await editor.mouse.down();
    await editor.mouse.move(board.x + 270, board.y + 200);
    await editor.mouse.up();
    await editor.keyboard.press('Enter');
    const label = editor.getByRole('textbox', { name: 'Element label' });
    await label.fill('Orders API');
    await label.press('Enter');
    await expect(guest.locator('[data-shape-id]')).toHaveText('Orders API');
    await expect(guest.locator('rect.board-fill')).toHaveAttribute('height', '80');

    const screens = [{ width: 1920, height: 1080 }, { width: 1280, height: 720 }, { width: 375, height: 667 }];
    for (const page of [editor, guest]) {
      const role = page === editor ? 'editor' : 'guest';
      await expect(page.locator('#observerCount')).toHaveText('👁 20');
      await expect(page.locator('#participantsList li')).toHaveCount(5);
      for (const screen of screens) {
        await page.setViewportSize(screen);
        expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBe(screen.width);
        if (screen.width === 375)
          await page.screenshot({ path: testInfo.outputPath(`${role}-standard-mobile.png`), fullPage: true });
      }
      await page.getByRole('button', { name: 'Wide view' }).click();
      for (const screen of screens) {
        await page.setViewportSize(screen);
        const canvas = await page.locator('.board-canvas').boundingBox();
        expect(canvas.x).toBe(0);
        expect(canvas.width).toBe(screen.width);
        expect(canvas.y + canvas.height).toBe(screen.height);
        expect(canvas.y).toBeLessThan(screen.width >= 1920 ? 60 : screen.height / 3);
        expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBe(screen.width);
        await expect(page.locator('#observerCount')).toBeInViewport({ ratio: 1 });
        if (screen.width >= 1280)
          expect(await page.locator('.board-tool-strip').evaluate(el => el.scrollWidth <= el.clientWidth)).toBe(true);
        const roster = page.locator('#participantsList');
        if (screen.width === 1920) {
          expect(await roster.evaluate(el => el.scrollWidth <= el.clientWidth)).toBe(true);
        } else if (screen.width === 375) {
          await roster.locator('li').last().scrollIntoViewIfNeeded();
          await expect(roster.locator('li').last()).toBeInViewport({ ratio: 0.99 });
          await roster.locator('li').first().scrollIntoViewIfNeeded();
          if (page === guest) await page.locator('[data-theme-toggle]').click();
        }
        await page.screenshot({ path: testInfo.outputPath(`${role}-${screen.width}.png`) });
        if (page === editor) {
          const summary = page.locator('.observer-link summary');
          await summary.click();
          for (const name of ['Copy link', 'Disable guest access']) {
            await page.getByRole('button', { name }).click({ trial: true });
            await expect(page.getByRole('button', { name })).toBeInViewport({ ratio: 1 });
          }
          if (screen.width === 375) await page.screenshot({
            path: testInfo.outputPath('editor-mobile-guest-link.png'),
            mask: [page.getByRole('textbox', { name: 'Read-only guest link' })]
          });
          await summary.click();
        }
      }
    }
    await expect(guest.locator('[data-tool="rectangle"]')).toBeDisabled();
    await expect(guest.locator('[data-tool="pan"]')).toBeEnabled();
    await editor.locator('[data-tool="rectangle"]').click();
    const canvas = await editor.locator('.board-canvas').boundingBox();
    await editor.mouse.move(100, canvas.y + 100);
    await editor.mouse.down();
    await editor.mouse.move(220, canvas.y + 180); await editor.mouse.up();
    await expect(guest.locator('[data-shape-id] rect.board-fill[width="120"]')).toHaveCount(1);
  } finally {
    await Promise.all(observers.map(viewer => viewer.stop()));
    await guests.close();
    await owner.close();
  }
});

test('guest link buttons follow creation, reload and revocation without copying an empty link', async ({ browser, isolatedHost }) => {
  const { owner, guests, editor, guest } = await setup(browser, isolatedHost, 'code', {}, false);
  try {
    const copy = editor.getByText('Copy link', { exact: true });
    const disable = editor.getByRole('button', { name: 'Disable guest access', includeHidden: true });
    const input = editor.getByRole('textbox', { name: 'Read-only guest link', includeHidden: true });
    const mockClipboard = () => {
      window.copiedLinks = [];
      Object.defineProperty(navigator, 'clipboard', { configurable: true,
        value: { writeText: async value => window.copiedLinks.push(value) } });
    };
    await editor.addInitScript(mockClipboard);
    await editor.evaluate(mockClipboard);
    await editor.getByText('Guest link', { exact: true }).click();
    for (const width of [1440, 390]) {
      await editor.setViewportSize({ width, height: 900 });
      await expect(copy).toBeHidden(); await expect(copy).toBeDisabled();
      await expect(disable).toBeHidden(); await expect(disable).toBeDisabled();
      await expect(input).toBeHidden();
      await editor.screenshot({ path: `output/observer-review/no-guest-link-${width}.png`, fullPage: true });
    }
    await copy.dispatchEvent('click');
    expect(await editor.evaluate(() => window.copiedLinks)).toEqual([]);
    await expect(editor.getByText('Guest link copied.', { exact: true })).toHaveCount(0);
    editor.on('dialog', dialog => dialog.accept());
    await editor.getByRole('button', { name: 'Create / replace link' }).click();
    await expect(copy).toBeVisible(); await expect(copy).toBeEnabled();
    await expect(disable).toBeVisible(); await expect(disable).toBeEnabled();
    await copy.click();
    await expect.poll(() => editor.evaluate(() => window.copiedLinks)).toEqual([await input.inputValue()]);
    const originalLink = await input.inputValue();
    await guest.goto(originalLink);
    await expect(guest.locator('#watchStatus')).toHaveText('Live · Read only');
    const rotations = [];
    editor.on('request', request => {
      if (request.method() === 'POST' && request.url().endsWith('/observer-link')) rotations.push(request.url());
    });
    await editor.reload();
    await editor.locator('#displayNameInput').fill('Presenter');
    await editor.locator('#joinBtn').click();
    await expect(editor.locator('#joinOverlay')).toBeHidden();
    await editor.getByText('Guest link', { exact: true }).click();
    await expect(copy).toBeVisible(); await expect(copy).toBeEnabled();
    await expect(input).toHaveValue(originalLink);
    await copy.click();
    await expect.poll(() => editor.evaluate(() => window.copiedLinks)).toEqual([originalLink]);
    expect(rotations).toEqual([]);
    await expect(editor.locator('#observerCount')).toHaveText('👁 1');
    await editor.evaluate(() => window.monaco.editor.getModels()[0].setValue('SELECT 7;'));
    await expect(guest.locator('.view-lines')).toContainText('SELECT 7;');
    await expect(disable).toBeVisible(); await expect(disable).toBeEnabled();
    await disable.click();
    await expect(editor.getByText('Guest access disabled.', { exact: true })).toBeVisible();
    await expect(copy).toBeHidden(); await expect(disable).toBeHidden();
    await editor.reload();
    await editor.locator('#displayNameInput').fill('Presenter');
    await editor.locator('#joinBtn').click();
    await expect(editor.locator('#joinOverlay')).toBeHidden();
    await editor.getByText('Guest link', { exact: true }).click();
    await expect(copy).toBeHidden(); await expect(disable).toBeHidden();
  } finally { await guests.close(); await owner.close(); }
});

for (const action of ['revoke', 'replace']) {
  test(`a second owner tab automatically updates its link and buttons after ${action}`, async ({ browser, isolatedHost }) => {
    const { owner, guests, editor, guest, id } = await setup(browser, isolatedHost);
    try {
      const second = await owner.newPage();
      await second.goto(`/room/${id}`);
      await second.locator('#displayNameInput').fill('Second owner tab');
      await second.locator('#joinBtn').click();
      await expect(second.locator('#joinOverlay')).toBeHidden();
      for (const page of [editor, second]) await page.getByText('Guest link', { exact: true }).click();
      const input = second.getByRole('textbox', { name: 'Read-only guest link', includeHidden: true });
      const original = await input.inputValue();
      expect(original).toContain('/watch#');
      await second.evaluate(() => {
        window.copiedLinks = [];
        Object.defineProperty(navigator, 'clipboard', { configurable: true,
          value: { writeText: async value => window.copiedLinks.push(value) } });
      });
      let replacement;
      if (action === 'revoke') {
        await editor.getByRole('button', { name: 'Disable guest access' }).click();
        await expect(editor.getByText('Guest access disabled.', { exact: true })).toBeVisible();
      } else {
        editor.on('dialog', dialog => dialog.accept());
        await editor.getByRole('button', { name: 'Create / replace link' }).click();
        await expect(editor.getByText('Guest link ready. Copy and share it.', { exact: true })).toBeVisible();
        replacement = await editor.getByRole('textbox', { name: 'Read-only guest link' }).inputValue();
        expect(replacement).not.toBe(original);
      }
      if (action === 'revoke') {
        await expect(second.getByText('Guest access disabled.', { exact: true })).toBeVisible();
        await expect(second.getByText('Copy link', { exact: true })).toBeHidden();
        await expect(second.getByText('Disable guest access', { exact: true })).toBeHidden();
        await expect(input).toHaveValue('');
        await second.getByText('Copy link', { exact: true }).dispatchEvent('click');
        expect(await second.evaluate(() => window.copiedLinks)).toEqual([]);
      } else {
        await expect(input).toHaveValue(replacement);
        await expect(second.getByText('Copy link', { exact: true })).toBeEnabled();
        await second.getByText('Copy link', { exact: true }).click();
        await expect(second.getByText('Guest link copied.', { exact: true })).toBeVisible();
        expect(await second.evaluate(() => window.copiedLinks)).toEqual([replacement]);
        await expect(input).toHaveValue(replacement);
        await guest.goto(replacement);
        await expect(guest.locator('#watchStatus')).toHaveText('Live · Read only');
      }
      const expired = await guests.newPage();
      await expired.goto(original);
      await expect(expired.locator('#watchStatus')).toContainText('unavailable');
    } finally { await guests.close(); await owner.close(); }
  });
}

test('owner and super-admin profiles reconcile creation, concurrent rotations, counters, revoke and lost permissions', async ({ browser, isolatedHost }) => {
  const { owner, guests, editor, guest, id, baseURL } = await setup(browser, isolatedHost, 'code', {}, false, {
    AdminUsers: [
      { Name: 'BrowserAdmin', Password: 'browser-pass', IsSuperAdmin: false },
      { Name: 'Root', Password: 'root-pass', IsSuperAdmin: true },
      { Name: 'Other', Password: 'other-pass', IsSuperAdmin: false }
    ]
  });
  const root = await browser.newContext({ baseURL });
  const stranger = await browser.newContext({ baseURL });
  try {
    expect((await root.request.post('/admin/login', { headers: await csrf(root.request), form: { name: 'Root', password: 'root-pass' } })).ok()).toBe(true);
    expect((await stranger.request.post('/admin/login', { headers: await csrf(stranger.request), form: { name: 'Other', password: 'other-pass' } })).ok()).toBe(true);
    const admin = await root.newPage();
    const denied = await stranger.newPage();
    for (const [page, name] of [[admin, 'Super admin'], [denied, 'Other admin']]) {
      await page.goto(`/room/${id}`);
      await page.locator('#displayNameInput').fill(name); await page.locator('#joinBtn').click();
      await expect(page.locator('#joinOverlay')).toBeHidden();
    }
    await expect(denied.locator('.observer-link')).toHaveCount(0);
    for (const page of [editor, admin]) await page.getByText('Guest link', { exact: true }).click();
    const ownerInput = editor.getByRole('textbox', { name: 'Read-only guest link', includeHidden: true });
    const rootInput = admin.getByRole('textbox', { name: 'Read-only guest link', includeHidden: true });
    await expect(rootInput).toBeHidden();
    editor.on('dialog', dialog => dialog.accept()); admin.on('dialog', dialog => dialog.accept());
    await editor.getByRole('button', { name: 'Create / replace link' }).click();
    await expect(ownerInput).toBeVisible();
    const created = await ownerInput.inputValue();
    // Separate browser contexts cannot exchange BroadcastChannel messages: polling must converge.
    await expect(rootInput).toHaveValue(created);
    await expect(admin.getByText('Copy link', { exact: true })).toBeVisible();
    await guest.goto(created); await expect(guest.locator('#watchStatus')).toHaveText('Live · Read only');
    for (const page of [editor, admin]) await expect(page.locator('#observerCount')).toHaveText('👁 1');
    await Promise.all([
      editor.getByRole('button', { name: 'Create / replace link' }).click(),
      admin.getByRole('button', { name: 'Create / replace link' }).click()
    ]);
    await expect.poll(async () => {
      const response = await owner.request.get(`/room/${id}/observer-link`);
      const current = new URL((await response.json()).Url, baseURL).href;
      return (await ownerInput.inputValue()) === current && (await rootInput.inputValue()) === current && current !== created;
    }).toBe(true);
    await expect(guest.locator('#watchStatus')).toContainText('unavailable');
    for (const page of [editor, admin]) await expect(page.locator('#observerCount')).toBeHidden();
    await admin.getByRole('button', { name: 'Disable guest access' }).click();
    for (const page of [editor, admin]) {
      await expect(page.getByText('Copy link', { exact: true })).toBeHidden();
      await expect(page.getByText('Disable guest access', { exact: true })).toBeHidden();
    }
    // A previously authorized tab must clear the capability after its identity loses ownership.
    expect((await owner.request.post('/admin/login', { headers: await csrf(owner.request), form: { name: 'Other', password: 'other-pass' } })).ok()).toBe(true);
    await expect(editor.locator('.observer-link')).toBeHidden();
    await expect(ownerInput).toHaveValue('');
  } finally { await root.close(); await stranger.close(); await guests.close(); await owner.close(); }
});

test('owner can generate a distinct guest link from the room UI', async ({ browser, isolatedHost }) => {
  const { owner, guests, editor, guest, id } = await setup(browser, isolatedHost);
  try {
    await editor.setViewportSize({ width: 390, height: 844 });
    await editor.getByText('Guest link', { exact: true }).click();
    editor.on('dialog', dialog => dialog.accept());
    await editor.getByRole('button', { name: 'Create / replace link' }).click();
    const input = editor.getByRole('textbox', { name: 'Read-only guest link' });
    await expect(input).toBeVisible();
    const bounds = await input.boundingBox();
    expect(bounds.x).toBeGreaterThanOrEqual(16);
    expect(bounds.x + bounds.width).toBeLessThanOrEqual(374);
    const link = await input.inputValue();
    expect(link).toContain('/watch#'); expect(link).not.toContain(id);
    await guest.goto(link);
    await expect(guest.locator('#watchStatus')).toHaveText('Live · Read only');
    await editor.getByRole('button', { name: 'Disable guest access' }).click();
    await expect(editor.getByText('Guest access disabled.', { exact: true })).toBeVisible();
    await expect(editor.locator('#observerCount')).toBeHidden();
  } finally { await guests.close(); await owner.close(); }
});

for (const scope of ['room', 'server']) {
  test(`guest ${scope} capacity rejection remains visible while reconnecting`, async ({ browser, isolatedHost }) => {
    const maxConnections = scope === 'room' ? 2 : 1;
    const { owner, guests, guest, link } = await setup(browser, isolatedHost, 'code', {
      MaxPerRoom: 1, MaxConnections: maxConnections, MaxConnectionsPerSource: maxConnections
    });
    try {
      await guest.goto(link);
      await expect(guest.locator('#watchStatus')).toHaveText('Live · Read only');
      const rejected = await guests.newPage();
      await rejected.goto(link);
      await expect(rejected.locator('#watchStatus')).toContainText('guest limit');
      await expect(guest.locator('#watchStatus')).toHaveText('Live · Read only');
    } finally { await guests.close(); await owner.close(); }
  });
}
