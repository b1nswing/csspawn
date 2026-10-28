'use strict';
// InstaSmoke skin picker. Shows your WeaponPaints loadout one side at a time, laid out like the
// buy menu, and saves changes through api.php (which also refreshes you in game).

const T = 2, CT = 3;  // WeaponPaints team numbers
const SIDE_NAME = { [T]: 'T', [CT]: 'CT' };

// Buy-menu order, by weapon definition index.
const SECTIONS = [
  { id: 'pistols', title: 'Pistols', weapons: [4, 32, 61, 36, 63, 30, 3, 2, 1, 64, 31] },
  { id: 'smgs', title: 'SMGs', weapons: [17, 34, 33, 23, 24, 19, 26] },
  { id: 'rifles', title: 'Rifles', weapons: [13, 10, 7, 16, 60, 40, 39, 8, 9, 11, 38] },
  { id: 'heavy', title: 'Heavy', weapons: [35, 25, 29, 27, 14, 28] },
];
// Weapons only one side can buy; everything else is shown on both sides.
const ONLY_SIDE = {
  4: T, 30: T, 7: T, 13: T, 39: T, 17: T, 29: T, 11: T,
  32: CT, 61: CT, 3: CT, 10: CT, 16: CT, 60: CT, 8: CT, 34: CT, 27: CT, 38: CT,
};
const EXTERIORS = [
  { min: 0, name: 'Factory New', short: 'FN' },
  { min: 0.07, name: 'Minimal Wear', short: 'MW' },
  { min: 0.15, name: 'Field-Tested', short: 'FT' },
  { min: 0.38, name: 'Well-Worn', short: 'WW' },
  { min: 0.45, name: 'Battle-Scarred', short: 'BS' },
];
const DEFAULT_KNIFE = 'weapon_knife';
const DEFAULT_KNIFE_IMAGE = 'https://raw.githubusercontent.com/Nereziel/cs2-WeaponPaints/main/website/img/skins/weapon_knife.png';

const state = {
  me: null,
  items: null,
  loadout: null,
  side: stored('side', T),
  both: stored('both', true),  // save changes to both sides
};

const $ = (selector, root = document) => root.querySelector(selector);
const $$ = (selector, root = document) => [...root.querySelectorAll(selector)];
const esc = value => String(value ?? '').replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
const key = id => String(id ?? '');  // choice IDs are numbers, model names, or null (= default)
const art = (image, extra = '') => `<span class="art ${extra}">${image ? `<img src="${esc(image)}" alt="" loading="lazy">` : ''}</span>`;

function stored(name, fallback) {
  try {
    const value = localStorage.getItem(`skins.${name}`);
    return value === null ? fallback : JSON.parse(value);
  } catch {
    return fallback;
  }
}

function store(name, value) {
  try { localStorage.setItem(`skins.${name}`, JSON.stringify(value)); } catch { /* private window */ }
}

async function api(action, body) {
  const response = await fetch(`api.php?action=${action}`, body && {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify(body),
  });
  const data = await response.json().catch(() => ({}));
  if (!response.ok) throw new Error(data.error || `Request failed (${response.status})`);
  return data;
}

// Broken item images collapse to an empty frame instead of a broken-image icon.
document.addEventListener('error', e => {
  if (e.target instanceof HTMLImageElement) e.target.classList.add('broken');
}, true);

main();

async function main() {
  try {
    state.me = await api('me');
    if (!state.me.steamid) return renderLogin();
    const lists = await Promise.all(['skins', 'gloves', 'agents', 'music', 'collectibles']
      .map(set => fetch(`data.php?set=${set}`).then(r => r.json())));
    state.items = indexItems(...lists);
    await reloadLoadout();
  } catch (e) {
    $('#app').innerHTML = `<p class="notice">Couldn't load the skin picker: ${esc(e.message)}</p>`;
  }
}

async function reloadLoadout() {
  state.loadout = await api('loadout');
  render();
}

// ---- Item lists ------------------------------------------------------------------------------

const itemName = full => full.split('|')[0].replace('★', '').trim();
const finishName = full => (full.includes('|') ? full.slice(full.indexOf('|') + 1) : full).trim();
const isKnife = name => name === 'weapon_bayonet' || name.startsWith('weapon_knife');
const byName = (a, b) => a.name.localeCompare(b.name);

