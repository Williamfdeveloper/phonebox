import { API, PANEL_HEADERS, api, curPage, h, haptic, icon, pages, shortDur, t, toast, tp } from '../main.js';
import { W } from '../registry.js';
import { every } from './helpers.js';

// ---------------------------------------------------------------- watch winder (QuadWatchWinder)
// The agent asks the winders in Settings › Connections › Watch winders only while a Watch winder widget shows them. This
// reads /api/winder: ids, names, settings and states, never an address or a key. With the widget's control option on (off by
// default) an action or a change goes back as the winder's id, and the agent checks the asking widget and every value again.

const SPEEDS = ['muito_lento', 'lento', 'normal', 'rapido', 'muito_rapido'];
const ERR = (kind) => 'w.winder.err.' + (['notLocal', 'notWinder', 'oldFirmware', 'key'].includes(kind) ? kind : 'network');
const REFUSED = { pc: 'panel.pcNoAnswer', resetting: 'w.winder.resetting', noTime: 'w.winder.noClock', key: ERR('key') };
for (const code of ['asleep', 'disabled', 'changed', 'value', 'offline', 'unknown', 'not-allowed']) REFUSED[code] = 'w.winder.no.' + code;
const TURN = { muito_lento: 9.6, lento: 4.8, normal: 2.4, rapido: 1.2, muito_rapido: .8 }; // seconds a drawn turn takes: the order the motors have
const LIMIT = 20000; // the winder answers a command after its motors' board has it, and a reading may be before it

/** A watch on its rotor. What turns is an element of its own, which the GPU moves without drawing it again (old tablets). The
    ring fills up to the next run. */
function rotor(tag) {
  const el = h(tag, 'wd-rotor');
  el.innerHTML = `<svg viewBox="0 0 200 200" aria-hidden="true"><circle class="wd-well" cx="100" cy="100" r="93"/><circle class="wd-ring" cx="100" cy="100" r="93" pathLength="100" stroke-dasharray="0 100" transform="rotate(-90 100 100)"/></svg>
<svg class="wd-turn" viewBox="0 0 200 200" aria-hidden="true"><circle cx="100" cy="100" r="82" fill="#d9cdb6"/><rect x="76" y="27" width="48" height="146" rx="10" fill="#5a3522"/><path d="M82 34v132M118 34v132" stroke="#8a5a3c" stroke-width="1.5" stroke-dasharray="4 3"/><rect x="139" y="93" width="9" height="14" rx="2.5" fill="#a9b0b4"/><circle cx="100" cy="100" r="42" fill="#c9cfd1"/><circle cx="100" cy="100" r="36" fill="#172a45"/><path d="M100 68v7M100 125v7M68 100h7M125 100h7" stroke="#e8edf0" stroke-width="3" stroke-linecap="round"/><path d="M100 100L86 87" stroke="#fff" stroke-width="4.5" stroke-linecap="round"/><path d="M100 100l20-15" stroke="#fff" stroke-width="3" stroke-linecap="round"/><circle cx="100" cy="100" r="3.5" fill="#d0a95c"/></svg>`;
  return { el, ring: el.querySelector('.wd-ring'), turn: el.querySelector('.wd-turn') };
}

/** Sends one command, never twice. Resolves to null when the winder took it, or to the text that says why not. */
async function send(path, query) {
  const ctl = new AbortController();
  let timer;
  const late = new Promise((done) => { timer = setTimeout(() => { ctl.abort(); done(t(REFUSED.unknown)); }, LIMIT); });
  const work = (async () => {
    try {
      const r = await fetch(`${API}/winder/${path}?${new URLSearchParams(query)}`, { method: 'POST', cache: 'no-store', signal: ctl.signal, headers: { ...PANEL_HEADERS, 'X-PhoneBox-Timeout': String(LIMIT) } });
      if (r.ok) return null;
      const answer = await r.json().catch(() => ({})), code = answer.code || (answer.error === 'offline' ? 'pc' : r.status === 403 ? 'not-allowed' : '');
      return r.status === 429 ? tp('Too many taps. Try again in a moment.') : t(REFUSED[code] || REFUSED.unknown);
    } catch (_) { return t(REFUSED.unknown); }
  })();
  try { return await Promise.race([work, late]); } finally { clearTimeout(timer); }
}

