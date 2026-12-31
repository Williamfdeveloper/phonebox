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
  await expect(page.locator('.w-winder button:visible')).toHaveCount(0);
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
  expect(calls[0].url).toMatch(/\/winder\/action\/winder\.5e0000000001\?.*action=run&motor=2/);
});

test('saving a motor sends only what changed, in the address: the app drops a request body', async ({ page }) => {
  await open(page, config({ control: true }));
  await page.getByLabel('Motor 2: Settings').click();
  const form = page.locator('.wd-form');
  await expect(form.getByLabel('Slow', { exact: true })).toBeChecked();
  await form.getByText('Fast', { exact: true }).click();
  await form.getByLabel('Run (min) +1').click();
  await form.getByLabel('Wait (min) +5').click();
  await form.getByLabel('Steps per turn').fill('4000');
  await page.waitForTimeout(3500); // a reading in between does not take what was typed
  await expect(form.getByLabel('Steps per turn')).toHaveValue('4000');
  await watch(page);
  await form.getByRole('button', { name: 'Save' }).click();
  await expect(form).toHaveCount(0);
  const [call, ...more] = await sent(page);
  expect(more).toEqual([]);
  expect(call.body).toBeNull();
  expect(JSON.parse(new URL(call.url, 'http://x').searchParams.get('change'))).toEqual({ revision: '1', motors: [null, { speed: 'rapido', runMinutes: 4, waitMinutes: 15, steps: 4000 }, null, null] });
  await expect(motor(page, 2)).toContainText('Fast');
});

test("Run in a motor's window saves what was changed first, and Stop does not", async ({ page }) => {
  await open(page, config({ control: true }));
  await page.getByLabel('Motor 2: Settings').click();
  const form = page.locator('.wd-form');
  await form.getByText('Very fast', { exact: true }).click();
  await watch(page);
  await form.getByRole('button', { name: 'Stop' }).click();
  await expect.poll(() => sent(page)).toHaveLength(1);
  await expect(form.getByLabel('Very fast')).toBeChecked();
  await form.getByRole('button', { name: 'Run', exact: true }).click();
  await expect(form).toHaveCount(0);
  const urls = (await sent(page)).map((c) => decodeURIComponent(c.url));
  expect(urls).toHaveLength(3);
  expect(urls[0]).toMatch(/action=stop&motor=2/);
  expect(urls[1]).toContain('"speed":"muito_rapido"');
  expect(urls[2]).toMatch(/action=run&motor=2/);
  await expect(motor(page, 2)).toContainText('Running');
});

test('a motor can be tapped anywhere, also in a small widget, and its minutes stay in range', async ({ page }) => {
  await open(page, config({ control: true }, { size: { w: 5, h: 3 } }));
  await motor(page, 1).locator('.wd-text').click();
  const form = page.locator('.wd-form');
  await expect(page.locator('.wd-panel')).toContainText('Motor 1');
  for (let i = 0; i < 4; i++) await form.getByLabel('Run (min) -1').click();
  await expect(form.getByLabel('Run (min)', { exact: true })).toHaveValue('1');
  await watch(page);
  await form.getByText('All motors of this winder').click();
  await form.getByRole('button', { name: 'Save' }).click();
  await expect(form).toHaveCount(0);
  expect(JSON.parse(new URL((await sent(page))[0].url, 'http://x').searchParams.get('change'))).toEqual({ revision: '1', motors: [{ runMinutes: 1 }, null, null, null], copyFrom: 1, copyTo: 'winder' });
});

test('without the option a tap on a motor opens nothing', async ({ page }) => {
  await open(page, config());
  await motor(page, 1).locator('.wd-text').click();
  await expect(page.locator('.wd-panel')).toHaveCount(0);
});

test('the widget says whether the winder is at work or asleep, and until when', async ({ page }) => {
  await open(page, config());
  const hours = page.locator('.wd-hours');
  await expect(hours).toHaveText('Active until 22:00');
  await page.evaluate(() => {
    const motor = { present: true, fault: false, enabled: true, steps: 3200, speed: 'normal', runMinutes: 3, waitMinutes: 10, state: 'asleep', nextRunSec: null };
    localStorage.setItem('pb-demo-winder', JSON.stringify({ 'winder.5e0000000001': { detecting: false, door: { type: 'none', open: false, openSec: 0 }, time: '23:10', tzOffset: -3, sleepStart: '22:00', sleepEnd: '07:00', asleep: true, resetting: false, revision: '1', motors: [motor, motor, motor, motor] } }));
  });
  await expect(hours).toHaveText('Sleep hours until 07:00');
  await expect(hours).toHaveClass(/asleep/);
  await expect(page.locator('.w-winder .wd-head')).toContainText('23:10');
});