function indexItems(skins, gloves, agents, music, pins) {
  const weapons = new Map();  // defindex -> { defindex, className, name, image, finishes }
  for (const s of skins) {
    const defindex = +s.weapon_defindex, paint = +s.paint;
    let weapon = weapons.get(defindex);
    if (!weapon) {
      weapon = { defindex, className: s.weapon_name, name: itemName(s.paint_name), image: '', finishes: [] };
      weapons.set(defindex, weapon);
    }
    if (paint === 0) weapon.image = s.image;  // the vanilla look
    else weapon.finishes.push({ id: paint, name: finishName(s.paint_name), image: s.image });
  }

  const gloveTypes = new Map();  // defindex -> { defindex, name, image, finishes }
  for (const g of gloves) {
    const defindex = +g.weapon_defindex;
    if (!defindex) continue;  // "Gloves | Default"
    let type = gloveTypes.get(defindex);
    if (!type) {
      type = { defindex, name: itemName(g.paint_name), image: g.image, finishes: [] };
      gloveTypes.set(defindex, type);
    }
    type.finishes.push({ id: +g.paint, name: finishName(g.paint_name), image: g.image });
  }

  return {
    weapons,
    knives: [...weapons.values()].filter(w => isKnife(w.className)).sort(byName),
    gloveTypes: [...gloveTypes.values()].sort(byName),
    agents: agents.filter(a => a.model !== 'null').map(a => ({
      id: a.model, team: +a.team, name: itemName(a.agent_name), sub: finishName(a.agent_name), image: a.image,
    })),
    music: music.map(m => ({ id: +m.id, name: m.name.replace(/^Music Kit \|\s*/, ''), image: m.image })),
    pins: pins.map(p => ({ id: +p.id, name: p.name, image: p.image })),
  };
}

// ---- Loadout lookups (for the side being viewed) -----------------------------------------------

const teamsToSave = () => (state.both ? [T, CT] : [state.side]);
const savedFinish = defindex => state.loadout.skins.find(r => r.team === state.side && r.defindex === defindex);
const exterior = wear => EXTERIORS.findLast(x => wear >= x.min) ?? EXTERIORS[0];
const equippedKnife = () => state.items.knives.find(k => k.className === state.loadout.knife[state.side]);
const equippedGloves = () => state.items.gloveTypes.find(g => g.defindex === state.loadout.gloves[state.side]);

// The finish saved for a weapon, knife or glove type, if it's one we know.
function finishOf(item) {
  const row = item && savedFinish(item.defindex);
  const finish = row && item.finishes.find(f => f.id === row.paint);
  return finish ? { ...finish, row } : null;
}

// ---- Page ------------------------------------------------------------------------------------

function renderLogin() {
  $('#app').innerHTML = `
    <div class="login">
      <div class="login-card">
        <div class="brand big">InstaSmoke <span>Skins</span></div>
        <p>Pick knives, gloves, agents and weapon finishes for the InstaSmoke practice server.
           Only players on that server see them; your real inventory doesn't change.</p>
        <a class="button primary" href="auth.php">Sign in through Steam</a>
        <p class="fine">Steam only tells this page your SteamID.</p>
      </div>
    </div>`;
}

function render() {
  document.body.dataset.team = state.side;
  const { me } = state;
  const scrollY = window.scrollY;
  $('#app').innerHTML = `
    <header class="topbar">
      <div class="brand">InstaSmoke <span>Skins</span></div>
      <div class="side-switch" role="group" aria-label="Side">
        ${[T, CT].map(team => `
          <button type="button" data-side="${team}" aria-pressed="${team === state.side}">${SIDE_NAME[team]}</button>`).join('')}
      </div>
      <label class="toggle">
        <input type="checkbox" id="both" ${state.both ? 'checked' : ''}>
        <span>Save to both sides</span>
      </label>
      <div class="user">
        ${me.avatar ? `<img src="${esc(me.avatar)}" alt="">` : ''}
        <span>${esc(me.name || me.steamid)}</span>
        <a href="auth.php?logout">Sign out</a>
      </div>
    </header>
    <div class="layout">
      <nav class="sidebar" aria-label="Sections">
        <a href="#equipment">Equipment</a>
        ${SECTIONS.map(s => `<a href="#${s.id}">${s.title}</a>`).join('')}
      </nav>
      <main>
        <p class="scope">
          Showing your <b>${SIDE_NAME[state.side]}</b> loadout.
          ${state.both ? 'Changes save to both sides' : `Changes save to the ${SIDE_NAME[state.side]} side only`}
          and show in game right away.
        </p>
        ${renderEquipment()}
        ${SECTIONS.map(renderWeapons).join('')}
      </main>
    </div>`;
  window.scrollTo(0, scrollY);
  watchSections();
}