/** What differs between the settings the form was opened on and what it holds now; null when nothing does. */
function changes(was, now) {
  const diff = (a, b) => Object.fromEntries(Object.keys(b).filter((k) => a[k] !== b[k]).map((k) => [k, b[k]]));
  const { motors, copyFirst, ...rest } = now;
  const each = motors.map((m, i) => { const d = diff(was.motors[i], m); return Object.keys(d).length ? d : null; });
  const out = { ...diff(was, rest), ...(each.some(Boolean) ? { motors: each } : {}), ...(copyFirst ? { copyFirst: true } : {}) };
  return Object.keys(out).length ? { revision: was.revision, ...out } : null;
}

/** A window over the panel with a form: what the widget reads meanwhile does not touch what is typed here. `build` gets the
    ways out and gives the form's parts, what it holds now (null when nothing was changed) and what else Save does. */
function openWindow(kind, title, build) {
  const backdrop = h('div', 'session-backdrop'), panel = h('div', 'session-panel wd-panel');
  panel.setAttribute('role', 'dialog');
  panel.setAttribute('aria-modal', 'true');
  panel.setAttribute('aria-label', `${title}: ${kind}`);
  const dismiss = () => { backdrop.remove(); document.removeEventListener('keydown', onKey); };
  const form = h('form', 'wd-form');
  // said here: a WebView does not always show the browser's own message
  const valid = () => {
    const wrong = [...form.elements].find((el) => el.willValidate && !el.checkValidity());
    if (wrong) { toast(wrong.validationMessage, 'err', '', 5); wrong.focus(); }
    return !wrong;
  };
  const { parts, change, store } = build({ dismiss, valid });
  const onKey = (e) => { if (e.key === 'Escape' && !change()) dismiss(); };
  const close = h('button', 'session-close', icon('x'));
  close.type = 'button';
  close.setAttribute('aria-label', t('panel.close'));
  close.addEventListener('click', dismiss);
  // also what the idle return, a rebuilt panel and Back do: none of them takes what was typed
  backdrop.addEventListener('click', (e) => { if (e.target === backdrop && !change()) dismiss(); });
  const save = h('button', 'wd-btn wd-go', t('s.save'));
  save.type = 'submit';
  form.append(...parts.filter(Boolean), h('div', 'wd-save', save));
  form.noValidate = true;
  form.addEventListener('submit', async (e) => {
    e.preventDefault();
    if (!valid()) return;
    if (!change()) return dismiss();
    save.disabled = true;
    // refused: the window stays, with what was typed
    if (await store()) { toast(t('w.winder.saved'), 'ok'); dismiss(); }
    save.disabled = false;
  });
  panel.append(h('div', 'session-panel-head', h('span', null, kind), close), h('h2', null, title), form);
  backdrop.append(panel);
  document.body.append(backdrop);
  document.addEventListener('keydown', onKey);
  close.focus();
}

const input = (type, value, more = {}) => Object.assign(h('input'), { type, required: type !== 'checkbox', ...more, [type === 'checkbox' ? 'checked' : 'value']: value });
const number = (value, min, max) => input('number', value, { min, max, step: 1, inputMode: 'numeric' });
const select = (value, options) => {
  const el = h('select', null, ...options.map(([v, label]) => Object.assign(h('option', null, label), { value: String(v) })));
  el.value = String(value);
  return el;
};
const group = (title, ...fields) => h('fieldset', null, title ? h('legend', null, title) : null, h('div', 'wd-fields', ...fields)); // Chromium 80 has no grid on a fieldset
const field = (key, el) => h('label', el.type === 'checkbox' ? 'wd-check' : null, ...(el.type === 'checkbox' ? [el, t(key)] : [t(key), el]));
const textButton = (label, click, cls = '') => {
  const b = h('button', 'wd-btn' + cls, label);
  b.type = 'button';
  b.addEventListener('click', async () => { b.disabled = true; await click(); b.disabled = false; });
  return b;
};
/** The fields of one motor. The winder's page has no upper limit: a longer time set there can stay. */
const motorFields = (m) => ({
  enabled: input('checkbox', m.enabled), speed: select(m.speed, SPEEDS.map((s) => [s, t('w.winder.speed.' + s)])), steps: number(m.steps, 200, 100000),
  runMinutes: number(m.runMinutes, 1, Math.max(240, m.runMinutes)), waitMinutes: number(m.waitMinutes, 0, Math.max(1440, m.waitMinutes)),
});
const motorValues = (m) => ({ enabled: m.enabled.checked, speed: m.speed.value, steps: +m.steps.value, runMinutes: +m.runMinutes.value, waitMinutes: +m.waitMinutes.value });

