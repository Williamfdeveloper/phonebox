// The Watch winder widget and Settings › Connections › Watch winders. The demo answers as the agent would, from a made-up winder.
const { test, expect } = require('@playwright/test');

const WINDER = { enabled: true, devices: [{ id: 'winder', name: 'Winder', host: '192.168.1.90', port: 80, apiKey: 'demo' }] };
const config = (options = {}, { winder = WINDER, size = { w: 8, h: 6 } } = {}) => ({
  night: { enabled: false }, rules: [], shortcuts: [], display: { language: 'en' }, winder,
  pages: [{ id: 'one', title: 'One', widgets: [{ id: 'w', type: 'winder', x: 0, y: 0, ...size, options }] }],
});
async function open(page, cfg, at = '/panel/') {
  await page.goto('/panel/');
  await page.evaluate((c) => { localStorage.clear(); localStorage.setItem('pb-demo-config', JSON.stringify(c)); }, cfg);
  await page.goto(at);
  await page.reload();
}
const motor = (page, n) => page.locator('.w-winder .wd-motor').nth(n - 1);
/** Records every command and, with an answer given, refuses it. */
const watch = (page, answer = null) => page.evaluate((a) => {
  const real = window.fetch.bind(window);
  window.__sent = [];
  window.fetch = (url, init) => {
    if (init?.method !== 'POST' || !String(url).includes('/winder/')) return real(url, init);
    window.__sent.push({ url: String(url), body: init.body ?? null });
    return a ? Promise.resolve(new Response(JSON.stringify({ code: a.code }), { status: a.status })) : real(url, init);
  };
}, answer);
const sent = (page) => page.evaluate(() => window.__sent);

test('without the option the widget only shows the motors', async ({ page }) => {
  await open(page, config());
  await expect(motor(page, 1)).toContainText('Running');
  await expect(motor(page, 2)).toContainText('next run in');
  await expect(motor(page, 4)).toContainText('Turned off');
  await expect(page.locator('.w-winder button')).toHaveCount(0);
});

test('running a motor sends one command, for that motor', async ({ page }) => {
  await open(page, config({ control: true }));
  await expect(motor(page, 2)).toContainText('Stopped');
  await expect(page.getByLabel('Motor 4: Run')).toBeDisabled();
  await watch(page);
  await page.getByLabel('Motor 2: Run').click();
  await expect(motor(page, 2)).toContainText('Running');
  const calls = await sent(page);
  expect(calls).toHaveLength(1);
  expect(calls[0].url).toMatch(/\/winder\/action\/winder\?.*action=run&motor=2/);
});

test('saving sends only what changed, in the address: the app drops a request body', async ({ page }) => {
  await open(page, config({ control: true, log: true }));
  await page.getByLabel('Settings', { exact: true }).click();
  const form = page.locator('.wd-form');
  await expect(form).toContainText('M1 RUN D=750 T=3');
  await form.getByLabel('Steps per turn').nth(1).fill('4000');
  await page.waitForTimeout(3500); // a reading in between does not take what was typed
  await expect(form.getByLabel('Steps per turn').nth(1)).toHaveValue('4000');
  await watch(page);
  await form.getByRole('button', { name: 'Save' }).click();
  await expect(form).toHaveCount(0);
  const [call] = await sent(page);
  expect(call.body).toBeNull();
  expect(JSON.parse(new URL(call.url, 'http://x').searchParams.get('change'))).toEqual({ revision: '1', motors: [null, { steps: 4000 }, null, null] });
});

test('equal sleep times are not sent', async ({ page }) => {
  await open(page, config({ control: true }));
  await page.getByLabel('Settings', { exact: true }).click();
  await watch(page);
  await page.getByLabel('Sleep until').fill('22:00');
  await page.locator('.wd-form').getByRole('button', { name: 'Save' }).click();
  await expect(page.getByText("The two sleep times must be different")).toBeVisible();
  await page.locator(".session-backdrop").click({ position: { x: 2, y: 2 } }); // a stray tap keeps what was typed
  await expect(page.locator('.wd-form')).toBeVisible();
  expect(await sent(page)).toEqual([]);
});

for (const [status, code, text] of [[409, 'changed', 'changed somewhere else'], [504, 'unknown', 'did not confirm'], [502, 'offline', 'Nothing was sent'], [502, 'key', 'does not accept the API key'], [429, 'rate', 'Too many taps']]) {
  test(`a command refused as ${code} says why`, async ({ page }) => {
    await open(page, config({ control: true }));
    await expect(page.getByLabel('Motor 2: Run')).toBeEnabled();
    await watch(page, { status, code });
    await page.getByLabel('Motor 2: Run').click();
    await expect(page.getByText(text)).toBeVisible();
    expect(await sent(page)).toHaveLength(1);
  });
}