function renderEquipment() {
  const { items, loadout, side } = state;
  const knife = equippedKnife(), knifeFinish = finishOf(knife);
  const gloves = equippedGloves(), gloveFinish = finishOf(gloves);
  const agent = items.agents.find(a => a.id === loadout.agent[side]);
  const music = items.music.find(m => m.id === loadout.music[side]);
  const pin = items.pins.find(p => p.id === loadout.pin[side]);

  return section('equipment', 'Equipment', [
    {
      action: 'knife', label: knife ? knife.name : 'Knife', custom: !!knife,
      title: knifeFinish?.name ?? (knife ? 'Vanilla' : 'Default knife'),
      image: knifeFinish?.image ?? knife?.image ?? DEFAULT_KNIFE_IMAGE, wear: knifeFinish?.row.wear,
    },
    {
      action: 'gloves', label: gloves ? gloves.name : 'Gloves', custom: !!gloves,
      title: gloveFinish?.name ?? 'Default gloves', image: gloveFinish?.image, wear: gloveFinish?.row.wear,
    },
    { action: 'agent', label: 'Agent', custom: !!agent, title: agent?.name ?? 'Default agent', image: agent?.image },
    { action: 'music', label: 'Music kit', custom: !!music, title: music?.name ?? 'None', image: music?.image },
    { action: 'pin', label: 'Pin', custom: !!pin, title: pin?.name ?? 'None', image: pin?.image },
  ]);
}

function renderWeapons({ id, title, weapons }) {
  return section(id, title, weapons
    .filter(defindex => !ONLY_SIDE[defindex] || ONLY_SIDE[defindex] === state.side)
    .map(defindex => state.items.weapons.get(defindex))
    .filter(Boolean)
    .map(weapon => {
      const finish = finishOf(weapon);
      return {
        action: 'weapon', id: weapon.defindex, label: weapon.name, custom: !!finish,
        title: finish?.name ?? 'Default', image: finish?.image ?? weapon.image, wear: finish?.row.wear,
        stattrak: finish?.row.stattrak, nametag: finish?.row.nametag,
      };
    }));
}

function section(id, title, cards) {
  const custom = cards.filter(c => c.custom).length;
  return `
    <section id="${id}" class="group">
      <h2>${esc(title)} <span>${custom ? `${custom} customised` : ''}</span></h2>
      <div class="cards">${cards.map(card).join('')}</div>
    </section>`;
}

function card({ action, id = '', label, title, image, custom, wear, stattrak, nametag }) {
  const tags = (wear != null ? `<span class="tag">${exterior(wear).short}</span>` : '')
    + (stattrak ? '<span class="tag st">ST</span>' : '');
  return `
    <button type="button" class="card${custom ? ' custom' : ''}" data-action="${action}" data-id="${id}">
      ${art(image)}
      <span class="label">${esc(label)}${tags}</span>
      <span class="title">${esc(title)}</span>
      ${nametag ? `<span class="nametag">“${esc(nametag)}”</span>` : ''}
    </button>`;
}

// Highlights the sidebar link of the section in view.
let sectionObserver;
function watchSections() {
  sectionObserver?.disconnect();
  sectionObserver = new IntersectionObserver(entries => {
    for (const entry of entries.filter(e => e.isIntersecting)) {
      for (const link of $$('.sidebar a')) {
        link.toggleAttribute('aria-current', link.hash === `#${entry.target.id}`);
      }
    }
  }, { rootMargin: '-30% 0px -65% 0px' });
  $$('.group').forEach(group => sectionObserver.observe(group));
}

$('#app').addEventListener('click', e => {
  const sideButton = e.target.closest('[data-side]');
  if (sideButton) {
    state.side = +sideButton.dataset.side;
    store('side', state.side);
    return render();
  }
  const cardButton = e.target.closest('.card[data-action]');
  if (cardButton) {
    const open = { weapon: openWeapon, knife: openKnife, gloves: openGloves, agent: openAgent, music: openMusic, pin: openPin };
    open[cardButton.dataset.action](+cardButton.dataset.id);
  }
});