/** The sleep hours and the time zone they are in, and the winder's last messages. */
function openHours(winder, command) {
  const was = winder.report, start = input('time', was.sleepStart), end = input('time', was.sleepEnd);
  const zone = select(was.tzOffset, Array.from({ length: 25 }, (_, i) => [i - 12, `UTC${i < 12 ? '−' : '+'}${Math.abs(i - 12)}`]));
  const checkSleep = () => end.setCustomValidity(start.value && start.value === end.value ? t('w.winder.sleepSame') : '');
  start.addEventListener('input', checkSleep);
  end.addEventListener('input', checkSleep);
  openWindow(t('w.winder.settings'), winder.name, () => {
    const change = () => changes(was, { sleepStart: start.value, sleepEnd: end.value, tzOffset: +zone.value, motors: was.motors });
    return {
      change, store: () => command('save', { change: JSON.stringify(change()) }),
      parts: [
        h('div', 'wd-pair', field('w.winder.sleepStart', start), field('w.winder.sleepEnd', end)),
        field('w.winder.tz', zone),
        winder.log?.length ? group(t('w.winder.log'), h('pre', null, winder.log.join('\n'))) : null,
      ],
    };
  });
}

/** One motor: its commands and its own settings, made for a finger. */
function openMotor(winder, n, command) {
  const was = winder.report, m = motorFields(was.motors[n - 1]), copy = input('checkbox', false);
  // the speeds side by side instead of in a list
  const speeds = SPEEDS.map((s) => input('radio', s, { name: 'wd-speed', checked: s === was.motors[n - 1].speed }));
  const speed = h('div', 'wd-speed', ...speeds.map((el) => h('label', null, el, h('span', null, t('w.winder.speed.' + el.value)))));
  speed.setAttribute('role', 'radiogroup');
  speed.setAttribute('aria-label', t('w.winder.speed'));
  // - and + go to the next multiple of the step, within the field's limits
  const stepper = (key, el, step) => {
    const go = (by) => {
      const at = +el.value || 0, next = by > 0 ? Math.floor(at / step) * step + step : Math.ceil(at / step) * step - step;
      el.value = Math.min(+el.max, Math.max(+el.min, next));
      haptic();
    };
    const [less, more] = [['minus', -step], ['plus', step]].map(([look, by]) => {
      const b = textButton(icon(look), () => go(by));
      b.setAttribute('aria-label', `${t(key)} ${by > 0 ? '+' : ''}${by}`);
      return b;
    });
    el.setAttribute('aria-label', t(key));
    return h('div', 'wd-step', h('span', null, t(key)), h('div', null, less, el, more));
  };
  openWindow(winder.name, t('w.winder.motor', { n }), ({ dismiss, valid }) => {
    const change = () => {
      const now = { ...motorValues(m), speed: speeds.find((el) => el.checked)?.value || was.motors[n - 1].speed };
      return changes(was, { copyFirst: copy.checked, motors: was.motors.map((x, i) => (i === n - 1 ? now : x)) });
    };
    const store = () => command('save', { change: JSON.stringify(change()) });
    const act = async (action) => {
      if (await command('action', { action, motor: n })) toast(t('w.winder.sent'), 'ok');
    };
    // it runs as this window shows it: what was changed is saved first
    const run = textButton(t('w.winder.run'), async () => {
      if (!valid() || (change() && !(await store()))) return;
      dismiss();
      await command('action', { action: 'run', motor: n });
    }, ' wd-go');
    return {
      change, store,
      parts: [
        h('div', 'wd-acts', run, textButton(t('w.winder.stop'), () => act('stop')), textButton(t('w.winder.home'), () => act('home'))),
        h('div', 'wd-field', h('span', null, t('w.winder.speed')), speed),
        h('div', 'wd-pair', stepper('w.winder.runMin', m.runMinutes, 1), stepper('w.winder.waitMin', m.waitMinutes, 5)),
        h('div', 'wd-pair', field('w.winder.on', m.enabled), field('w.winder.steps', m.steps)),
        n === 1 ? field('w.winder.copy', copy) : null,
      ],
    };
  });
}