test('the time is sent from the widget itself, and there is no gear', async ({ page }) => {
  await open(page, config({ control: true }));
  await watch(page);
  await page.getByLabel('Send the time to the motors').click();
  await expect.poll(() => sent(page)).toHaveLength(1);
  expect((await sent(page))[0].url).toContain('action=sync');
  await expect(page.locator('.w-winder [data-icon="settings"]')).toHaveCount(0);
});

test('a tap on the sleep line sets the sleep hours and the time zone', async ({ page }) => {
  await open(page, config({ control: true, log: true }));
  await page.locator('.wd-hours').click();
  const form = page.locator('.wd-form');
  await expect(form).toContainText('M1 RUN D=750 T=3');
  await watch(page);
  await form.getByLabel('Sleep from').fill('23:30');
  await form.getByLabel('Time zone').selectOption('-4');
  await form.getByRole('button', { name: 'Save' }).click();
  await expect(form).toHaveCount(0);
  expect(JSON.parse(new URL((await sent(page))[0].url, 'http://x').searchParams.get('change'))).toEqual({ revision: '1', sleepStart: '23:30', tzOffset: -4 });
  await expect(page.locator('.wd-hours')).toHaveText('Active until 23:30');
});

test('equal sleep times are not sent', async ({ page }) => {
  await open(page, config({ control: true }));
  await page.locator('.wd-hours').click();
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

test('a new winder is looked for at winder.local, so only the key has to be entered', async ({ page }) => {
  await open(page, config({}, { winder: { enabled: true, devices: [] } }), '/settings/#s/connections/winder');
  const card = page.locator('#winderCard');
  await card.locator('#winderAdd').click();
  await expect(card.getByLabel('IP address')).toHaveValue('winder.local');
  await expect(card.getByLabel('API key')).toBeFocused();
  await card.locator('#winderAdd').click(); // the name is one winder's: another one outside its group needs its own address
  await expect(card.getByLabel('IP address').nth(1)).toHaveValue('');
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

// ------------------------------------------------------------ several winders, the door and missing motors

const ID = (n) => `winder.5e000000000${n}`;
/** Three winders in one group, the third one off. `change` works on the reports before they are shown. */
async function openGroup(page, options = {}, more = {}, extra = {}) {
  await open(page, config(options, more));
  await page.evaluate(([off, set]) => {
    localStorage.setItem('pb-demo-winder-group', JSON.stringify(['Winder 1', 'Bedroom', 'Winder 3']));
    localStorage.setItem('pb-demo-winder', JSON.stringify({ [off]: 'off', ...set }));
  }, [ID(3), extra]);
  await page.reload();
}
const REPORT = { time: '14:32', tzOffset: -3, sleepStart: '22:00', sleepEnd: '07:00', asleep: false, resetting: false, detecting: false, door: { type: 'no', open: false, openSec: 0 }, revision: '1' };
const M = { present: true, fault: false, enabled: true, steps: 3200, speed: 'normal', runMinutes: 3, waitMinutes: 10, state: 'stopped', nextRunSec: 90 };
const name = (page) => page.locator('.w-winder .wd-name b');

test('one winder at a time: the arrows go round, and a motor that is not there is not shown', async ({ page }) => {
  await openGroup(page, { control: true });
  await expect(name(page)).toHaveText('Winder 1');
  await expect(page.locator('.wd-dots i')).toHaveCount(3);
  await page.getByLabel('Next winder').click();
  await expect(name(page)).toHaveText('Bedroom');
  await expect(page.locator('.wd-motor:visible')).toHaveCount(2);
  await page.getByLabel('Next winder').click();
  await expect(page.locator('.w-winder .wd-head')).toContainText('Off, or not on the network');
  await expect(page.locator('.wd-motor:visible')).toHaveCount(0);
  await page.getByLabel('Next winder').click();
  await expect(name(page)).toHaveText('Winder 1');
  await page.getByLabel('Previous winder').click();
  await expect(name(page)).toHaveText('Winder 3');
  await page.waitForTimeout(3500); // a reading in between stays on the chosen winder
  await expect(name(page)).toHaveText('Winder 3');
});

test('a swipe turns the winders and presses nothing; with one winder it is left to the pages', async ({ page }) => {
  await openGroup(page, { control: true });
  await expect(name(page)).toHaveText('Winder 1');
  await expect(page.locator('.wd-body')).toHaveCSS('touch-action', 'pan-y');
  const at = await motor(page, 1).locator('.wd-rotor').boundingBox();
  const [x, y] = [at.x + at.width / 2, at.y + at.height / 2];
  await page.mouse.move(x + 30, y);
  await page.mouse.down();
  await page.mouse.move(x - 30, y, { steps: 4 });
  await page.mouse.up();
  await expect(name(page)).toHaveText('Bedroom');
  await expect(page.locator('.wd-panel')).toHaveCount(0);
  await open(page, config({ control: true }));
  await expect(page.locator('.wd-body')).toHaveCSS('touch-action', 'pan-x pan-y');
  await expect(page.getByLabel('Next winder')).toBeHidden();
});

test("the pencil changes the shown winder's name", async ({ page }) => {
  await openGroup(page, { control: true });
  await page.getByLabel('Next winder').click();
  await page.setViewportSize({ width: 1024, height: 600 });
  await page.getByLabel('Rename').click();
  await watch(page);
  const field = page.getByLabel('Winder name');
  await expect(field).toHaveValue('Bedroom');
  const at = await field.boundingBox(); // the keyboard takes the lower half
  expect(at.y + at.height).toBeLessThan(300);
  await field.fill('é'.repeat(30)); // 60 bytes: the winder keeps 40
  await page.locator('.wd-form').getByRole('button', { name: 'Save' }).click();
  await expect(page.getByText('Choose a shorter name')).toBeVisible();
  await field.fill('Living room');
  await page.locator('.wd-form').getByRole('button', { name: 'Save' }).click();
  await expect(name(page)).toHaveText('Living room');
  const calls = await sent(page);
  expect(calls).toHaveLength(1);
  expect(calls[0].url).toMatch(/\/winder\/rename\/winder\.5e0000000002\?.*name=Living\+room/);
});

test('settings go to all winders only when asked', async ({ page }) => {
  await openGroup(page, { control: true });
  await motor(page, 2).locator('.wd-text').click();
  const form = page.locator('.wd-form');
  await form.getByText('Very fast', { exact: true }).click();
  await watch(page);
  await form.getByText('All winders').click();
  await form.getByRole('button', { name: 'Save' }).click();
  await expect(form).toHaveCount(0);
  expect(JSON.parse(new URL((await sent(page))[0].url, 'http://x').searchParams.get('change'))).toEqual({ revision: '1', motors: [null, { speed: 'muito_rapido' }, null, null], copyFrom: 2, copyTo: 'group' });
  await page.getByLabel('Next winder').click();
  await expect(motor(page, 1)).toContainText('Very fast');
});

test('with the door open the motors wait, and only Stop works', async ({ page }) => {
  await openGroup(page, { control: true }, {}, { [ID(1)]: { ...REPORT, door: { type: 'no', open: true, openSec: 720 }, motors: [{ ...M, state: 'paused', nextRunSec: null }, M, { ...M, fault: true }, M] } });
  await expect(page.locator('.wd-hours')).toHaveText('Door open for 12m');
  await expect(motor(page, 1)).toContainText('Waiting for the door');
  await expect(motor(page, 3)).toContainText('Did not answer');
  await expect(page.getByLabel('Motor 1: Run')).toBeDisabled();
  await expect(page.getByLabel('Motor 1: Go home')).toBeDisabled();
  await expect(page.getByLabel('Motor 1: Stop')).toBeEnabled();
  await expect(page.locator('.wd-dots i').first()).toHaveClass(/look/);
});

test("the door's switch and the search for motors are in the winder's settings", async ({ page }) => {
  await openGroup(page, { control: true });
  await page.locator('.wd-hours').click();
  const form = page.locator('.wd-form');
  await watch(page);
  await form.getByRole('button', { name: 'Find the motors' }).click();
  await expect(page.getByText('Stop the motors first')).toBeVisible(); // motor 1 runs
  await form.getByLabel('Door switch').selectOption('nc');
  await form.getByRole('button', { name: 'Save' }).click();
  await expect(form).toHaveCount(0);
  expect(JSON.parse(new URL((await sent(page))[1].url, 'http://x').searchParams.get('change'))).toEqual({ revision: '1', door: 'nc' });
});

test("a widget can be for one winder of a group, by the winder's own name", async ({ page }) => {
  await openGroup(page, { winder: 'bedroom' });
  await expect(name(page)).toHaveText('Bedroom');
  await expect(page.getByLabel('Next winder')).toBeHidden();
});

test('on a 7-inch tablet a group fits, also in a narrow widget', async ({ page }) => {
  await page.setViewportSize({ width: 1024, height: 600 });
  for (const size of [{ w: 12, h: 6 }, { w: 6, h: 6 }]) {
    await openGroup(page, { control: true }, { size });
    await expect(motor(page, 1)).toContainText('Running');
    const fit = await page.locator('.wd-body').evaluate((el) => ({ down: el.scrollHeight - el.clientHeight, side: el.scrollWidth - el.clientWidth, name: el.querySelector('.wd-name b').scrollWidth - el.querySelector('.wd-name b').clientWidth }));
    expect(fit.down).toBeLessThanOrEqual(1);
    expect(fit.side).toBeLessThanOrEqual(1);
    expect(fit.name).toBeLessThanOrEqual(1);
  }
});