$('#app').addEventListener('change', e => {
  if (e.target.id !== 'both') return;
  state.both = e.target.checked;
  store('both', state.both);
  render();
});

// ---- Pickers ---------------------------------------------------------------------------------

const finishValues = ed => ({ wear: ed.wear, seed: ed.seed, nametag: ed.nametag, stattrak: ed.stattrak });

function savedValues(item) {
  const row = item && savedFinish(item.defindex);
  return row ? { id: row.paint, wear: row.wear, seed: row.seed, nametag: row.nametag, stattrak: row.stattrak } : { id: 0 };
}

function openWeapon(defindex) {
  const weapon = state.items.weapons.get(defindex);
  openEditor({
    title: weapon.name,
    noun: 'finishes',
    choices: [{ id: 0, name: 'Default', image: weapon.image }, ...weapon.finishes],
    current: () => ({ ...savedValues(weapon), equipped: true }),
    finish: { nametag: true, stattrak: true },
    changes: ed => [{ type: 'skin', teams: teamsToSave(), defindex, paint: ed.id, ...finishValues(ed) }],
  });
}

function openKnife() {
  const knives = state.items.knives;
  const equipped = equippedKnife()?.className ?? DEFAULT_KNIFE;
  openEditor({
    title: 'Knife',
    noun: 'finishes',
    kinds: [
      { id: DEFAULT_KNIFE, name: 'Default knife', image: DEFAULT_KNIFE_IMAGE, choices: [] },
      ...knives.map(k => ({
        id: k.className, name: k.name, image: k.image,
        choices: [{ id: 0, name: 'Vanilla', image: k.image }, ...k.finishes],
      })),
    ],
    kind: equipped,
    empty: 'The default knife has no finishes. Pick a knife above to choose one.',
    current: kind => ({ ...savedValues(knives.find(k => k.className === kind)), equipped: kind === equipped }),
    finish: { nametag: true, stattrak: true },
    changes: ed => {
      const knife = knives.find(k => k.className === ed.kind);
      return [
        { type: 'knife', teams: teamsToSave(), knife: ed.kind },
        ...(knife ? [{ type: 'skin', teams: teamsToSave(), defindex: knife.defindex, paint: ed.id, ...finishValues(ed) }] : []),
      ];
    },
  });
}

function openGloves() {
  const types = state.items.gloveTypes;
  const equipped = equippedGloves()?.defindex ?? 0;
  openEditor({
    title: 'Gloves',
    noun: 'gloves',
    kinds: [
      { id: 0, name: 'Default gloves', image: '', choices: [] },
      ...types.map(g => ({ id: g.defindex, name: g.name, image: g.image, choices: g.finishes })),
    ],
    kind: equipped,
    empty: "Your agent's own gloves. Pick a glove type above to choose a pair.",
    current: kind => {
      const type = types.find(g => g.defindex === kind);
      const saved = savedValues(type);
      return { ...saved, id: saved.id || type?.finishes[0].id, equipped: kind === equipped };
    },
    finish: { nametag: false, stattrak: false },
    changes: ed => [{ type: 'gloves', teams: teamsToSave(), defindex: ed.kind, paint: ed.id, ...finishValues(ed) }],
  });
}

function openAgent() {
  openEditor({
    title: 'Agent',
    noun: 'agents',
    perSide: true,  // T and CT agents are different models
    choices: [{ id: null, name: 'Default agent', image: '' }, ...state.items.agents.filter(a => a.team === state.side)],
    current: () => ({ id: state.loadout.agent[state.side] ?? null, equipped: true }),
    changes: ed => [{ type: 'agent', team: state.side, model: ed.id }],
  });
}

function openMusic() {
  openEditor({
    title: 'Music kit',
    noun: 'music kits',
    choices: [{ id: 0, name: 'No music kit', image: '' }, ...state.items.music],
    current: () => ({ id: state.loadout.music[state.side] ?? 0, equipped: true }),
    changes: ed => [{ type: 'music', teams: teamsToSave(), id: ed.id }],
  });
}