W.winder = {
  needs: ['tick'],
  create(box, { o, page, w }) {
    const control = o.control === true, want = String(o.winder || '').trim().toLowerCase();
    const body = h('div', 'wd-body', h('div', 'empty', t('w.loading')));
    box.classList.toggle('wd-small', w.w < 6 || w.h < 3);
    box.classList.toggle('wd-control', control);
    box.append(body);
    const rows = new Map(); // winder id → its parts, updated in place so a poll never takes a button from under a finger
    const busy = new Set(); // winders with a command on the way
    let shown = '';
    // one winder with room for it: each motor under its watch, four in a row or two by two; else the motors are rows
    const fit = () => {
      const width = body.clientWidth, height = body.clientHeight, two = width < 620;
      box.classList.toggle('wd-two', two);
      box.classList.toggle('wd-slim', width < 540); // the sleep line under the name and the buttons
      box.classList.toggle('wd-wide', width >= 820);
      box.classList.toggle('wd-tall', rows.size === 1 && (two ? width >= 300 && height >= (control ? 520 : 400) : height >= (control ? 290 : 230)));
    };
    if (typeof ResizeObserver === 'function') new ResizeObserver(fit).observe(body);

    const command = async (id, path, query) => {
      if (busy.has(id)) return false;
      haptic();
      busy.add(id);
      paint(id);
      const refused = await send(`${path}/${encodeURIComponent(id)}`, { widget: `${page.id}/${w.id}`, ...query });
      busy.delete(id);
      if (refused) toast(refused, 'err', '', 5);
      paint(id);
      load();
      return !refused;
    };
    const button = (name, label, click) => {
      const b = h('button', 'wd-btn', icon(name));
      b.type = 'button';
      b.setAttribute('aria-label', label);
      b.title = label;
      b.addEventListener('click', click);
      return b;
    };
    const buttons = (id, motor, who) => {
      const [run, stop, home] = [['run', 'play'], ['stop', 'square'], ['home', 'house']].map(([action, look]) =>
        button(look, `${who}: ${t('w.winder.' + action)}`, () => command(id, 'action', motor ? { action, motor } : { action })));
      run.classList.add('wd-go');
      return { el: h('div', 'wd-btns', run, stop, home), run, others: [stop, home] };
    };
    const build = (id) => {
      const name = h('b'), state = h('span'), motors = [];
      // asleep or at work, and until when; with the control option it opens the sleep hours
      const hours = h(control ? 'button' : 'div', 'wd-hours'), r = { id, name, state, motors, hours, el: null, all: null, sync: null, data: null };
      const head = h('div', 'wd-head', h('div', 'wd-text', name, state), hours);
      if (control) {
        hours.type = 'button';
        hours.addEventListener('click', () => { if (r.data?.report) { haptic(); openHours(r.data, (path, query) => command(id, path, query)); } });
        r.all = buttons(id, 0, t('w.winder.all'));
        r.sync = button('clock', t('w.winder.sync'), async () => { if (await command(id, 'action', { action: 'sync' })) toast(t('w.winder.sent'), 'ok'); });
        r.sync.classList.add('wd-sync');
        r.sync.append(h('span', null, t('w.winder.sync')));
        r.all.el.append(r.sync);
        head.append(r.all.el);
      }
      for (let n = 1; n <= 4; n++) {
        const m = { rotor: rotor(control ? 'button' : 'div'), state: h('span'), next: h('span', 'wd-next'), detail: h('span', 'wd-detail'), buttons: control ? buttons(id, n, t('w.winder.motor', { n })) : null };
        m.el = h('div', 'wd-motor', m.rotor.el, h('div', 'wd-text', h('b', null, t('w.winder.motor', { n })), m.state, m.next, m.detail), m.buttons?.el);
        if (control) { // the watch is the button; a finger may land anywhere beside the motor's own buttons
          m.rotor.el.type = 'button';
          m.rotor.el.setAttribute('aria-label', `${t('w.winder.motor', { n })}: ${t('w.winder.settings')}`);
          m.el.addEventListener('click', (e) => {
            if (!r.data?.report || m.buttons.el.contains(e.target)) return;
            haptic();
            openMotor(r.data, n, (path, query) => command(id, path, query));
          });
        }
        motors.push(m);
      }
      r.grid = h('div', 'wd-motors', motors.map((m) => m.el));
      r.el = h('div', 'wd-winder', head, r.grid);
      return r;
    };
    const paint = (id) => {
      const r = rows.get(id), d = r?.data;
      if (!d) return;
      const p = d.state === 'connected' ? d.report : null, held = !p || p.resetting || busy.has(id);
      r.name.textContent = d.name;
      r.state.textContent = d.state === 'error' ? t(ERR(d.errorKind)) : !p ? t('panel.connecting') : p.resetting ? t('w.winder.resetting')
        : p.time ? `${p.time} · ${t('s.cd.connected')}` : t('s.cd.connected');
      r.hours.hidden = !p || p.resetting;
      if (!r.hours.hidden) {
        const look = !p.time ? 'clock' : p.asleep ? 'moon' : 'repeat';
        const text = !p.time ? t('w.winder.noClock') : p.asleep ? t('w.winder.sleepUntil', { time: p.sleepEnd }) : t('w.winder.activeUntil', { time: p.sleepStart });
        r.hours.classList.toggle('asleep', !!p.time && p.asleep);
        if (r.hours.textContent !== text) r.hours.replaceChildren(icon(look), h('span', null, text));
        if (control) { r.hours.setAttribute('aria-label', `${text}: ${t('w.winder.settings')}`); r.hours.disabled = busy.has(id); }
      }
      r.grid.hidden = !p; // old values are not shown as if they were now
      if (r.all) {
        r.all.run.disabled = held || p.asleep || !p.motors.some((m) => m.enabled);
        for (const b of [...r.all.others, r.sync]) b.disabled = held;
      }
      r.motors.forEach((m, i) => {
        const x = p?.motors[i];
        if (!x) return;
        const next = x.state === 'stopped' && x.nextRunSec != null ? t('w.winder.next', { time: shortDur(x.nextRunSec * 1000) }) : null;
        const turns = x.state === 'running' || x.state === 'homing';
        m.el.className = 'wd-motor ' + (turns ? 'running' : x.enabled ? '' : 'off');
        m.rotor.turn.style.animationDuration = `${TURN[x.speed] || 2.4}s`;
        const filled = turns ? 100 : x.nextRunSec == null ? 0 : 100 - x.nextRunSec / ((x.runMinutes + x.waitMinutes) * 60 + 30) * 100;
        m.rotor.ring.setAttribute('stroke-dasharray', `${Math.max(0, Math.min(100, filled))} 100`);
        m.state.textContent = t('w.winder.' + x.state);
        m.next.textContent = next || '';
        m.detail.textContent = `${t('w.winder.speed.' + x.speed)} · ${x.runMinutes} / ${x.waitMinutes} min`;
        if (!m.buttons) return;
        m.buttons.run.disabled = held || p.asleep || !x.enabled;
        for (const b of m.buttons.others) b.disabled = held;
      });
    };
    const say = (key) => { shown = ''; rows.clear(); body.replaceChildren(h('div', 'empty', t(key))); };
    const render = (a) => {
      if (!a) return say('w.unavailable');
      if (!a.enabled) return say('w.winder.turnOn');
      // configured, but none for this phone: a widget not saved yet, or a name no winder has
      if (!a.winders.length) return say(!a.configured ? 'w.winder.none' : want ? 'w.winder.notFound' : 'w.loading');
      const list = a.winders.filter((d) => !want || d.name.toLowerCase() === want);
      if (!list.length) return say('w.winder.notFound');
      const key = JSON.stringify(list.map((d) => d.id));
      if (key !== shown) {
        shown = key;
        rows.clear();
        for (const d of list) rows.set(d.id, build(d.id));
        body.replaceChildren(...[...rows.values()].map((r) => r.el));
        fit();
      }
      for (const d of list) { rows.get(d.id).data = d; paint(d.id); }
    };

    let asked = 0;
    const load = async () => {
      const mine = ++asked, a = await api('/winder').catch(() => null);
      if (mine === asked) render(a); // an answer from before a newer one is not shown
    };
    const visible = () => box.isConnected && !document.hidden && pages[curPage] === page && !box.closest('.stack-item:not(.active)');
    const tick = every(3000, load);
    return { update: () => { if (visible()) tick(); } };
  },
};