test('a word for each thing that is missing', async ({ page }) => {
  for (const [cfg, text] of [
    [config({ winder: 'Nobody' }), 'No winder with this name'],
    [config({}, { winder: { enabled: true, devices: [] } }), 'Add a winder in Settings'],
    [config({}, { winder: { ...WINDER, enabled: false } }), 'Turn on the watch winders in Settings'],
  ]) {
    await open(page, cfg);
    await expect(page.locator('.w-winder')).toContainText(text);
  }
});

test('the settings page never shows the saved key and stops at four winders', async ({ page }) => {
  await open(page, config(), '/settings/#s/connections/winder');
  const card = page.locator('#winderCard');
  await expect(card.getByLabel('API key')).toHaveValue('');
  await expect(card.getByLabel('API key')).toHaveAttribute('placeholder', '••••••••');
  await card.getByRole('button', { name: 'Test' }).click();
  await expect(card.getByText('Watch winder found')).toBeVisible();
  for (let i = 0; i < 3; i++) await card.locator('#winderAdd').click();
  await expect(card.locator('.winder-device')).toHaveCount(4);
  await expect(card.locator('#winderAdd')).toBeDisabled();
});

test("on a 7-inch tablet a motor's text has room beside its buttons", async ({ page }) => {
  await page.setViewportSize({ width: 1024, height: 600 });
  await open(page, config({ control: true }, { size: { w: 12, h: 6 } }));
  await expect(motor(page, 2)).toContainText('next run in');
  const width = await motor(page, 2).locator('.wd-text').evaluate((el) => el.getBoundingClientRect().width);
  expect(width).toBeGreaterThan(130);
});

test('with room for it each motor stands under its watch, and only a motor that runs turns', async ({ page }) => {
  await page.setViewportSize({ width: 1024, height: 600 });
  await open(page, config({ control: true }, { size: { w: 12, h: 6 } }));
  await expect(motor(page, 1)).toContainText('Running');
  const seen = await page.locator('.w-winder .wd-motor').evaluateAll((all) => all.map((el) => {
    const r = el.querySelector('.wd-rotor').getBoundingClientRect(), b = el.querySelector('.wd-btns').getBoundingClientRect();
    return { top: Math.round(el.getBoundingClientRect().top), rotor: Math.min(r.width, r.height), under: b.top >= r.bottom, turns: getComputedStyle(el.querySelector('.wd-turn')).animationName !== 'none' };
  }));
  expect(new Set(seen.map((m) => m.top)).size).toBe(1);
  for (const m of seen) { expect(m.rotor).toBeGreaterThan(100); expect(m.under).toBe(true); }
  expect(seen.map((m) => m.turns)).toEqual([true, false, false, false]);
  expect(await page.locator('.wd-body').evaluate((el) => el.scrollHeight - el.clientHeight)).toBeLessThanOrEqual(1);
});

test('reduced motion keeps the watches still', async ({ page }) => {
  await page.emulateMedia({ reducedMotion: 'reduce' });
  await open(page, config());
  await expect(motor(page, 1)).toContainText('Running');
  expect(await motor(page, 1).locator('.wd-turn').evaluate((el) => getComputedStyle(el).animationName)).toBe('none');
});

test('a narrow, tall widget puts the watches two by two', async ({ page }) => {
  await page.setViewportSize({ width: 412, height: 860 });
  await open(page, config({ control: true }, { size: { w: 12, h: 6 } }));
  await expect(motor(page, 1)).toContainText('Running');
  const at = await page.locator('.w-winder .wd-motor').evaluateAll((all) => all.map((el) => { const r = el.getBoundingClientRect(); return [Math.round(r.left), Math.round(r.top)]; }));
  expect([new Set(at.map((p) => p[0])).size, new Set(at.map((p) => p[1])).size]).toEqual([2, 2]);
  const rotor = await motor(page, 1).locator('.wd-rotor').evaluate((el) => Math.min(el.clientWidth, el.clientHeight));
  expect(rotor).toBeGreaterThan(100);
  expect(await page.locator('.wd-body').evaluate((el) => el.scrollHeight - el.clientHeight)).toBeLessThanOrEqual(1);
});