function openPin() {
  openEditor({
    title: 'Pin',
    noun: 'pins',
    choices: [{ id: 0, name: 'No pin', image: '' }, ...state.items.pins],
    current: () => ({ id: state.loadout.pin[state.side] ?? 0, equipped: true }),
    changes: ed => [{ type: 'pin', teams: teamsToSave(), id: ed.id }],
  });
}

// One picker for everything. cfg:
//   title, noun       heading, and what the search box searches
//   kinds, kind       optional row of item types (knife or glove models), each with its own choices
//   choices           the choices when there are no kinds; id 0 or null is the default look
//   empty             text shown when the selected kind has no choices
//   current(kind)     what's saved for that kind: { id, wear, seed, nametag, stattrak, equipped }
//   finish            unset, or { nametag, stattrak }: show wear/seed controls for finishes
//   perSide           saves to the viewed side only, whatever the "both sides" setting
//   changes(ed)       the API changes that save the picker's state
function openEditor(cfg) {
  const dialog = $('#editor');
  const ed = { kind: cfg.kind };
  const kind = () => cfg.kinds?.find(k => k.id === ed.kind);
  const choices = () => (cfg.kinds ? kind().choices : cfg.choices);
  const chosen = () => choices().find(c => key(c.id) === key(ed.id));
  const input = name => $(`[name="${name}"]`, dialog);
  const scope = cfg.perSide || !state.both ? `${SIDE_NAME[state.side]} side` : 'Both sides';

  function load() {
    const current = cfg.current(ed.kind);
    Object.assign(ed, { wear: 0.01, seed: 0, nametag: '', stattrak: false }, current, {
      saved: current.equipped ? key(current.id) : null,
    });
  }

  function draw() {
    const list = choices();
    dialog.innerHTML = `
      <div class="editor">
        <header>
          <h2>${esc(cfg.title)}</h2>
          <span class="badge">${scope}</span>
          <button type="button" class="close" data-close aria-label="Close">✕</button>
        </header>
        ${cfg.kinds ? `
          <div class="kinds">
            ${cfg.kinds.map(k => `
              <button type="button" class="kind" data-kind="${esc(key(k.id))}" aria-pressed="${k.id === ed.kind}">
                ${art(k.image)}<span>${esc(k.name)}</span>
              </button>`).join('')}
          </div>` : ''}
        <div class="editor-body">
          <aside class="preview">
            <div class="preview-art"></div>
            <div class="preview-name"></div>
            ${cfg.finish && list.length ? finishControls(cfg.finish) : ''}
            <div class="actions">
              <button type="button" class="button primary" data-save>Equip</button>
              <button type="button" class="button" data-close>Cancel</button>
            </div>
          </aside>
          <section class="picker">
            ${list.length ? `
              <input type="search" class="search" placeholder="Search ${list.length} ${esc(cfg.noun)}" aria-label="Search">
              <div class="tiles">
                ${list.map(c => `
                  <button type="button" class="tile" data-choice="${esc(key(c.id))}" data-name="${esc(c.name.toLowerCase())}">
                    ${art(c.image)}
                    <span class="tile-name">${esc(c.name)}</span>
                    ${c.sub ? `<small>${esc(c.sub)}</small>` : ''}
                  </button>`).join('')}
              </div>` : `<p class="empty">${esc(cfg.empty)}</p>`}
          </section>
        </div>
      </div>`;
    if (input('wear')) {
      input('wear').value = input('wearNumber').value = ed.wear;
      input('seed').value = ed.seed;
      if (input('nametag')) input('nametag').value = ed.nametag;
      if (input('stattrak')) input('stattrak').checked = ed.stattrak;
    }
    update();
    requestAnimationFrame(() => $('.tile[aria-pressed="true"]', dialog)?.scrollIntoView({ block: 'nearest' }));
  }

  // Refreshes selection, preview and labels in place, so typing and dragging aren't interrupted.
  function update() {
    const choice = chosen();
    const k = kind();
    const image = choice?.image || k?.image || '';
    const preview = $('.preview-art', dialog);
    if (preview.dataset.image !== image) {
      preview.dataset.image = image;
      preview.innerHTML = art(image, 'big');
    }
    $('.preview-name', dialog).innerHTML = `
      ${k ? `<small>${esc(k.name)}</small>` : ''}
      <strong>${esc(choice?.name ?? k?.name ?? '')}</strong>
      ${choice?.sub ? `<small>${esc(choice.sub)}</small>` : ''}`;
    for (const tile of $$('.tile', dialog)) {
      tile.setAttribute('aria-pressed', tile.dataset.choice === key(ed.id));
      tile.classList.toggle('saved', tile.dataset.choice === ed.saved);
    }
    const fields = $('.finish', dialog);
    if (fields) {
      fields.disabled = !choice || choice.id === 0;  // the vanilla look has no finish
      $('.exterior', dialog).textContent = exterior(ed.wear).name;
    }
  }

  async function save(button) {
    button.disabled = true;
    try {
      const { refreshed } = await api('save', { changes: cfg.changes(ed) });
      dialog.close();
      toast(refreshed ? 'Saved. Updated in game.' : "Saved. The server isn't running, so it loads when you join.");
      await reloadLoadout();
    } catch (err) {
      toast(err.message, 'error');
      button.disabled = false;
    }
  }

  dialog.onclick = e => {
    const target = e.target;
    if (target === dialog || target.closest('[data-close]')) return dialog.close();  // backdrop or close
    const kindButton = target.closest('[data-kind]');
    if (kindButton) {
      ed.kind = cfg.kinds.find(k => key(k.id) === kindButton.dataset.kind).id;
      load();
      return draw();
    }
    const tile = target.closest('[data-choice]');
    if (tile) {
      ed.id = choices().find(c => key(c.id) === tile.dataset.choice).id;
      return update();
    }
    const preset = target.closest('[data-wear]');
    if (preset) {
      ed.wear = +preset.dataset.wear;
      input('wear').value = input('wearNumber').value = ed.wear;
      return update();
    }
    if (target.closest('[data-random-seed]')) {
      ed.seed = Math.floor(Math.random() * 1001);
      input('seed').value = ed.seed;
      return;
    }
    const saveButton = target.closest('[data-save]');
    if (saveButton) save(saveButton);
  };

  dialog.ondblclick = e => {  // double-click a choice to equip it straight away
    if (e.target.closest('[data-choice]')) save($('[data-save]', dialog));
  };

  dialog.oninput = e => {
    const { name, value } = e.target;
    if (e.target.classList.contains('search')) {
      const query = value.trim().toLowerCase();
      for (const tile of $$('.tile', dialog)) tile.hidden = !tile.dataset.name.includes(query);
    } else if (name === 'wear' || name === 'wearNumber') {
      ed.wear = Math.min(1, Math.max(0, +value || 0));
      input(name === 'wear' ? 'wearNumber' : 'wear').value = ed.wear;
      update();
    } else if (name === 'seed') {
      ed.seed = Math.min(1000, Math.max(0, Math.round(+value || 0)));
    } else if (name === 'nametag') {
      ed.nametag = value;
    } else if (name === 'stattrak') {
      ed.stattrak = e.target.checked;
    }
  };

  load();
  draw();
  dialog.showModal();
  $('.search', dialog)?.focus({ preventScroll: true });
}

function finishControls({ nametag, stattrak }) {
  return `
    <fieldset class="finish">
      <div class="field">
        <div class="field-label"><span>Wear</span><span class="exterior"></span></div>
        <input type="range" name="wear" min="0" max="1" step="0.001" aria-label="Wear">
        <div class="row">
          <div class="presets">
            ${EXTERIORS.map(x => `<button type="button" data-wear="${x.min}" title="${x.name}">${x.short}</button>`).join('')}
          </div>
          <input type="number" name="wearNumber" min="0" max="1" step="0.001" aria-label="Wear value">
        </div>
      </div>
      <label class="field">
        <span class="field-label"><span>Pattern seed</span><span>0 – 1000</span></span>
        <span class="row">
          <input type="number" name="seed" min="0" max="1000">
          <button type="button" class="button" data-random-seed>Random</button>
        </span>
      </label>
      ${nametag ? `
        <label class="field">
          <span class="field-label"><span>Name tag</span></span>
          <input type="text" name="nametag" maxlength="20" placeholder="None">
        </label>` : ''}
      ${stattrak ? `
        <label class="toggle">
          <input type="checkbox" name="stattrak">
          <span>StatTrak™</span>
        </label>` : ''}
    </fieldset>`;
}

function toast(text, kind = 'ok') {
  const el = document.createElement('div');
  el.className = `toast ${kind}`;
  el.textContent = text;
  $('#toasts').append(el);
  setTimeout(() => el.remove(), 4500);
}
