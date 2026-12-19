'use strict';

// ------------------------------------------------------------------ helpers
const $ = (selector, root = document) => root.querySelector(selector);
const $$ = (selector, root = document) => [...root.querySelectorAll(selector)];
const esc = (value) => String(value ?? '').replace(/[&<>"']/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
const fmtBytes = (bytes) => {
  if (!bytes || bytes < 0) return '0 B';
  const units = ['B', 'KB', 'MB', 'GB', 'TB'];
  let index = 0;
  let value = bytes;
  while (value >= 1024 && index < units.length - 1) { value /= 1024; index++; }
  return `${value.toFixed(index === 0 ? 0 : 1)} ${units[index]}`;
};
const fmtDate = (value) => {
  if (!value) return '';
  const date = new Date(value);
  return isNaN(date) ? String(value) : date.toLocaleString();
};
const debounce = (fn, delay) => { let timer; return (...args) => { clearTimeout(timer); timer = setTimeout(() => fn(...args), delay); }; };

const state = {
  machines: [],
  current: null,
  tab: 'overview',
  ws: null,
  wsPromise: null,
  screen: { running: false, wanted: false, info: null },
  shells: {},
  activeShell: null,
  filesPath: '/',
  procTimer: null,
  processHistory: {},
  audioContext: null,
  pendingRequests: new Map(),
  requestCounter: 0
};

// ------------------------------------------------------------------ toasts / modal
// Notifications built at runtime (with variables): regex-based French equivalents.
const FRENCH_PATTERNS = [
  [/^Uploaded (.+)$/, (match) => `Envoyé : ${match[1]}`],
  [/^Copied to (.+)$/, (match) => `Copié vers ${match[1]}`],
  [/^Package (.+) downloaded$/, (match) => `Paquet ${match[1]} téléchargé`],
  [/^Agent updated \((.+)\) - it will restart$/, (match) => `Agent mis à jour (${match[1]}) - il va redémarrer`],
  [/^(.+) connected$/, (match) => `${match[1]} connecté`],
  [/^(.+) disconnected$/, (match) => `${match[1]} déconnecté`],
  [/^(restart|shutdown) requested$/, (match) => (match[1] === 'restart' ? 'Redémarrage demandé' : 'Extinction demandée')],
  [/^(start|stop|restart) (.+)$/, (match) => ({ start: 'démarré', stop: 'arrêté', restart: 'redémarré' })[match[1]] + ' : ' + match[2]],
  [/^Window (.+)$/, (match) => `Fenêtre : ${match[1]}`],
  [/^Audio started: (.+)$/, (match) => `Audio démarré : ${match[1]}`]
];

function translateMessage(message) {
  if (FRENCH[message]) return FRENCH[message];
  for (const [pattern, render] of FRENCH_PATTERNS) {
    const match = message.match(pattern);
    if (match) return render(match);
  }

  return message;
}

function toast(message, kind = 'info') {
  if (currentLanguage() === 'fr') message = translateMessage(message);
  const element = document.createElement('div');
  element.className = `toast ${kind}`;
  element.textContent = message;
  $('#toasts').append(element);
  setTimeout(() => element.remove(), kind === 'error' ? 6000 : 3500);
}

function openModal(title, bodyHtml, footerButtons = []) {
  modalCleanup = null;
  $('#modalTitle').textContent = title;
  $('#modalBody').innerHTML = bodyHtml;
  const footer = $('#modalFooter');
  footer.innerHTML = '';
  for (const button of footerButtons) {
    const element = document.createElement('button');
    element.className = `btn ${button.className || ''}`;
    element.textContent = button.label;
    element.onclick = () => button.onClick?.($('#modalBody'));
    footer.append(element);
  }
  $('#modal').hidden = false;
  return $('#modalBody');
}

function closeModal() {
  if (modalCleanup) {
    const cleanup = modalCleanup;
    modalCleanup = null;
    try { cleanup(); } catch { /* cleanup is best effort */ }
  }

  $('#modal').hidden = true;
}
$('#modalClose').onclick = closeModal;
$('#modal').addEventListener('click', (event) => { if (event.target === $('#modal')) closeModal(); });

function promptModal(title, label, value = '', type = 'text') {
  return new Promise((resolve) => {
    let input;
    openModal(title, `<label class="field"><span>${esc(label)}</span><input class="input" id="promptValue" type="${type}" value="${esc(value)}" /></label>`, [
      { label: 'Cancel', onClick: () => { closeModal(); resolve(null); } },
      { label: 'OK', className: 'primary', onClick: () => { closeModal(); resolve(input.value); } }
    ]);
    input = $('#promptValue');
    input.focus();
    input.select();
    input.addEventListener('keydown', (event) => {
      if (event.key === 'Enter') { closeModal(); resolve(input.value); }
    });
  });
}

// ------------------------------------------------------------------ API
async function api(path, options = {}) {
  const response = await fetch(path, { credentials: 'same-origin', ...options });
  if (response.status === 401) {
    showLogin();
    throw new Error('Not authenticated');
  }
  return response;
}

async function apiJson(path, options) {
  const response = await api(path, options);
  const data = await response.json().catch(() => ({}));
  if (!response.ok && !data.error) throw new Error(response.statusText || `HTTP ${response.status}`);
  return data;
}

async function cmd(command, payload) {
  if (!state.current) throw new Error('No machine selected');
  const post = () => apiJson(`/api/machines/${state.current.id}/command`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ command, payload: payload ?? null })
  });
  let data = await post();
  if (!data.ok && data.sudoRequired && await requestSudo()) {
    data = await post(); // one retry with the fresh sudo cookie
  }
  if (!data.ok) throw new Error(data.error || 'Command failed');
  return data.payload;
}

// Re-authentication ("sudo mode"): destructive actions need a fresh proof of the
// access key (plus the 2FA code when enabled), valid 10 minutes.
async function requestSudo(reason) {
  const key = await promptModal('Confirm your access key', reason || 'Re-authentication required for this action.', '', 'password');
  if (!key) return false;
  const post = (totp) => apiJson('/api/sudo', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ key, totp })
  });
  try {
    let result = await post('');
    if (!result.ok && result.needTotp) {
      const totp = await promptModal('Two-factor code', 'Code from your authenticator app');
      if (!totp) return false;
      result = await post(totp);
    }
    if (!result.ok) throw new Error(result.error || 'Re-authentication failed');
    toast(`Re-authenticated for ${result.minutes || 10} min`);
    return true;
  } catch (error) {
    commandError(error);
    return false;
  }
}

function commandError(error) { toast(error?.message || String(error), 'error'); }

// ------------------------------------------------------------------ authentication
let loginShown = false;
async function checkSession() {
  const session = await apiJson('/api/session');
  if (session.authenticated) {
    $('#logoutBtn').hidden = !session.needKey;
    return true;
  }
  showLogin(session);
  return false;
}

function showLogin(session = {}) {
  if (loginShown) return;
  loginShown = true;
  openModal('Sign in to Argus', `
    <label class="field"><span>Access key</span><input class="input" id="loginKey" type="password" autocomplete="current-password" /></label>
    ${session.needTotp ? '<label class="field"><span>2FA code</span><input class="input" id="loginTotp" inputmode="numeric" /></label>' : ''}
    <p class="muted">The access key was printed by the server on first start (or set with --access-key).</p>`,
  [{
    label: 'Sign in', className: 'primary', onClick: async () => {
      const key = $('#loginKey').value;
      const totp = $('#loginTotp')?.value ?? '';
      try {
        const data = await apiJson('/api/login', {
          method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ key, totp })
        });
        if (!data.ok) throw new Error(data.error || 'Login failed');
        closeModal();
        loginShown = false;
        location.reload();
      } catch (error) {
        toast(error.message, 'error');
      }
    }
  }]);
}

$('#logoutBtn').onclick = async () => {
  await fetch('/api/logout', { method: 'POST', credentials: 'same-origin' });
  location.reload();
};

// ------------------------------------------------------------------ machines
async function loadMachines() {
  try {
    const previousNames = new Set(state.machines.map((machine) => machine.name));
    const hadMachines = state.machines.length > 0;
    const machines = await apiJson('/api/machines');
    state.machines = machines;
    // Agents get a new id on every reconnection: follow the machine by name.
    if (state.current) {
      const fresh = machines.find((machine) => machine.name === state.current.name);
      if (fresh) {
        if (fresh.id !== state.current.id) closeWs();
        state.current = fresh;
      }
    }

    if (hadMachines) {
      for (const machine of machines) {
        if (!previousNames.has(machine.name)) toast(`${machine.name} connected`);
      }

      for (const name of previousNames) {
        if (!machines.some((machine) => machine.name === name)) toast(`${name} disconnected`, 'error');
      }
    }

    renderMachines();

    // Resume an interrupted screen stream once the agent is reachable again.
    if (state.screen.wanted && !state.screen.running && !state.ws && state.current) {
      ensureWs().catch(() => {});
    }
  } catch { /* login modal already shown */ }
}

function escapeRegExp(text) { return text.replace(/[.*+?^${}()|[\]\\]/g, '\\$&'); }

// Deterministic natural-language filter: everyday phrases (FR/EN) become structured
// tokens, mirroring the Windows dashboard. No embedded model is involved.
const NL_PHRASES = [
  ['hors ligne', 'online:no'], ['offline', 'online:no'], ['déconnecté', 'online:no'], ['disconnected', 'online:no'],
  ['en ligne', 'online:yes'], ['online', 'online:yes'], ['connecté', 'online:yes'], ['connected', 'online:yes'],
  ['non admin', 'admin:no'], ['pas admin', 'admin:no'], ['not admin', 'admin:no'],
  ['administrateur', 'admin:yes'], ['admin', 'admin:yes'], ['élevé', 'admin:yes'], ['elevated', 'admin:yes'],
  ['favoris', 'fav:yes'], ['favorites', 'fav:yes'], ['favori', 'fav:yes'],
  ["aujourd'hui", 'seen:today'], ['today', 'seen:today'], ['hier', 'seen:1d'], ['yesterday', 'seen:1d'],
  ['cette semaine', 'seen:7d'], ['this week', 'seen:7d'], ['ce mois', 'seen:30d'], ['this month', 'seen:30d'],
  ['windows', 'os:windows'], ['macos', 'os:mac'], ['mac os', 'os:mac'], ['linux', 'os:linux']
];
const NL_FILLERS = new Set(['le', 'la', 'les', 'des', 'de', 'du', 'un', 'une', 'qui', 'que', 'sont', 'est', 'a',
  'avec', 'sur', 'pour', 'dans', 'depuis', 'il', 'y', 'machine', 'machines', 'agent', 'agents', 'client',
  'clients', 'tous', 'toutes', 'all', 'the', 'with', 'on', 'and', 'of', 'show', 'me', 'montre', 'montrer',
  'affiche', 'afficher', 'list', 'liste', 'ceux', 'celles', 'ce', 'cette', 'vu']);

function translateNaturalQuery(text) {
  if (!text || !text.trim()) return '';
  let result = ` ${text.trim().toLowerCase()} `;
  result = result.replace(/(?:il y a|depuis|ago|since|for)\s+plus de\s+(\d+)\s*(?:jours?|days?|j|d)\b/g, 'seen:>$1d');
  result = result.replace(/(?:il y a|depuis|ago|since|for)\s+(\d+)\s*(?:jours?|days?|j|d)\b/g, 'seen:$1d');
  result = result.replace(/(?:tag|étiquette|etiquette)\s*[:=]?\s*(\S+)/g, 'tag:$1');
  // Placeholders keep an inserted token ("online:no") from being re-matched by a shorter phrase.
  const sorted = [...NL_PHRASES].sort((left, right) => right[0].length - left[0].length);
  const pattern = sorted.map(([phrase]) => `(${escapeRegExp(phrase)}(?:e?s)?)`).join('|');
  const found = [];
  result = result.replace(new RegExp(pattern, 'gi'), (match) => {
    const entry = NL_PHRASES.find(([phrase]) => match.toLowerCase().startsWith(phrase));
    found.push(entry ? entry[1] : match);
    return `\u0001${found.length - 1}\u0001`;
  });
  found.forEach((token, index) => { result = result.split(`\u0001${index}\u0001`).join(token); });
  return result.split(/\s+/).filter((token) => token && (token.includes(':') || !NL_FILLERS.has(token))).join(' ');
}

// Applies a translated query to one machine card.
function matchesMachineQuery(machine, query) {
  for (const token of query.split(/\s+/).filter(Boolean)) {
    const separator = token.indexOf(':');
    const key = separator > 0 ? token.slice(0, separator) : '';
    const value = separator > 0 ? token.slice(separator + 1) : '';
    switch (key) {
      case 'os':
        if (!(machine.os || '').toLowerCase().includes(value)) return false;
        break;
      case 'tag':
        if (!(machine.tags || []).some((tag) => tag.toLowerCase().includes(value))) return false;
        break;
      case 'fav':
        if (Boolean(machine.favorite) !== (value === 'yes')) return false;
        break;
      case 'online':
        if (Boolean(machine.online) !== (value === 'yes')) return false;
        break;
      case 'admin':
        if (Boolean(machine.elevated) !== (value === 'yes')) return false;
        break;
      case 'seen': {
        // The registry keeps connected machines: "seen" maps to the connection age.
        const ageDays = (Date.now() - new Date(machine.connectedAt).getTime()) / 86400000;
        if (!Number.isFinite(ageDays)) return false;
        const olderThan = value.startsWith('>');
        const amount = parseFloat(value.replace(/[>dj]/g, ''));
        if (!Number.isFinite(amount)) return false;
        if (value === 'today' ? ageDays > 1 : olderThan ? ageDays <= amount : ageDays > amount) return false;
        break;
      }
      default:
        if (![machine.name, machine.user, machine.os, machine.address, ...(machine.tags || [])].join(' ').toLowerCase().includes(token)) return false;
    }
  }
  return true;
}

function renderMachines() {
  const query = translateNaturalQuery($('#machineFilter').value);
  const hint = $('#machineFilterHint');
  if (hint) hint.textContent = query && query !== $('#machineFilter').value.trim() ? `→ ${query}` : '';
  const favoritesOnly = $('#favoritesOnly').checked;
  const visible = state.machines.filter((machine) =>
    (!favoritesOnly || machine.favorite) && matchesMachineQuery(machine, query));
  $('#machineCards').innerHTML = visible.map((machine) => `
    <article class="machine-card" data-id="${esc(machine.id)}">
      <header>
        <span class="dot ${machine.online ? 'online' : 'offline'}"></span>
        <strong>${esc(machine.name)}</strong>
        ${machine.elevated ? '<span class="badge warn">root</span>' : ''}
        ${machine.pending ? '<span class="badge err">pending</span>' : ''}
        <button class="star ${machine.favorite ? 'on' : ''}" data-star="${esc(machine.id)}" title="Favorite">${machine.favorite ? '&#9733;' : '&#9734;'}</button>
      </header>
      <div class="machine-meta">
        <span>${esc(machine.user)} · ${esc(machine.os)}</span>
        <span class="muted">${esc(machine.address)}</span>
        <span class="muted">agent ${esc(machine.version)} · ${fmtBytes(machine.bytesReceived)} in / ${fmtBytes(machine.bytesSent)} out</span>
        ${(machine.tags || []).length ? `<span>${machine.tags.map((tag) => `<span class="tag">${esc(tag)}</span>`).join(' ')}</span>` : ''}
        ${machine.notes ? `<span class="muted notes" title="${esc(machine.notes)}">&#128221; ${esc(machine.notes.slice(0, 90))}</span>` : ''}
      </div>
      <footer>
        ${machine.pending ? '<button class="btn small primary act-approve">Approve</button>' : ''}
        <button class="btn small act-meta">Tags / notes</button>
        <span class="spacer"></span>
        <button class="btn primary">Open</button>
      </footer>
    </article>`).join('');
  $('#machinesEmpty').hidden = state.machines.length > 0;
  for (const card of $$('.machine-card')) {
    const machine = state.machines.find((candidate) => candidate.id === card.dataset.id);
    card.onclick = (event) => { if (!event.target.closest('button')) openMachine(machine.id); };
    $('.btn.primary', card).onclick = () => openMachine(machine.id);
    $('[data-star]', card).onclick = async (event) => {
      event.stopPropagation();
      try {
        await apiJson(`/api/machines/${machine.id}/meta`, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ favorite: !machine.favorite }) });
        await loadMachines();
      } catch (error) { commandError(error); }
    };
    $('.act-meta', card).onclick = (event) => {
      event.stopPropagation();
      machineMeta(machine);
    };
    if ($('.act-approve', card)) $('.act-approve', card).onclick = async (event) => {
      event.stopPropagation();
      try {
        await apiJson(`/api/machines/${machine.id}/approve`, { method: 'POST' });
        toast(`Agent ${machine.name} approved`);
        await loadMachines();
      } catch (error) { commandError(error); }
    };
  }
}

function machineMeta(machine) {
  openModal(`Tags / notes - ${machine.name}`, `
    <label class="field"><span>Tags (comma separated)</span><input class="input" id="metaTags" value="${esc((machine.tags || []).join(', '))}" /></label>
    <label class="field"><span>Notes</span><textarea class="input" id="metaNotes" rows="4">${esc(machine.notes || '')}</textarea></label>`,
  [
    { label: 'Cancel', onClick: closeModal },
    { label: 'Save', className: 'primary', onClick: async () => {
      try {
        await apiJson(`/api/machines/${machine.id}/meta`, {
          method: 'POST', headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({ tags: $('#metaTags').value.split(',').map((tag) => tag.trim()).filter(Boolean), notes: $('#metaNotes').value })
        });
        closeModal();
        await loadMachines();
      } catch (error) { commandError(error); }
    } }
  ]);
}

$('#machineFilter').oninput = debounce(renderMachines, 200);
$('#favoritesOnly').onchange = renderMachines;
$('#refreshMachinesBtn').onclick = loadMachines;
setInterval(() => { if (!$('#view-machines').hidden) loadMachines(); }, 4000);

function openMachine(id) {
  const machine = state.machines.find((candidate) => candidate.id === id);
  if (!machine) return;
  closeWs();
  state.current = machine;
  $('#machineTitle').textContent = '· ' + machine.name;
  $('#onlineBadge').hidden = false;
  $('#onlineBadge').textContent = machine.address;
  $('#backBtn').hidden = false;
  $('#view-machines').hidden = true;
  $('#view-machine').hidden = false;
  selectTab('overview');
}

$('#backBtn').onclick = () => {
  stopScreen();
  closeWs();
  state.current = null;
  $('#machineTitle').textContent = '';
  $('#onlineBadge').hidden = true;
  $('#backBtn').hidden = true;
  $('#view-machine').hidden = true;
  $('#view-machines').hidden = false;
  loadMachines();
};

// ------------------------------------------------------------------ tabs
function selectTab(tab) {
  state.tab = tab;
  for (const button of $$('.tab')) button.classList.toggle('active', button.dataset.tab === tab);
  for (const panel of $$('.panel')) panel.hidden = panel.id !== `tab-${tab}`;
  stopProcAuto();
  switch (tab) {
    case 'overview': loadOverview(); break;
    case 'screen': loadMonitors(); loadAudioDevices(); break;
    case 'files': loadFiles(state.filesPath); break;
    case 'processes': loadProcesses(); startProcAuto(); break;
    case 'services': loadServices(); break;
    case 'startup': loadStartup(); break;
    case 'software': loadSoftware(); break;
    case 'network': loadConnections(); break;
    case 'registry': loadRegistry(); break;
    case 'admin': loadAdminPane(document.querySelector('.admin-sub.active')?.dataset.sub || 'users'); break;
  }
}

for (const button of $$('.tab')) button.onclick = () => selectTab(button.dataset.tab);

// ------------------------------------------------------------------ WebSocket
/// Closes the live stream and forgets the per-machine state (shells, screen).
function closeWs() {
  stopScreen();
  try { state.ws?.close(); } catch { /* already closed */ }
  state.ws = null;
  state.wsPromise = null;
  $('#liveBadge').hidden = true;
  state.shells = {};
  state.activeShell = null;
  state.screen.info = null;
  renderShellSelect();
  renderShellOutput();
}

function ensureWs() {
  if (state.ws && state.ws.readyState === WebSocket.OPEN) return Promise.resolve(state.ws);
  if (state.wsPromise) return state.wsPromise;
  state.wsPromise = new Promise((resolve, reject) => {
    const protocol = location.protocol === 'https:' ? 'wss:' : 'ws:';
    const socket = new WebSocket(`${protocol}//${location.host}/ws/machines/${state.current.id}`);
    socket.binaryType = 'arraybuffer';
    socket.onopen = () => {
      state.wsPromise = null;
      $('#liveBadge').hidden = false;
      resolve(socket);
      // The stream was interrupted (phone locked, agent reconnected…): resume it.
      if (state.screen.wanted && !state.screen.running) {
        state.screen.running = true;
        $('#screenToggle').textContent = 'Stop';
        $('#screenPlaceholder').hidden = true;
        $('#screenKeyboard').hidden = false;
        socket.send(JSON.stringify({
          type: 'screen.start',
          payload: {
            monitor: 0,
            maxWidth: Number($('#screenWidth').value),
            quality: Number($('#screenQuality').value),
            fps: Number($('#screenFps').value),
            codec: 'jpeg'
          }
        }));
      }
    };
    socket.onerror = () => {
      state.wsPromise = null;
      reject(new Error('Cannot reach the agent - it may have disconnected. Reopen the machine from the list.'));
    };
    socket.onclose = (event) => {
      if (state.ws === socket) { state.ws = null; }
      state.wsPromise = null;
      $('#liveBadge').hidden = true;
      if (state.screen.running) {
        state.screen.running = false;
        $('#screenToggle').textContent = 'Start';
        if (state.screen.wanted) $('#screenHint').textContent = 'Stream interrupted - reconnecting…';
      }

      if (event.code === 1008 || event.code === 1011) toast('The agent closed the session.', 'error');
    };
    socket.onmessage = onWsMessage;
    state.ws = socket;
  });
  return state.wsPromise;
}

function wsSend(type, payload) {
  ensureWs().then((socket) => socket.send(JSON.stringify({ type, payload }))).catch(commandError);
}

function wsCommand(command, payload) {
  return new Promise((resolve, reject) => {
    ensureWs().then((socket) => {
      const requestId = 'r' + (++state.requestCounter);
      state.pendingRequests.set(requestId, { resolve, reject });
      socket.send(JSON.stringify({ type: 'cmd', command, payload, requestId }));
      setTimeout(() => {
        if (state.pendingRequests.delete(requestId)) reject(new Error('Timeout'));
      }, 30000);
    }).catch(reject);
  });
}

async function onWsMessage(event) {
  if (typeof event.data === 'string') {
    let message;
    try { message = JSON.parse(event.data); } catch { return; }
    handleWsJson(message);
    return;
  }

  const buffer = event.data;
  const view = new DataView(buffer);
  if (buffer.byteLength < 5) return;
  const channel = view.getInt32(0);
  const payload = buffer.slice(4);
  if (channel === 1) {
    drawScreenFrame(payload);
  } else if (channel === 2 || channel === 3) {
    playAudio(payload, channel);
  }
}

function handleWsJson(message) {
  switch (message.type) {
    case 'shell.output': {
      const shell = state.shells[message.payload.shellId];
      if (shell) appendShell(shell, message.payload.text, message.payload.isError);
      break;
    }
    case 'shell.exit': {
      const shell = state.shells[message.payload.shellId];
      if (shell) appendShell(shell, `\n[process exited with code ${message.payload.exitCode}]\n`, true);
      break;
    }
    case 'screen.info':
      state.screen.info = message.payload;
      break;
    case 'audio.format':
      toast(`Audio started: ${message.payload.sampleRate} Hz, ${message.payload.channels} ch`);
      break;
    case 'cmd.result': {
      const pending = state.pendingRequests.get(message.requestId);
      if (pending) {
        state.pendingRequests.delete(message.requestId);
        message.ok ? pending.resolve(message.payload) : pending.reject(new Error(message.error || 'Command failed'));
      }
      break;
    }
    case 'error':
      toast(`${message.source || 'Agent'}: ${message.message}`, 'error');
      break;
    case 'agent.closed':
      toast('The agent disconnected.', 'error');
      if (state.current) {
        state.current = null;
        $('#machineTitle').textContent = '';
        $('#onlineBadge').hidden = true;
        $('#backBtn').hidden = true;
        $('#view-machine').hidden = true;
        $('#view-machines').hidden = false;
        loadMachines();
      }

      break;
  }
}

// ------------------------------------------------------------------ overview
async function loadOverview() {
  try {
    const [info, hardware, detail] = await Promise.all([
      cmd('sys.info'),
      cmd('sys.hardware'),
      apiJson(`/api/machines/${state.current.id}`).catch(() => null)
    ]);
    const kv = (entries) => entries.filter(([, value]) => value !== undefined && value !== '').map(([key, value]) => `<div><dt>${esc(key)}</dt><dd>${esc(value)}</dd></div>`).join('');
    const channels = detail?.channels
      ? Object.entries(detail.channels).map(([channel, bytes]) => `#${channel}: ${fmtBytes(bytes)}`).join(', ')
      : '';
    $('#overviewInfoBody').innerHTML = kv([
      ['Machine', info.machineName], ['User', info.userName], ['OS', info.os], ['Architecture', info.arch],
      ['CPU cores', info.processorCount], ['Screen', `${info.screenWidth}×${info.screenHeight}`],
      ['Uptime', formatUptime(info.uptimeSeconds)], ['Agent', info.clientVersion], ['Address', state.current.address],
      ['Traffic', detail ? `${fmtBytes(detail.bytesReceived)} received / ${fmtBytes(detail.bytesSent)} sent` : ''],
      ['Channels', channels]
    ]);
    $('#overviewHardwareBody').innerHTML = kv([
      ['CPU', hardware.cpuName], ['RAM', `${fmtBytes(hardware.ramAvailableBytes)} free / ${fmtBytes(hardware.ramTotalBytes)}`],
      ['GPU', (hardware.gpus || []).join(', ')], ['Disks', (hardware.drives || []).map((drive) => `${drive.name} ${fmtBytes(drive.totalBytes)}`).join(', ')],
      ['Monitors', (hardware.monitors || []).join(', ')], ['Elevated', hardware.isElevated ? 'yes' : 'no']
    ]);
  } catch (error) { commandError(error); }
}

function formatUptime(seconds) {
  const days = Math.floor(seconds / 86400);
  const hours = Math.floor((seconds % 86400) / 3600);
  const minutes = Math.floor((seconds % 3600) / 60);
  return `${days} d ${hours} h ${minutes} min`;
}

$('#actMessage').onclick = () => {
  openModal('Send a message', `
    <label class="field"><span>Title</span><input class="input" id="msgTitle" value="Message from the administrator" /></label>
    <label class="field"><span>Text</span><textarea class="input" id="msgText" rows="4"></textarea></label>`,
  [{ label: 'Cancel', onClick: closeModal },
   { label: 'Send', className: 'primary', onClick: async () => {
     const payload = { title: $('#msgTitle').value, text: $('#msgText').value };
     closeModal();
     try { await cmd('message.show', payload); toast('Message sent'); } catch (error) { commandError(error); }
   } }]);
};

$('#actClipboard').onclick = async () => {
  try {
    const clipboard = await cmd('clipboard.get');
    openModal('Clipboard', `<label class="field"><span>Target clipboard</span><textarea class="input" id="clipText" rows="6">${esc(clipboard?.text ?? '')}</textarea></label>`, [
      { label: 'Close', onClick: closeModal },
      { label: 'Copy to browser', onClick: async () => { await navigator.clipboard?.writeText($('#clipText').value); closeModal(); } },
      { label: 'Set on target', className: 'primary', onClick: async () => {
        const text = $('#clipText').value;
        closeModal();
        try { await cmd('clipboard.set', { text }); toast('Clipboard updated'); } catch (error) { commandError(error); }
      } }
    ]);
  } catch (error) { commandError(error); }
};

$('#actSessions').onclick = async () => {
  try {
    const sessions = await cmd('sys.sessions');
    openModal('Sessions', `<table class="table"><thead><tr><th>ID</th><th>User</th><th>State</th><th>Station</th></tr></thead><tbody>
      ${(sessions.sessions || []).map((s) => `<tr><td>${esc(s.id)}</td><td>${esc(s.user)}</td><td>${esc(s.state)}</td><td>${esc(s.station)}</td></tr>`).join('')}
    </tbody></table>`, [{ label: 'Close', onClick: closeModal }]);
  } catch (error) { commandError(error); }
};

$('#actEnv').onclick = async () => {
  try {
    const environment = await cmd('sys.environment');
    openModal('Environment variables', `<div class="table-wrap short"><table class="table"><thead><tr><th>Name</th><th>Value</th></tr></thead><tbody>
      ${(environment.variables || []).map((v) => `<tr><td class="mono">${esc(v.name)}</td><td class="mono">${esc(v.value)}</td></tr>`).join('')}
    </tbody></table></div>`, [{ label: 'Close', onClick: closeModal }]);
  } catch (error) { commandError(error); }
};

$('#actReportPdf').onclick = async () => {
  if (!state.current) return commandError(new Error('No machine selected'));
  try {
    const response = await api(`/api/machines/${state.current.id}/report.pdf`);
    if (!response.ok) throw new Error(`Report failed (HTTP ${response.status})`);
    const blob = await response.blob();
    const link = document.createElement('a');
    link.href = URL.createObjectURL(blob);
    link.download = `argus-report-${state.current.name || 'agent'}.pdf`;
    link.click();
    setTimeout(() => URL.revokeObjectURL(link.href), 5000);
    toast('PDF report downloaded');
  } catch (error) { commandError(error); }
};

// Irreversible actions require typing the machine name, not just a click.
async function confirmTyped(action, machineName = state.current?.name ?? '') {
  const typed = await promptModal(`Confirm: ${action}`, `Type "${machineName}" to confirm`);
  if (typed === null) return false;
  if (typed.trim() !== machineName) {
    toast('Confirmation does not match the machine name', 'error');
    return false;
  }

  return true;
}

async function power(action) {
  if (!state.current) return commandError(new Error('No machine selected'));
  if (!await confirmTyped(`${action} ${state.current.name}`)) return;
  try { await cmd('power', { action, delaySeconds: 0 }); toast(`${action} requested`); } catch (error) { commandError(error); }
}
$('#actLock').onclick = () => power('lock');
$('#actRestart').onclick = () => power('restart');
$('#actShutdown').onclick = () => power('shutdown');
$('#actUpdateAgent').onclick = async () => {
  if (!confirm(`Push the current agent build to ${state.current.name}? The agent will restart after the update.`)) return;
  const button = $('#actUpdateAgent');
  button.disabled = true;
  button.textContent = 'Updating…';
  try {
    const result = await apiJson(`/api/machines/${state.current.id}/update-agent`, { method: 'POST' });
    if (!result.ok) throw new Error(result.error || 'Update failed');
    toast(`Agent updated (${fmtBytes(result.size)}) - it will restart`);
  } catch (error) {
    commandError(error);
  } finally {
    button.disabled = false;
    button.textContent = 'Update agent…';
  }
};

// ------------------------------------------------------------------ screen
const screenCanvas = $('#screenCanvas');

$('#screenQuality').oninput = () => { $('#screenQualityValue').textContent = $('#screenQuality').value; };
$('#screenFps').oninput = () => { $('#screenFpsValue').textContent = $('#screenFps').value; };
$('#screenWidth').oninput = () => { $('#screenWidthValue').textContent = $('#screenWidth').value; };
$('#screenZoom').onchange = applyScreenZoom;

// Zoom modes of the streamed image (like the Windows dashboard: fit / 100 % / stretch).
function applyScreenZoom() {
  const mode = $('#screenZoom').value;
  if (mode === '100') {
    screenCanvas.style.width = screenCanvas.width + 'px';
    screenCanvas.style.height = 'auto';
  } else if (mode === 'stretch') {
    screenCanvas.style.width = '100%';
    screenCanvas.style.height = '100%';
  } else {
    screenCanvas.style.width = '';
    screenCanvas.style.height = '';
  }
}

$('#screenToggle').onclick = async () => {
  if (state.screen.running) { stopScreen(); return; }
  try {
    await ensureWs();
    state.screen.wanted = true;
    state.screen.running = true;
    $('#screenPlaceholder').hidden = true;
    $('#screenKeyboard').hidden = false;
    $('#screenToggle').textContent = 'Stop';
    wsSend('screen.start', {
      monitor: Number($('#screenMonitor').value),
      maxWidth: Number($('#screenWidth').value),
      quality: Number($('#screenQuality').value),
      fps: Number($('#screenFps').value),
      codec: 'jpeg'
    });
  } catch (error) { commandError(error); }
};

async function loadMonitors() {
  try {
    const list = await cmd('monitors.list');
    $('#screenMonitor').innerHTML = '<option value="-1">All</option>' + list.monitors.map((monitor) =>
      `<option value="${monitor.index}" ${monitor.index === list.activeIndex ? 'selected' : ''}>${esc(monitor.deviceName)} ${monitor.width}×${monitor.height}</option>`).join('');
  } catch { /* monitors are optional */ }
}

function stopScreen() {
  if (!state.screen.running && !state.screen.wanted) return;
  state.screen.running = false;
  state.screen.wanted = false;
  $('#screenToggle').textContent = 'Start';
  $('#screenPlaceholder').hidden = false;
  $('#screenKeyboard').hidden = true;
  $('#screenHint').textContent = '';
  try { state.ws?.send(JSON.stringify({ type: 'screen.stop' })); } catch { /* socket closed */ }
}

// On-screen keyboard: text (the phone keyboard opens on focus) plus special keys.
function sendScreenText(withEnter) {
  const input = $('#screenText');
  const text = input.value;
  if (!text && !withEnter) return;
  if (text) wsSend('input.text', { text });
  if (withEnter) {
    wsSend('input.key', { vk: 13, down: true });
    wsSend('input.key', { vk: 13, down: false });
  }

  input.value = '';
}

$('#screenSend').onclick = () => sendScreenText(false);
$('#screenText').addEventListener('keydown', (event) => {
  if (event.key === 'Enter') {
    event.preventDefault();
    sendScreenText(true);
  }
});

// Sticky modifiers: the next key is sent with them held.
const activeModifiers = new Set();
for (const button of $$('#screenKeyboard .mod')) {
  button.onclick = () => {
    const modifier = Number(button.dataset.mod);
    if (activeModifiers.has(modifier)) { activeModifiers.delete(modifier); button.classList.remove('primary'); }
    else { activeModifiers.add(modifier); button.classList.add('primary'); }
  };
}

function sendKeyWithModifiers(vk, modifiers = [...activeModifiers]) {
  const held = modifiers.filter((modifier) => modifier > 0);
  for (const modifier of held) wsSend('input.key', { vk: modifier, down: true });
  wsSend('input.key', { vk, down: true });
  wsSend('input.key', { vk, down: false });
  for (const modifier of [...held].reverse()) wsSend('input.key', { vk: modifier, down: false });
}

for (const button of $$('#screenKeyboard [data-vk]')) {
  button.onclick = () => sendKeyWithModifiers(Number(button.dataset.vk));
}

for (const button of $$('#screenKeyboard [data-combo]')) {
  button.onclick = () => {
    switch (button.dataset.combo) {
      case 'copy': sendKeyWithModifiers(67, [17]); break;   // Ctrl+C
      case 'paste': sendKeyWithModifiers(86, [17]); break;  // Ctrl+V
      case 'undo': sendKeyWithModifiers(90, [17]); break;   // Ctrl+Z
      case 'alttab': sendKeyWithModifiers(9, [18]); break;  // Alt+Tab
    }
  };
}

const screenStats = { frames: 0, bytes: 0, since: 0 };

async function drawScreenFrame(buffer) {
  try {
    const blob = new Blob([buffer]);
    let bitmap = null;
    try {
      bitmap = await createImageBitmap(blob);
    } catch {
      bitmap = await loadImage(blob); // older mobile browsers
    }
    if (screenCanvas.width !== bitmap.width || screenCanvas.height !== bitmap.height) {
      screenCanvas.width = bitmap.width;
      screenCanvas.height = bitmap.height;
      applyScreenZoom();
    }
    screenCanvas.getContext('2d').drawImage(bitmap, 0, 0);
    checkBlackFrame(bitmap);
    screenStats.frames++;
    screenStats.bytes += buffer.byteLength;
    updateScreenStats(bitmap.width, bitmap.height);
    bitmap.close?.();
  } catch { /* incomplete frame */ }
}

/// Fallback decoder for browsers without createImageBitmap on blobs.
function loadImage(blob) {
  return new Promise((resolve, reject) => {
    const url = URL.createObjectURL(blob);
    const image = new Image();
    image.onload = () => { URL.revokeObjectURL(url); resolve(image); };
    image.onerror = () => { URL.revokeObjectURL(url); reject(new Error('decode failed')); };
    image.src = url;
  });
}

function updateScreenStats(width, height) {
  const now = performance.now();
  if (!screenStats.since) screenStats.since = now;
  const elapsed = (now - screenStats.since) / 1000;
  if (elapsed < 1) return;
  const fps = screenStats.frames / elapsed;
  if (blackStreak < 15) {
    $('#screenHint').textContent = `${fps.toFixed(1)} fps · ${width}×${height} · ${fmtBytes(screenStats.bytes / Math.max(1, screenStats.frames))}/frame`;
  }
  screenStats.frames = 0;
  screenStats.bytes = 0;
  screenStats.since = now;
}

// Small probe canvas used to detect fully black frames (locked / disconnected desktop).
const probeCanvas = document.createElement('canvas');
probeCanvas.width = 48;
probeCanvas.height = 27;
let blackStreak = 0;
let blackHintShown = false;

function checkBlackFrame(bitmap) {
  try {
    const context = probeCanvas.getContext('2d', { willReadFrequently: true });
    context.drawImage(bitmap, 0, 0, probeCanvas.width, probeCanvas.height);
    const data = context.getImageData(0, 0, probeCanvas.width, probeCanvas.height).data;
    let sum = 0;
    for (let i = 0; i < data.length; i += 4) sum += data[i] + data[i + 1] + data[i + 2];
    const black = sum < probeCanvas.width * probeCanvas.height * 3 * 2;
    blackStreak = black ? blackStreak + 1 : 0;
    if (blackStreak === 15) {
      $('#screenHint').textContent = 'The agent keeps sending black frames: the desktop may be locked, on a secure screen, or the session disconnected (RDP).';
      blackHintShown = true;
    } else if (!black && blackHintShown) {
      $('#screenHint').textContent = '';
      blackHintShown = false;
    }
  } catch {
    // Detection is best effort.
  }
}

$('#screenScreenshot').onclick = () => {
  screenCanvas.toBlob((blob) => {
    if (!blob) return;
    const link = document.createElement('a');
    link.href = URL.createObjectURL(blob);
    link.download = `argus-${state.current?.name || 'screen'}-${new Date().toISOString().replace(/[:.]/g, '-')}.png`;
    link.click();
    setTimeout(() => URL.revokeObjectURL(link.href), 5000);
    toast('Screenshot saved');
  }, 'image/png');
};

$('#screenFullscreen').onclick = toggleScreenFullscreen;
$('#screenExit').onclick = exitScreenFullscreen;

function toggleScreenFullscreen() {
  const wrap = $('#screenWrap');
  if (document.fullscreenElement) { document.exitFullscreen?.(); return; }
  if (wrap.classList.contains('pseudo-fullscreen')) { exitPseudoFullscreen(); return; }
  if (wrap.requestFullscreen) {
    wrap.requestFullscreen()
      .then(() => { $('#screenExit').hidden = false; })
      .catch(() => enterPseudoFullscreen());
    // Some mobile browsers keep the request pending forever: fall back quickly.
    setTimeout(() => {
      if (!document.fullscreenElement && !wrap.classList.contains('pseudo-fullscreen')) enterPseudoFullscreen();
    }, 600);
  } else {
    enterPseudoFullscreen();
  }
}

function enterPseudoFullscreen() {
  $('#screenWrap').classList.add('pseudo-fullscreen');
  document.body.classList.add('screen-locked');
  $('#screenExit').hidden = false;
}

function exitPseudoFullscreen() {
  $('#screenWrap').classList.remove('pseudo-fullscreen');
  document.body.classList.remove('screen-locked');
  $('#screenExit').hidden = true;
}

function exitScreenFullscreen() {
  if (document.fullscreenElement) { document.exitFullscreen?.(); } else { exitPseudoFullscreen(); }
}

document.addEventListener('fullscreenchange', () => {
  $('#screenExit').hidden = !document.fullscreenElement;
});

// Touch support: one finger = move + click, drag keeps the button held, two fingers = wheel.
let touchDragging = false;
let lastTouchY = null;

function touchPoint(touch) {
  return screenPoint({ clientX: touch.clientX, clientY: touch.clientY });
}

screenCanvas.addEventListener('touchstart', (event) => {
  if (!state.screen.running || !$('#screenControl').checked) return;
  event.preventDefault();
  if (event.touches.length >= 2) {
    lastTouchY = (event.touches[0].clientY + event.touches[1].clientY) / 2;
    return;
  }

  const point = touchPoint(event.touches[0]);
  wsSend('input.mouse', { action: 'move', x: point.x, y: point.y, button: null, delta: 0 });
  wsSend('input.mouse', { action: 'down', x: 0, y: 0, button: 'left', delta: 0 });
  touchDragging = true;
}, { passive: false });

screenCanvas.addEventListener('touchmove', (event) => {
  if (!state.screen.running || !$('#screenControl').checked) return;
  event.preventDefault();
  if (event.touches.length >= 2 && lastTouchY !== null) {
    const y = (event.touches[0].clientY + event.touches[1].clientY) / 2;
    const delta = Math.round(lastTouchY - y) * 20;
    if (Math.abs(delta) >= 20) {
      wsSend('input.mouse', { action: 'wheel', x: 0, y: 0, button: null, delta });
      lastTouchY = y;
    }

    return;
  }

  const point = touchPoint(event.touches[0]);
  wsSend('input.mouse', { action: 'move', x: point.x, y: point.y, button: null, delta: 0 });
}, { passive: false });

screenCanvas.addEventListener('touchend', (event) => {
  if (!state.screen.running) return;
  if (touchDragging) {
    wsSend('input.mouse', { action: 'up', x: 0, y: 0, button: 'left', delta: 0 });
    touchDragging = false;
  }

  if (event.touches.length === 0) lastTouchY = null;
}, { passive: false });

// Session recording: the canvas stream is recorded in the browser (WebM).
let recorder = null;
let recordedChunks = [];
$('#screenRecord').onclick = () => {
  const button = $('#screenRecord');
  if (recorder) {
    recorder.stop();
    return;
  }

  if (!state.screen.running) { toast('Start the screen stream first', 'error'); return; }
  try {
    const mimeType = ['video/webm;codecs=vp9', 'video/webm;codecs=vp8', 'video/webm'].find((type) => MediaRecorder.isTypeSupported(type));
    recordedChunks = [];
    recorder = new MediaRecorder(screenCanvas.captureStream(10), mimeType ? { mimeType } : undefined);
    recorder.ondataavailable = (event) => { if (event.data.size) recordedChunks.push(event.data); };
    recorder.onstop = () => {
      const blob = new Blob(recordedChunks, { type: 'video/webm' });
      const link = document.createElement('a');
      link.href = URL.createObjectURL(blob);
      link.download = `argus-${state.current?.name || 'screen'}-${new Date().toISOString().replace(/[:.]/g, '-')}.webm`;
      link.click();
      setTimeout(() => URL.revokeObjectURL(link.href), 5000);
      recorder = null;
      button.textContent = 'Record';
      button.classList.remove('danger');
      toast('Recording saved');
    };
    recorder.start(1000);
    button.textContent = 'Stop recording';
    button.classList.add('danger');
  } catch (error) { commandError(error); }
};

// Audio from the target: PCM frames arrive on channels 2 (system) and 3 (microphone).
const audioState = { system: false, microphone: false };
function toggleAudio(source) {
  ensureAudioContext(); // must happen inside the tap/click gesture
  audioState[source] = !audioState[source];
  const button = source === 'system' ? $('#screenAudio') : $('#screenMic');
  button.classList.toggle('primary', audioState[source]);
  if (audioState.system || audioState.microphone) {
    wsSend('audio.start', {
      system: audioState.system, microphone: audioState.microphone, codec: 'pcm',
      systemDevice: Number($('#screenAudioDevice').value ?? -1),
      microphoneDevice: Number($('#screenMicDevice').value ?? -1),
      gateThreshold: 300
    });
  } else {
    wsSend('audio.stop', {});
  }
}

$('#screenAudio').onclick = () => toggleAudio('system');
$('#screenMic').onclick = () => toggleAudio('microphone');

// Capture devices of the target, for the microphone selector.
async function loadAudioDevices() {
  try {
    const devices = await cmd('audio.devices');
    $('#screenMicDevice').innerHTML = '<option value="-1">default mic</option>' + (devices.capture || [])
      .map((device) => `<option value="${device.index}">${esc(device.name)}</option>`).join('');
    $('#screenAudioDevice').innerHTML = '<option value="-1">default output</option>' + (devices.render || [])
      .map((device) => `<option value="${device.index}">${esc(device.name)}</option>`).join('');
  } catch { /* device list is optional */ }
}

function screenPoint(event) {
  const rect = screenCanvas.getBoundingClientRect();
  const info = state.screen.info;
  const width = info?.width || screenCanvas.width;
  const height = info?.height || screenCanvas.height;
  return {
    x: Math.round((event.clientX - rect.left) / rect.width * width),
    y: Math.round((event.clientY - rect.top) / rect.height * height)
  };
}

let lastMove = 0;
screenCanvas.addEventListener('mousemove', (event) => {
  if (!state.screen.running || !$('#screenControl').checked) return;
  const now = performance.now();
  if (now - lastMove < 40) return;
  lastMove = now;
  const point = screenPoint(event);
  wsSend('input.mouse', { action: 'move', x: point.x, y: point.y, button: null, delta: 0 });
});
screenCanvas.addEventListener('mousedown', (event) => {
  if (!state.screen.running || !$('#screenControl').checked) return;
  screenCanvas.focus();
  wsSend('input.mouse', { action: 'down', x: 0, y: 0, button: event.button === 2 ? 'right' : event.button === 1 ? 'middle' : 'left', delta: 0 });
});
screenCanvas.addEventListener('mouseup', (event) => {
  if (!state.screen.running || !$('#screenControl').checked) return;
  wsSend('input.mouse', { action: 'up', x: 0, y: 0, button: event.button === 2 ? 'right' : event.button === 1 ? 'middle' : 'left', delta: 0 });
});
screenCanvas.addEventListener('contextmenu', (event) => event.preventDefault());
screenCanvas.addEventListener('wheel', (event) => {
  if (!state.screen.running || !$('#screenControl').checked) return;
  event.preventDefault();
  wsSend('input.mouse', { action: 'wheel', x: 0, y: 0, button: null, delta: -event.deltaY });
}, { passive: false });

const vkByKey = {
  Enter: 13, Escape: 27, Tab: 9, Backspace: 8, ' ': 32,
  ArrowLeft: 37, ArrowUp: 38, ArrowRight: 39, ArrowDown: 40,
  Delete: 46, Home: 36, End: 35, PageUp: 33, PageDown: 34, Insert: 45,
  Shift: 16, Control: 17, Alt: 18, Meta: 91, CapsLock: 20,
  F1: 112, F2: 113, F3: 114, F4: 115, F5: 116, F6: 117,
  F7: 118, F8: 119, F9: 120, F10: 121, F11: 122, F12: 123
};

screenCanvas.addEventListener('keydown', (event) => {
  if (!state.screen.running || !$('#screenControl').checked) return;
  if (event.key.length === 1 && !event.ctrlKey && !event.altKey && !event.metaKey) {
    wsSend('input.text', { text: event.key });
    event.preventDefault();
    return;
  }
  const vk = vkByKey[event.key];
  if (vk) { wsSend('input.key', { vk, down: true }); event.preventDefault(); }
});
screenCanvas.addEventListener('keyup', (event) => {
  if (!state.screen.running || !$('#screenControl').checked) return;
  const vk = vkByKey[event.key];
  if (vk && event.key.length !== 1) { wsSend('input.key', { vk, down: false }); event.preventDefault(); }
});

// ------------------------------------------------------------------ audio
function ensureAudioContext() {
  state.audioContext ||= new (window.AudioContext || window.webkitAudioContext)();
  // Mobile browsers suspend the context until a user gesture: resume on every use.
  if (state.audioContext.state === 'suspended') state.audioContext.resume?.();
  return state.audioContext;
}

function playAudio(buffer, channel) {
  try {
    const context = ensureAudioContext();
    const channels = channel === 2 ? 2 : 1;
    const samples = new Int16Array(buffer.buffer, buffer.byteOffset, Math.floor(buffer.byteLength / 2));
    const audioBuffer = context.createBuffer(channels, samples.length / channels, 48000);
    for (let channelIndex = 0; channelIndex < channels; channelIndex++) {
      const output = audioBuffer.getChannelData(channelIndex);
      for (let i = 0; i < output.length; i++) output[i] = samples[i * channels + channelIndex] / 32768;
    }
    const source = context.createBufferSource();
    source.buffer = audioBuffer;
    source.connect(context.destination);
    source.start();
  } catch { /* audio unavailable */ }
}

// ------------------------------------------------------------------ files
const selectedFiles = new Set();

function updateBulkBar() {
  $('#filesBulkBar').hidden = selectedFiles.size === 0;
  $('#filesBulkCount').textContent = `${selectedFiles.size} selected`;
}

function clearSelection() {
  selectedFiles.clear();
  updateBulkBar();
  for (const box of $$('#filesTable tbody .row-check')) box.checked = false;
  const all = $('#filesSelectAll');
  if (all) all.checked = false;
}

$('#filesSelectAll').onchange = () => {
  const checked = $('#filesSelectAll').checked;
  for (const row of $$('#filesTable tbody tr')) {
    const box = $('.row-check', row);
    if (!box) continue;
    box.checked = checked;
    checked ? selectedFiles.add(row.dataset.path) : selectedFiles.delete(row.dataset.path);
  }
  updateBulkBar();
};

$('#filesBulkClear').onclick = clearSelection;
$('#filesBulkDownload').onclick = () => {
  for (const path of [...selectedFiles]) downloadFile(path);
};
$('#filesBulkDelete').onclick = async () => {
  if (!confirm(`Delete ${selectedFiles.size} item(s)? (moved to the trash when available)`)) return;
  for (const path of [...selectedFiles]) {
    try { await cmd('fs.delete', { path, permanent: false }); }
    catch (error) { commandError(error); }
  }

  clearSelection();
  loadFiles(state.filesPath);
};

async function loadFiles(path) {
  clearSelection();
  try {
    const listing = await cmd('fs.list', { path });
    state.filesPath = listing.path;
    $('#filesPath').value = listing.path;
    const rows = listing.entries.map((entry) => {
      const full = joinPath(listing.path, entry.name);
      return `<tr data-path="${esc(full)}" data-dir="${entry.isDirectory}">
        <td class="check-col"><input type="checkbox" class="row-check" /></td>
        <td class="name-cell"><a href="#" class="entry-name">${entry.isDirectory ? '&#128193;' : '&#128196;'} ${esc(entry.name)}</a></td>
        <td>${entry.isDirectory ? '' : fmtBytes(entry.size)}</td>
        <td>${fmtDate(entry.modified)}</td>
        <td class="actions">
          ${entry.isDirectory ? '' : `<a class="btn small" href="/api/machines/${state.current.id}/download?path=${encodeURIComponent(full)}" title="Download">&#8615;</a>`}
          <button class="btn small act-more" title="More actions">&#8943;</button>
        </td>
      </tr>`;
    }).join('');
    $('#filesTable tbody').innerHTML = rows;
    $('#filesStatus').textContent = `${listing.entries.length} entries`;
    for (const row of $$('#filesTable tbody tr')) {
      const path = row.dataset.path;
      const isDirectory = row.dataset.dir === 'true';
      const entry = listing.entries.find((candidate) => joinPath(listing.path, candidate.name) === path);
      $('.entry-name', row).onclick = (event) => {
        event.preventDefault();
        if (isDirectory) loadFiles(path);
        else downloadFile(path);
      };
      row.ondblclick = () => { if (isDirectory) loadFiles(path); };
      $('.act-more', row).onclick = () => fileActions(path, entry ?? { name: path.split('/').pop(), isDirectory });
      $('.row-check', row).onchange = (event) => {
        event.target.checked ? selectedFiles.add(path) : selectedFiles.delete(path);
        updateBulkBar();
      };
    }
  } catch (error) { commandError(error); }
}

function joinPath(base, name) {
  if (base.endsWith('/')) return base + name;
  return base + '/' + name;
}

function parentPath(path) {
  if (!path || path === '/') return '/';
  const trimmed = path.replace(/\/+$/, '');
  const index = trimmed.lastIndexOf('/');
  return index <= 0 ? '/' : trimmed.slice(0, index);
}

function downloadFile(path) { location.href = `/api/machines/${state.current.id}/download?path=${encodeURIComponent(path)}`; }

// ------------------------------------------------------------------ diff / folder compare
/// Line diff (LCS). Returns a list of { type: ' ', '-' or '+', text }.
function diffLines(leftText, rightText) {
  let a = leftText.split('\n');
  let b = rightText.split('\n');
  const cap = 1500;
  let truncated = false;
  if (a.length > cap || b.length > cap) { a = a.slice(0, cap); b = b.slice(0, cap); truncated = true; }

  const rows = a.length;
  const cols = b.length;
  const length = new Uint32Array((rows + 1) * (cols + 1));
  for (let i = rows - 1; i >= 0; i--) {
    for (let j = cols - 1; j >= 0; j--) {
      length[i * (cols + 1) + j] = a[i] === b[j]
        ? length[(i + 1) * (cols + 1) + (j + 1)] + 1
        : Math.max(length[(i + 1) * (cols + 1) + j], length[i * (cols + 1) + (j + 1)]);
    }
  }

  const result = [];
  let i = 0;
  let j = 0;
  while (i < rows && j < cols) {
    if (a[i] === b[j]) { result.push({ type: ' ', text: a[i] }); i++; j++; }
    else if (length[(i + 1) * (cols + 1) + j] >= length[i * (cols + 1) + (j + 1)]) { result.push({ type: '-', text: a[i] }); i++; }
    else { result.push({ type: '+', text: b[j] }); j++; }
  }

  while (i < rows) { result.push({ type: '-', text: a[i++] }); }
  while (j < cols) { result.push({ type: '+', text: b[j++] }); }
  if (truncated) result.push({ type: ' ', text: '… (comparison truncated)' });
  return result;
}

function renderDiff(lines) {
  return lines.map((line) => `${line.type} ${line.text}`).join('\n');
}

/// Hex + ASCII dump of the first 64 KB of a file (the bytes come through the download channel).
async function hexView(path) {
  openModal('Hex view', `<div class="mono small-text">${esc(path)}</div><pre class="console" id="hexOutput">Loading…</pre>`,
    [{ label: 'Close', onClick: closeModal }]);
  try {
    const response = await api(`/api/machines/${state.current.id}/download?path=${encodeURIComponent(path)}`);
    const reader = response.body.getReader();
    const chunks = [];
    let total = 0;
    while (total < 65536) {
      const { done, value } = await reader.read();
      if (done) break;
      chunks.push(value);
      total += value.length;
    }

    reader.cancel().catch(() => {});
    const merged = new Uint8Array(total);
    let offset = 0;
    for (const chunk of chunks) { merged.set(chunk, offset); offset += chunk.length; }
    const data = merged.slice(0, 65536);

    let output = '';
    for (let index = 0; index < data.length; index += 16) {
      const slice = data.slice(index, index + 16);
      const hex = [...slice].map((byte) => byte.toString(16).padStart(2, '0')).join(' ').padEnd(47, ' ');
      const ascii = [...slice].map((byte) => (byte >= 32 && byte < 127) ? String.fromCharCode(byte) : '.').join('');
      output += index.toString(16).padStart(8, '0') + '  ' + hex + '  ' + ascii + '\n';
    }

    $('#hexOutput').textContent = output || '(empty file)';
  } catch (error) {
    $('#hexOutput').textContent = error.message;
  }
}

/// Compares two folder listings: missing entries, size differences.
function compareFolders(leftPath, leftEntries, rightPath, rightEntries) {
  const left = new Map(leftEntries.map((entry) => [entry.name, entry]));
  const right = new Map(rightEntries.map((entry) => [entry.name, entry]));
  const onlyLeft = [...left.keys()].filter((name) => !right.has(name));
  const onlyRight = [...right.keys()].filter((name) => !left.has(name));
  const sizeDiff = [...left.keys()].filter((name) => {
    const a = left.get(name);
    const b = right.get(name);
    return b && !a.isDirectory && !b.isDirectory && a.size !== b.size;
  });

  const section = (title, items) => items.length ? `${title} (${items.length}):\n` + items.map((item) => '  ' + item).join('\n') + '\n' : '';
  return `Comparing\n  ${leftPath}\n  ${rightPath}\n\n`
    + section('Only in the first folder', onlyLeft)
    + section('Only in the second folder', onlyRight)
    + section('Different size', sizeDiff)
    + (onlyLeft.length + onlyRight.length + sizeDiff.length === 0 ? 'The folders match (same names and sizes).' : '');
}

/// Per-entry action menu (download, hash, properties, ACL, extract, media, manifest…).
function fileActions(path, entry) {
  const name = entry.name.toLowerCase();
  const isArchive = /\.(zip|tar|tgz|tar\.gz|tar\.xz)$/.test(name);
  const isMedia = /\.(mp3|mp4|mkv|avi|wav|ogg|flac|webm|mov|m4a)$/.test(name);
  openModal(entry.name, `
    <p class="mono small-text">${esc(path)}</p>
    <div class="row wrap">
      ${entry.isDirectory ? '' : '<button class="btn" data-action="download">Download</button>'}
      ${entry.isDirectory ? '<button class="btn" data-action="zip">Download ZIP</button>' : ''}
      ${entry.isDirectory ? '' : '<button class="btn" data-action="hash">SHA-256</button>'}
      ${entry.isDirectory ? '' : '<button class="btn" data-action="hex">Hex view</button>'}
      ${entry.isDirectory ? '' : '<button class="btn" data-action="diff">Diff with…</button>'}
      ${entry.isDirectory ? '<button class="btn" data-action="compare">Compare folder…</button>' : ''}
      <button class="btn" data-action="properties">Properties</button>
      <button class="btn" data-action="acl">ACL</button>
      <button class="btn" data-action="ownership">Take ownership</button>
      ${entry.isDirectory ? '' : '<button class="btn" data-action="edit">Edit text</button>'}
      ${isArchive ? '<button class="btn" data-action="extract">Extract…</button>' : ''}
      ${isMedia ? '<button class="btn" data-action="play">Play on target</button>' : ''}
      ${entry.isDirectory ? '<button class="btn" data-action="manifest">Create manifest</button><button class="btn" data-action="verify">Verify manifest</button>' : ''}
      <button class="btn" data-action="rename">Rename…</button>
      <button class="btn" data-action="copy">Copy…</button>
      <button class="btn danger" data-action="delete">Delete</button>
    </div>
    <pre class="console small" id="fileActionResult" hidden></pre>`,
  [{ label: 'Close', onClick: closeModal }]);

  for (const button of $$('#modalBody [data-action]')) {
    button.onclick = async () => {
      const output = $('#fileActionResult');
      const show = (text) => { output.hidden = false; output.textContent = text; };
      try {
        switch (button.dataset.action) {
          case 'download': downloadFile(path); break;
          case 'zip': location.href = `/api/machines/${state.current.id}/zip?path=${encodeURIComponent(path)}`; break;
          case 'hash': { const result = await cmd('fs.hash', { path, algorithm: 'SHA-256' }); show(`${result.algorithm}\n${result.hash}\n${fmtBytes(result.size)}`); break; }
          case 'hex': hexView(path); break;
          case 'properties': { const result = await cmd('fs.properties', { path }); show(Object.entries(result).map(([key, value]) => `${key}: ${value}`).join('\n')); break; }
          case 'acl': { const result = await cmd('fs.acl', { path }); show(`Owner: ${result.owner}\n` + result.entries.map((aclEntry) => `${aclEntry.identity}  ${aclEntry.rights}  ${aclEntry.type}`).join('\n')); break; }
          case 'ownership': { await cmd('fs.acl.takeOwnership', { path }); show('Ownership taken (requires privileges on the target).'); break; }
          case 'edit': closeModal(); editTextFile(path); break;
          case 'extract': {
            const destination = await promptModal('Extract archive', 'Destination folder', path + '.extracted');
            if (destination) { await cmd('fs.extract', { path, destination }); toast('Extracted'); loadFiles(state.filesPath); }
            break;
          }
          case 'play': await cmd('media.play', { path }); toast('Playback started on the target'); break;
          case 'manifest': { const result = await cmd('fs.manifest', { path }); show(`manifest.sha256 written for ${result.files} files.`); break; }
          case 'verify': { const result = await cmd('fs.verifyManifest', { path }); show(`OK: ${result.ok}\nMissing: ${(result.missing || []).join(', ') || 'none'}\nMismatched: ${(result.mismatched || []).join(', ') || 'none'}`); break; }
          case 'diff': {
            const other = await promptModal('Diff', 'Path of the file to compare with', path);
            if (!other) break;
            const [left, right] = await Promise.all([
              cmd('fs.readText', { path, maxBytes: 1048576, offset: 0 }),
              cmd('fs.readText', { path: other, maxBytes: 1048576, offset: 0 })
            ]);
            if (left.isBinary || right.isBinary) { show('Binary file: diff not available.'); break; }
            show(`--- ${path}\n+++ ${other}\n` + renderDiff(diffLines(left.text, right.text)));
            break;
          }
          case 'compare': {
            const other = await promptModal('Compare folders', 'Path of the folder to compare with', path);
            if (!other) break;
            const [left, right] = await Promise.all([
              cmd('fs.list', { path }),
              cmd('fs.list', { path: other })
            ]);
            show(compareFolders(path, left.entries, other, right.entries));
            break;
          }
          case 'verify': { const result = await cmd('fs.verifyManifest', { path }); show(`OK: ${result.ok}\nMissing: ${(result.missing || []).join(', ') || 'none'}\nMismatched: ${(result.mismatched || []).join(', ') || 'none'}`); break; }
          case 'rename': closeModal(); renameEntry(path); break;
          case 'copy': {
            const destination = await promptModal('Copy', 'Destination path', path + '.copy');
            if (destination) { await cmd('fs.copy', { path, newPath: destination, overwrite: false }); show('Copied to ' + destination); loadFiles(state.filesPath); }
            break;
          }
          case 'delete': closeModal(); deleteEntry(path); break;
        }
      } catch (error) { show(error.message); }
    };
  }
}

$('#filesUp').onclick = () => loadFiles(parentPath(state.filesPath));
$('#filesGo').onclick = () => loadFiles($('#filesPath').value || '/');
$('#filesPath').addEventListener('keydown', (event) => { if (event.key === 'Enter') loadFiles($('#filesPath').value || '/'); });
$('#filesRefresh').onclick = () => loadFiles(state.filesPath);
$('#filesSizes').onclick = async () => {
  try {
    const result = await cmd('fs.folderSizes', { path: state.filesPath });
    openModal('Folder sizes', `<p class="mono small-text">${esc(result.path)}</p><div class="table-wrap short"><table class="table">
      <thead><tr><th>Folder</th><th>Size</th></tr></thead><tbody>
      ${result.folders.map((folder) => `<tr><td>${esc(folder.name)}</td><td>${fmtBytes(folder.size)}</td></tr>`).join('')}
      </tbody></table></div>`, [{ label: 'Close', onClick: closeModal }]);
  } catch (error) { commandError(error); }
};
$('#filesZip').onclick = () => { location.href = `/api/machines/${state.current.id}/zip?path=${encodeURIComponent(state.filesPath)}`; };

$('#filesMount').onclick = async () => {
  try {
    const result = await apiJson(`/api/machines/${state.current.id}/webdav`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ path: state.filesPath })
    });
    if (result.error) throw new Error(result.error);
    openModal('WebDAV mount', `
      <p>The remote folder is exposed read-only at:</p>
      <p class="mono small-text">${esc(result.url)}</p>
      <p class="muted">Mount it from the machine running the server:<br/>
      Windows Explorer: Map network drive → ${esc(result.url)}<br/>
      Linux: davfs2, gvfs or <code>mount -t davfs ${esc(result.url)} /mnt/point</code></p>`,
    [
      { label: 'Copy URL', onClick: () => { navigator.clipboard?.writeText(result.url); toast('URL copied'); } },
      { label: 'Close', className: 'primary', onClick: closeModal }
    ]);
  } catch (error) { commandError(error); }
};

$('#filesUnmount').onclick = async () => {
  try { await apiJson(`/api/machines/${state.current.id}/webdav`, { method: 'DELETE' }); toast('WebDAV unmounted'); }
  catch (error) { commandError(error); }
};

$('#filesMkdir').onclick = async () => {
  const name = await promptModal('New folder', 'Folder name');
  if (!name) return;
  try { await cmd('fs.mkdir', { path: joinPath(state.filesPath, name) }); loadFiles(state.filesPath); } catch (error) { commandError(error); }
};

async function renameEntry(path) {
  const newPath = await promptModal('Rename', 'New path', path);
  if (!newPath) return;
  try { await cmd('fs.rename', { path, newPath }); loadFiles(state.filesPath); } catch (error) { commandError(error); }
}

async function deleteEntry(path) {
  if (!confirm(`Delete ${path}? (moved to the trash when available)`)) return;
  try { await cmd('fs.delete', { path, permanent: false }); loadFiles(state.filesPath); } catch (error) { commandError(error); }
}

async function editTextFile(path) {
  try {
    const file = await cmd('fs.readText', { path, maxBytes: 2097152, offset: 0 });
    if (file.isBinary) { toast('Binary file - use the download button.', 'error'); return; }
    openModal('Edit ' + path, `<textarea class="input mono editor" id="editorText" rows="18" spellcheck="false">${esc(file.text)}</textarea>${file.truncated ? '<p class="muted">Only the first 2 MB are shown: saving would truncate the file.</p>' : ''}`, [
      { label: 'Cancel', onClick: closeModal },
      { label: 'Save', className: 'primary', onClick: saveEditor }
    ]);
    $('#editorText').addEventListener('keydown', (event) => {
      if ((event.ctrlKey || event.metaKey) && event.key.toLowerCase() === 's') {
        event.preventDefault();
        saveEditor();
      }
    });

    async function saveEditor() {
      if (file.truncated && !confirm('The file was truncated: save anyway?')) return;
      try {
        await cmd('fs.writeText', { path, text: $('#editorText').value });
        closeModal();
        toast('Saved');
        loadFiles(state.filesPath);
      } catch (error) { commandError(error); }
    }
  } catch (error) { commandError(error); }
}

$('#filesUploadBtn').onclick = () => $('#filesUpload').click();
$('#filesUploadDirBtn').onclick = () => $('#filesUploadDir').click();
$('#filesUploadDir').onchange = async () => {
  const input = $('#filesUploadDir');
  for (const file of input.files) {
    try {
      const relative = file.webkitRelativePath || file.name;
      await uploadWithProgress(joinPath(state.filesPath, relative), file, (fraction) => {
        $('#filesStatus').textContent = `Uploading ${relative}: ${Math.round(fraction * 100)} %`;
      });
    } catch (error) { commandError(error); }
  }

  input.value = '';
  toast('Folder uploaded');
  loadFiles(state.filesPath);
};

// Drag & drop: drop files on the listing to upload them to the current folder.
const filesTable = $('#filesTable');
filesTable.addEventListener('dragover', (event) => { event.preventDefault(); filesTable.classList.add('drop-target'); });
filesTable.addEventListener('dragleave', () => filesTable.classList.remove('drop-target'));
filesTable.addEventListener('drop', async (event) => {
  event.preventDefault();
  filesTable.classList.remove('drop-target');
  for (const file of event.dataTransfer.files) {
    try {
      await uploadWithProgress(joinPath(state.filesPath, file.name), file, (fraction) => {
        $('#filesStatus').textContent = `Uploading ${file.name}: ${Math.round(fraction * 100)} %`;
      });
      toast(`Uploaded ${file.name}`);
    } catch (error) { commandError(error); }
  }
  loadFiles(state.filesPath);
});
$('#filesUpload').onchange = async () => {
  const input = $('#filesUpload');
  for (const file of input.files) {
    try {
      const target = joinPath(state.filesPath, file.name);
      await uploadWithProgress(target, file, (fraction) => {
        $('#filesStatus').textContent = `Uploading ${file.name}: ${Math.round(fraction * 100)} %`;
      });
      toast(`Uploaded ${file.name}`);
    } catch (error) { commandError(error); }
  }
  input.value = '';
  loadFiles(state.filesPath);
};

/// Upload with progress (fetch has no upload progress, XHR does).
function uploadWithProgress(path, file, onProgress) {
  return new Promise((resolve, reject) => {
    const request = new XMLHttpRequest();
    request.open('POST', `/api/machines/${state.current.id}/upload?path=${encodeURIComponent(path)}`);
    request.upload.onprogress = (event) => { if (event.lengthComputable) onProgress(event.loaded / event.total); };
    request.onload = () => {
      if (request.status >= 200 && request.status < 300) resolve();
      else {
        let message = request.statusText;
        try { message = JSON.parse(request.responseText).error || message; } catch { /* keep statusText */ }
        reject(new Error(message));
      }
    };
    request.onerror = () => reject(new Error('Upload failed'));
    request.send(file);
  });
}

$('#filesGrepBtn').onclick = async () => {
  const pattern = $('#filesGrep').value.trim();
  if (!pattern) return;
  $('#filesStatus').textContent = 'Searching inside files…';
  try {
    const result = await cmd('fs.grep', { path: state.filesPath, pattern, maxResults: 500 });
    $('#filesTable tbody').innerHTML = result.matches.map((match) => `
      <tr data-path="${esc(match.path)}" data-dir="false">
        <td class="check-col"></td>
        <td class="name-cell"><a href="#" class="entry-name">${esc(match.path)}:${match.line}</a></td>
        <td colspan="2" class="mono ellipsis" title="${esc(match.text)}">${esc(match.text)}</td>
        <td class="actions"><button class="btn small act-open">Open</button></td>
      </tr>`).join('');
    $('#filesStatus').textContent = `${result.matches.length} matches${result.truncated ? ' (truncated)' : ''} for "${pattern}"`;
    for (const row of $$('#filesTable tbody tr')) {
      const path = row.dataset.path;
      $('.act-open', row).onclick = () => editTextFile(path);
      $('.entry-name', row).onclick = (event) => { event.preventDefault(); editTextFile(path); };
    }
  } catch (error) { $('#filesStatus').textContent = error.message; }
};

$('#filesSearchBtn').onclick = async () => {
  const pattern = $('#filesSearch').value.trim() || '*';
  try {
    const result = await cmd('fs.search', { path: state.filesPath, pattern, maxResults: 300 });
    $('#filesTable tbody').innerHTML = result.entries.map((entry) => `
      <tr data-path="${esc(entry.fullPath)}" data-dir="${entry.isDirectory}">
        <td class="name-cell"><a href="#" class="entry-name">${entry.isDirectory ? '&#128193;' : '&#128196;'} ${esc(entry.fullPath)}</a></td>
        <td>${entry.isDirectory ? '' : fmtBytes(entry.size)}</td>
        <td>${fmtDate(entry.modified)}</td>
        <td class="actions">
          ${entry.isDirectory ? '' : `<a class="btn small" href="/api/machines/${state.current.id}/download?path=${encodeURIComponent(entry.fullPath)}">&#8615;</a>`}
          <button class="btn small act-more">&#8943;</button>
        </td>
      </tr>`).join('');
    $('#filesStatus').textContent = `${result.entries.length} results for ${result.pattern}`;
    for (const row of $$('#filesTable tbody tr')) {
      const path = row.dataset.path;
      const entry = result.entries.find((candidate) => candidate.fullPath === path);
      $('.entry-name', row).onclick = (event) => {
        event.preventDefault();
        if (row.dataset.dir === 'true') loadFiles(path);
        else downloadFile(path);
      };
      $('.act-more', row).onclick = () => fileActions(path, {
        name: path.split(/[\\/]/).pop(),
        isDirectory: row.dataset.dir === 'true',
        size: entry?.size ?? 0
      });
    }
  } catch (error) { commandError(error); }
};

// ------------------------------------------------------------------ shell
$('#shellNew').onclick = async () => {
  try {
    const started = await wsCommand('shell.start', { shellType: $('#shellType').value });
    state.shells[started.shellId] = { id: started.shellId, type: started.shellType, output: '' };
    state.activeShell = started.shellId;
    renderShellSelect();
    renderShellOutput();
    $('#shellInput').focus();
  } catch (error) { commandError(error); }
};

$('#shellStop').onclick = async () => {
  if (!state.activeShell) return;
  try { await wsCommand('shell.stop', { shellId: state.activeShell }); } catch { /* already gone */ }
  delete state.shells[state.activeShell];
  state.activeShell = Object.keys(state.shells)[0] ?? null;
  renderShellSelect();
  renderShellOutput();
};

$('#shellSelect').onchange = () => { state.activeShell = Number($('#shellSelect').value); renderShellOutput(); };

$('#shellInput').addEventListener('keydown', async (event) => {
  const input = $('#shellInput');
  if (event.key === 'ArrowUp') {
    event.preventDefault();
    if (!shellHistory.entries.length) return;
    shellHistory.index = Math.min(shellHistory.index + 1, shellHistory.entries.length - 1);
    input.value = shellHistory.entries[shellHistory.entries.length - 1 - shellHistory.index];
    return;
  }

  if (event.key === 'ArrowDown') {
    event.preventDefault();
    shellHistory.index = Math.max(shellHistory.index - 1, -1);
    input.value = shellHistory.index < 0 ? '' : shellHistory.entries[shellHistory.entries.length - 1 - shellHistory.index];
    return;
  }

  if (event.key !== 'Enter') return;
  const line = input.value;
  input.value = '';
  if (line.trim()) { shellHistory.entries.push(line); shellHistory.index = -1; }
  if (!state.activeShell) { toast('Start a shell first', 'error'); return; }
  appendShell(state.shells[state.activeShell], `$ ${line}\n`, false);
  try { await wsCommand('shell.write', { shellId: state.activeShell, line }); } catch (error) { commandError(error); }
});

// Command history for the shell tab (ArrowUp / ArrowDown).
const shellHistory = { entries: [], index: -1 };

function appendShell(shell, text, isError) {
  if (!shell) return;
  shell.output += text;
  if (shell.output.length > 400000) shell.output = shell.output.slice(-200000);
  if (state.activeShell === shell.id) renderShellOutput();
}

function renderShellOutput() {
  const shell = state.activeShell ? state.shells[state.activeShell] : null;
  const output = $('#shellOutput');
  output.textContent = shell?.output ?? '';
  output.scrollTop = output.scrollHeight;
}

function renderShellSelect() {
  $('#shellSelect').innerHTML = Object.values(state.shells)
    .map((shell) => `<option value="${shell.id}" ${shell.id === state.activeShell ? 'selected' : ''}>shell #${shell.id} (${esc(shell.type)})</option>`)
    .join('');
}

// ------------------------------------------------------------------ processes
async function loadProcesses() {
  try {
    const list = await cmd('proc.list');
    const filter = $('#procFilter').value.toLowerCase();
    const processes = list.processes.filter((process) =>
      !filter || `${process.pid} ${process.name} ${process.title}`.toLowerCase().includes(filter));
    // CPU history per process (kept while the tab is open, drawn in the details).
    for (const process of list.processes) {
      const history = state.processHistory[process.pid] ||= [];
      history.push(process.cpuPercent);
      if (history.length > 120) history.shift();
    }
    $('#procCount').textContent = `${processes.length} / ${list.processes.length}`;
    $('#procTable tbody').innerHTML = processes.map((process) => `
      <tr data-pid="${process.pid}">
        <td>${process.pid}</td>
        <td>${esc(process.name)}</td>
        <td>${process.cpuPercent.toFixed(1)}</td>
        <td>${fmtBytes(process.workingSetBytes)}</td>
        <td class="ellipsis" title="${esc(process.title)}">${esc(process.title)}</td>
        <td class="actions">
          <button class="btn small" data-action="details">&#8943;</button>
          <button class="btn small" data-action="priority">Prio</button>
          <button class="btn small" data-action="suspend">Susp</button>
          <button class="btn small danger" data-action="kill">Kill</button>
        </td>
      </tr>`).join('');
    for (const row of $$('#procTable tbody tr')) {
      const process = processes.find((candidate) => String(candidate.pid) === row.dataset.pid);
      for (const button of $$('button', row)) {
        button.onclick = async () => {
          switch (button.dataset.action) {
            case 'details': processDetails(process); break;
            case 'priority': processPriority(process); break;
            case 'suspend':
              try { await cmd(button.textContent === 'Susp' ? 'proc.suspend' : 'proc.resume', { pid: process.pid }); toast('Done'); }
              catch (error) { commandError(error); }
              break;
            case 'kill':
              if (!confirm(`Kill ${process.name} (${process.pid}) and its children?`)) return;
              try { await cmd('proc.kill', { pid: process.pid, tree: true }); toast('Process killed'); loadProcesses(); }
              catch (error) { commandError(error); }
              break;
          }
        };
      }
    }
  } catch (error) { commandError(error); }
}

/// Full details of a process: owner, signature, threads, modules and memory map.
async function processDetails(process) {
  const kv = [['PID', process.pid], ['Parent', process.parentPid], ['Name', process.name], ['Path', process.path],
    ['Started', fmtDate(process.startTime)], ['CPU', process.cpuPercent + ' %'], ['Memory', fmtBytes(process.workingSetBytes)]]
    .map(([key, value]) => `<div><dt>${esc(key)}</dt><dd>${esc(value)}</dd></div>`).join('');
  openModal('Process ' + process.name, `<div class="kv">${kv}</div>
    <h3>CPU history</h3>
    <canvas id="cpuHistory" width="640" height="90" class="cpu-history"></canvas>
    <div id="procDetailsExtra">Loading…</div>`,
    [{ label: 'Close', onClick: closeModal }]);
  drawCpuHistory(process.pid);

  const run = async (label, action) => {
    try { return `<h3>${label}</h3><pre class="console small">${esc(await action())}</pre>`; }
    catch (error) { return `<h3>${label}</h3><p class="muted">${esc(error.message)}</p>`; }
  };
  const parts = await Promise.all([
    run('Owner', async () => { const owner = await cmd('proc.owner', { pid: process.pid }); return `${owner.user} ${owner.domain}`.trim(); }),
    run('Signature', async () => { const signature = await cmd('proc.signature', { pid: process.pid }); return signature.signed ? 'Signed: ' + signature.signer : 'Not signed'; }),
    run('Threads', async () => { const list = await cmd('proc.threads', { pid: process.pid }); return list.threads.slice(0, 300).map((thread) => `${thread.id}\t${thread.state}\tprio ${thread.priority}\t${thread.cpuMs} ms`).join('\n'); }),
    run('Modules', async () => { const list = await cmd('proc.modules', { pid: process.pid }); return list.modules.slice(0, 400).map((module) => `${module.name}\t${module.fileName}`).join('\n'); }),
    run('Memory map', async () => { const map = await cmd('proc.memoryMap', { pid: process.pid }); return map.regions.slice(0, 400).map((region) => `${region.baseAddress}\t${fmtBytes(region.size)}\t${region.state}\t${region.protect}\t${region.type}`).join('\n'); })
  ]);
  const extra = $('#procDetailsExtra');
  if (extra) {
    extra.innerHTML = parts.join('') + `
      <h3>CPU affinity</h3>
      <div class="row wrap">
        <input class="input mono narrow" id="affinityMask" placeholder="hex, e.g. ff" />
        <button class="btn small" id="affinityApply">Apply</button>
        <span class="muted" id="affinityCurrent"></span>
      </div>`;
    try {
      const current = await cmd('proc.affinity', { pid: process.pid, mask: 0 });
      $('#affinityCurrent').textContent = 'current mask: 0x' + current.mask.toString(16);
    } catch (error) { $('#affinityCurrent').textContent = error.message; }

    $('#affinityApply').onclick = async () => {
      try {
        const mask = parseInt($('#affinityMask').value, 16);
        if (!mask) throw new Error('Enter a hex mask, e.g. ff');
        const updated = await cmd('proc.affinity', { pid: process.pid, mask });
        $('#affinityCurrent').textContent = 'current mask: 0x' + updated.mask.toString(16);
      } catch (error) { commandError(error); }
    };
  }
}

/// Line chart of the CPU samples collected for a process while the tab was open.
function drawCpuHistory(pid) {
  const canvas = $('#cpuHistory');
  if (!canvas) return;
  const context = canvas.getContext('2d');
  const history = state.processHistory[pid] || [];
  context.clearRect(0, 0, canvas.width, canvas.height);
  context.strokeStyle = getComputedStyle(document.body).getPropertyValue('--border');
  context.strokeRect(0.5, 0.5, canvas.width - 1, canvas.height - 1);
  if (history.length < 2) {
    context.fillStyle = getComputedStyle(document.body).getPropertyValue('--muted');
    context.font = '12px system-ui';
    context.fillText('Not enough samples yet - keep the Processes tab open.', 10, 20);
    return;
  }

  const max = Math.max(10, ...history);
  context.beginPath();
  history.forEach((value, index) => {
    const x = (index / (history.length - 1)) * (canvas.width - 4) + 2;
    const y = canvas.height - 4 - (value / max) * (canvas.height - 8);
    index === 0 ? context.moveTo(x, y) : context.lineTo(x, y);
  });
  context.strokeStyle = getComputedStyle(document.body).getPropertyValue('--accent');
  context.lineWidth = 2;
  context.stroke();
  context.fillStyle = getComputedStyle(document.body).getPropertyValue('--muted');
  context.font = '11px system-ui';
  context.fillText(`max ${max.toFixed(1)} % - ${history.length} samples`, 8, 14);
}

function processPriority(process) {
  const levels = ['Idle', 'BelowNormal', 'Normal', 'AboveNormal', 'High'];
  openModal('Priority - ' + process.name, `
    <label class="field"><span>Priority class</span>
      <select class="input" id="priorityValue">${levels.map((level) => `<option ${level === 'Normal' ? 'selected' : ''}>${level}</option>`).join('')}</select>
    </label>`, [
    { label: 'Cancel', onClick: closeModal },
    { label: 'Apply', className: 'primary', onClick: async () => {
      try { await cmd('proc.priority', { pid: process.pid, priority: $('#priorityValue').value }); closeModal(); toast('Priority updated'); }
      catch (error) { commandError(error); }
    } }
  ]);
}

$('#procLeaks').onclick = async () => {
  if (!state.current) return commandError(new Error('No machine selected'));
  openModal('Memory leaks', '<p class="muted">Sampling processes for ~20 s…</p>', [{ label: 'Close', onClick: closeModal }]);
  try {
    const data = await apiJson(`/api/machines/${state.current.id}/leaks`, { method: 'POST' });
    if (!data.ok) throw new Error(data.error || 'Leak analysis failed');
    const rows = data.findings.map((finding) => `<tr><td>${finding.pid}</td><td>${esc(finding.name)}</td><td>${finding.samples}</td>
      <td>${fmtBytes(finding.lastBytes - finding.firstBytes)}</td><td>${fmtBytes(Math.max(0, Math.round(finding.slopePerSample)))}</td>
      <td>${finding.r2.toFixed(2)}</td><td>${finding.handleGrowth > 0 ? '+' : ''}${finding.handleGrowth}</td></tr>`).join('');
    $('#modalBody').innerHTML = data.findings.length
      ? `<p class="muted">${data.samples} samples every ${(data.intervalMs / 1000).toFixed(1)} s</p>
         <div class="table-wrap"><table class="table"><thead><tr><th>PID</th><th>Process</th><th>Samples</th><th>Growth</th><th>Per sample</th><th>Fit R²</th><th>Handles Δ</th></tr></thead><tbody>${rows}</tbody></table></div>`
      : '<p class="muted">No leak suspect: memory stayed stable (needs ≥ 16 MB of steady growth or +150 handles).</p>';
  } catch (error) {
    commandError(error);
    const body = $('#modalBody');
    if (body) body.innerHTML = `<p class="muted">${esc(error.message)}</p>`;
  }
};

function startProcAuto() { stopProcAuto(); state.procTimer = setInterval(() => { if (state.tab === 'processes') loadProcesses(); }, 5000); }
function stopProcAuto() { clearInterval(state.procTimer); state.procTimer = null; }

$('#procRefresh').onclick = loadProcesses;
$('#procFilter').oninput = debounce(loadProcesses, 250);
$('#procAuto').onchange = () => { $('#procAuto').checked ? startProcAuto() : stopProcAuto(); };
$('#procWindows').onclick = async () => {
  try {
    const list = await cmd('proc.windows');
    openModal('Windows', `<div class="table-wrap"><table class="table"><thead><tr><th>PID</th><th>Title</th><th>Class</th><th></th></tr></thead><tbody>
      ${list.windows.map((window) => `<tr data-pid="${window.pid}"><td>${window.pid}</td><td class="ellipsis" title="${esc(window.title)}">${esc(window.title)}</td><td>${esc(window.className)}</td>
        <td class="actions">
          <button class="btn small" data-handle="${window.handle}">Activate</button>
          <button class="btn small" data-action="minimize">Min</button>
          <button class="btn small" data-action="maximize">Max</button>
        </td></tr>`).join('')}
    </tbody></table></div>`, [{ label: 'Close', onClick: closeModal }]);
    for (const button of $$('#modalBody [data-handle]')) {
      const row = button.closest('tr');
      row.querySelectorAll('[data-action]').forEach((actionButton) => {
        actionButton.onclick = async () => {
          try {
            await cmd('proc.window', { pid: Number(row.dataset.pid), action: actionButton.dataset.action });
            toast('Window ' + actionButton.dataset.action);
          } catch (error) { commandError(error); }
        };
      });
      button.onclick = async () => {
        try { await cmd('proc.windowActivate', { handle: Number(button.dataset.handle) }); toast('Window activated'); }
        catch (error) { commandError(error); }
      };
    }
  } catch (error) { commandError(error); }
};

// ------------------------------------------------------------------ services
async function loadServices() {
  try {
    const list = await cmd('services.list');
    const filter = $('#svcFilter').value.toLowerCase();
    const services = list.services.filter((service) =>
      !filter || `${service.name} ${service.displayName}`.toLowerCase().includes(filter));
    $('#svcCount').textContent = `${services.length} / ${list.services.length}`;
    $('#svcTable tbody').innerHTML = services.map((service) => `
      <tr>
        <td class="mono">${esc(service.name)}</td>
        <td class="ellipsis" title="${esc(service.displayName)}">${esc(service.displayName)}</td>
        <td><span class="badge ${/running/i.test(service.status) ? 'ok' : /fail/i.test(service.status) ? 'err' : ''}">${esc(service.status)}</span></td>
        <td>${esc(service.startupType)}</td>
        <td class="actions">
          <button class="btn small" data-action="details">Details</button>
          <button class="btn small" data-action="start">Start</button>
          <button class="btn small" data-action="stop">Stop</button>
          <button class="btn small" data-action="restart">Restart</button>
          <button class="btn small danger" data-action="delete">Delete</button>
        </td>
      </tr>`).join('');
    for (const row of $$('#svcTable tbody tr')) {
      const name = $('.mono', row).textContent;
      for (const button of $$('button', row)) {
        button.onclick = async () => {
          if (button.dataset.action === 'details') { serviceDetails(name); return; }
          if (button.dataset.action === 'delete') {
            if (!confirm(`Delete service ${name}?`)) return;
            try { await cmd('services.delete', { name }); toast('Service deleted'); loadServices(); }
            catch (error) { commandError(error); }
            return;
          }

          try { await cmd('services.control', { name, action: button.dataset.action, startupType: null }); toast(`${button.dataset.action} ${name}`); loadServices(); }
          catch (error) { commandError(error); }
        };
      }
    }
  } catch (error) { commandError(error); }
}

async function serviceDetails(name) {
  try {
    const details = await cmd('services.details', { name });
    const kv = [['Name', details.name], ['Display name', details.displayName], ['Binary', details.binaryPath], ['Account', details.account], ['Description', details.description]]
      .map(([key, value]) => `<div><dt>${esc(key)}</dt><dd>${esc(value)}</dd></div>`).join('');
    const control = async (action) => {
      try { await cmd('services.control', { name, action, startupType: null }); closeModal(); loadServices(); } catch (error) { commandError(error); }
    };
    openModal('Service ' + name, `<div class="kv">${kv}</div>`, [
      { label: 'Start', onClick: () => control('start') },
      { label: 'Stop', onClick: () => control('stop') },
      { label: 'Restart', onClick: () => control('restart') },
      { label: 'Close', className: 'primary', onClick: closeModal }
    ]);
  } catch (error) { commandError(error); }
}

$('#svcRefresh').onclick = loadServices;
$('#svcFilter').oninput = debounce(loadServices, 250);
$('#svcCreate').onclick = () => {
  openModal('Create a service', `
    <div class="grid-form">
      <label class="field"><span>Name</span><input class="input" id="svcName" placeholder="my-service" /></label>
      <label class="field"><span>Display name</span><input class="input" id="svcDisplayName" /></label>
      <label class="field"><span>Binary path</span><input class="input mono" id="svcBinary" placeholder="/usr/local/bin/myapp" /></label>
      <label class="field"><span>Startup</span><select class="input" id="svcStartup">
        <option value="Automatic">Automatic</option><option value="Manual">Manual</option><option value="Disabled">Disabled</option>
      </select></label>
    </div>`,
  [
    { label: 'Cancel', onClick: closeModal },
    { label: 'Create', className: 'primary', onClick: async () => {
      try {
        await cmd('services.create', {
          name: $('#svcName').value, displayName: $('#svcDisplayName').value || $('#svcName').value,
          binaryPath: $('#svcBinary').value, startupType: $('#svcStartup').value
        });
        closeModal();
        toast('Service created');
        loadServices();
      } catch (error) { commandError(error); }
    } }
  ]);
};

// ------------------------------------------------------------------ startup / software
let softwareCache = [];

async function loadStartup() {
  try {
    const list = await cmd('startup.list');
    $('#startupCount').textContent = `${list.entries.length} entries`;
    $('#startupTable tbody').innerHTML = list.entries.map((entry) => `
      <tr data-location="${esc(entry.location)}" data-name="${esc(entry.name)}" data-command="${esc(entry.command)}">
        <td>${esc(entry.name)}</td>
        <td class="mono ellipsis" title="${esc(entry.location)}">${esc(entry.location)}</td>
        <td class="mono ellipsis" title="${esc(entry.command)}">${esc(entry.command)}</td>
        <td class="actions"><button class="btn small danger">Remove</button></td>
      </tr>`).join('');
    for (const row of $$('#startupTable tbody tr')) {
      $('.btn', row).onclick = async () => {
        if (!confirm(`Remove the startup entry ${row.dataset.name}?`)) return;
        try {
          await cmd('startup.delete', { location: row.dataset.location, name: row.dataset.name, command: row.dataset.command });
          loadStartup();
        } catch (error) { commandError(error); }
      };
    }
  } catch (error) { commandError(error); }
}

async function loadSoftware() {
  try {
    const list = await cmd('software.list');
    softwareCache = list.entries;
    renderSoftware();
  } catch (error) { commandError(error); }
}

function renderSoftware() {
  const filter = $('#softwareFilter').value.toLowerCase();
  const visible = softwareCache.filter((entry) =>
    !filter || `${entry.name} ${entry.publisher} ${entry.version}`.toLowerCase().includes(filter));
  $('#softwareCount').textContent = `${visible.length} / ${softwareCache.length}`;
  $('#softwareTable tbody').innerHTML = visible.map((entry, index) => `
    <tr data-index="${softwareCache.indexOf(entry)}">
      <td>${esc(entry.name)}</td>
      <td class="mono">${esc(entry.version)}</td>
      <td class="ellipsis">${esc(entry.publisher)}</td>
      <td>${esc(entry.installDate)}</td>
      <td class="actions">${entry.uninstallString ? '<button class="btn small danger">Uninstall</button>' : ''}</td>
    </tr>`).join('');
  for (const row of $$('#softwareTable tbody tr')) {
    const button = $('.btn', row);
    if (!button) continue;
    const entry = softwareCache[Number(row.dataset.index)];
    button.onclick = async () => {
      if (!confirm(`Uninstall ${entry.name}?`)) return;
      try { await cmd('admin.software.uninstall', { command: entry.uninstallString }); toast('Uninstalled'); loadSoftware(); }
      catch (error) { commandError(error); }
    };
  }
}

$('#startupRefresh').onclick = loadStartup;
$('#softwareRefresh').onclick = loadSoftware;
$('#softwareFilter').oninput = debounce(renderSoftware, 200);

// ------------------------------------------------------------------ network
async function loadConnections() {
  try {
    const list = await cmd('net.connections');
    $('#netTable tbody').innerHTML = list.connections.map((connection) => `
      <tr><td>${esc(connection.protocol)}</td><td class="mono">${esc(connection.local)}</td><td class="mono">${esc(connection.remote)}</td>
      <td>${esc(connection.state)}</td><td>${esc(connection.process)} ${connection.pid ? `(${connection.pid})` : ''}</td></tr>`).join('');
  } catch (error) { commandError(error); }
}

$('#netRefresh').onclick = loadConnections;
$('#netPing').onclick = async () => {
  $('#netOutput').textContent = 'Pinging…';
  try { const result = await cmd('net.ping', { host: $('#netHost').value, count: 4 }); $('#netOutput').textContent = result.output; }
  catch (error) { $('#netOutput').textContent = error.message; }
};
$('#netTrace').onclick = async () => {
  $('#netOutput').textContent = 'Tracing…';
  try { const result = await cmd('net.trace', { host: $('#netHost').value }); $('#netOutput').textContent = result.output; }
  catch (error) { $('#netOutput').textContent = error.message; }
};
$('#netResolve').onclick = async () => {
  try { const result = await cmd('net.resolve', { host: $('#netHost').value }); $('#netOutput').textContent = `${result.host}\n` + result.addresses.join('\n'); }
  catch (error) { $('#netOutput').textContent = error.message; }
};
$('#netPortTest').onclick = async () => {
  try {
    const result = await cmd('net.testPort', { host: $('#netHost').value, port: Number($('#netPort').value), timeoutMs: 5000 });
    $('#netOutput').textContent = `${result.host}:${result.port} ${result.reachable ? 'reachable' : 'unreachable'} in ${result.elapsedMs.toFixed(0)} ms${result.error ? ' - ' + result.error : ''}`;
  } catch (error) { $('#netOutput').textContent = error.message; }
};
$('#netRenew').onclick = async () => {
  try { await cmd('admin.network.renew'); toast('DHCP lease renewed'); }
  catch (error) { commandError(error); }
};

// ------------------------------------------------------------------ registry (Windows agents)
const registry = { hive: 'HKLM', path: '' };

function registryPath() {
  const path = $('#regPath').value.trim().replace(/^\\+/, '');
  return path;
}

async function loadRegistry() {
  registry.hive = $('#regHive').value;
  registry.path = registryPath();
  $('#regStatus').textContent = 'Loading…';
  try {
    const key = await cmd('reg.query', { hive: registry.hive, path: registry.path });
    const rows = [];
    for (const sub of key.subKeys || []) {
      rows.push(`<tr data-kind="key" data-name="${esc(sub)}">
        <td class="name-cell"><a href="#" class="entry-name">&#128193; ${esc(sub)}</a></td>
        <td>Key</td><td></td>
        <td class="actions"><button class="btn small danger act-delkey" title="Delete key">&#10005;</button></td>
      </tr>`);
    }
    for (const value of key.values || []) {
      rows.push(`<tr data-kind="value" data-name="${esc(value.name)}">
        <td class="name-cell">${esc(value.name || '(default)')}</td>
        <td>${esc(value.type)}</td>
        <td class="mono ellipsis" title="${esc(value.data)}">${esc((value.data || '').slice(0, 120))}</td>
        <td class="actions">
          <button class="btn small act-editval" title="Edit value">&#9998;</button>
          <button class="btn small danger act-delval" title="Delete value">&#10005;</button>
        </td>
      </tr>`);
    }
    $('#regTable tbody').innerHTML = rows.join('');
    $('#regStatus').textContent = `${(key.subKeys || []).length} keys, ${(key.values || []).length} values - ${registry.hive}\\${registry.path}`;

    for (const row of $$('#regTable tbody tr')) {
      const name = row.dataset.name;
      if (row.dataset.kind === 'key') {
        $('.entry-name', row).onclick = (event) => {
          event.preventDefault();
          $('#regPath').value = registry.path ? `${registry.path}\\${name}` : name;
          loadRegistry();
        };
        $('.act-delkey', row).onclick = async () => {
          if (!confirm(`Delete key ${registry.hive}\\${registry.path}\\${name} and everything under it?`)) return;
          try {
            await cmd('reg.deleteKey', { hive: registry.hive, path: registry.path ? `${registry.path}\\${name}` : name });
            loadRegistry();
          } catch (error) { commandError(error); }
        };
      } else {
        const value = (key.values || []).find((candidate) => candidate.name === name) || { name, type: 'String', data: '' };
        $('.act-editval', row).onclick = () => editRegistryValue(value.name, value.type, value.data);
        $('.act-delval', row).onclick = async () => {
          if (!confirm(`Delete value ${name}?`)) return;
          try { await cmd('reg.deleteValue', { hive: registry.hive, path: registry.path, name }); loadRegistry(); }
          catch (error) { commandError(error); }
        };
      }
    }
  } catch (error) {
    $('#regTable tbody').innerHTML = '';
    $('#regStatus').textContent = error.message;
  }
}

function editRegistryValue(name = '', type = 'String', data = '') {
  const types = ['String', 'ExpandString', 'DWord', 'QWord', 'Binary', 'MultiString'];
  openModal('Registry value', `
    <label class="field"><span>Name (empty = default value)</span><input class="input" id="regValueName" value="${esc(name)}" /></label>
    <label class="field"><span>Type</span><select class="input" id="regValueType">
      ${types.map((candidate) => `<option ${candidate === type ? 'selected' : ''}>${candidate}</option>`).join('')}
    </select></label>
    <label class="field"><span>Data</span><textarea class="input mono" id="regValueData" rows="6">${esc(data)}</textarea></label>`,
  [{ label: 'Cancel', onClick: closeModal },
   { label: 'Save', className: 'primary', onClick: async () => {
     try {
       await cmd('reg.write', {
         hive: registry.hive, path: registry.path,
         name: $('#regValueName').value, type: $('#regValueType').value, data: $('#regValueData').value
       });
       closeModal(); toast('Saved'); loadRegistry();
     } catch (error) { commandError(error); }
   } }]);
}

$('#regGo').onclick = loadRegistry;
$('#regRefresh').onclick = loadRegistry;
$('#regPath').addEventListener('keydown', (event) => { if (event.key === 'Enter') loadRegistry(); });
$('#regHive').onchange = loadRegistry;
$('#regNewKey').onclick = async () => {
  const name = await promptModal('New key', 'Key name');
  if (!name) return;
  try {
    await cmd('reg.createKey', { hive: registry.hive, path: registry.path ? `${registry.path}\\${name}` : name });
    loadRegistry();
  } catch (error) { commandError(error); }
};
$('#regNewValue').onclick = () => editRegistryValue();
$('#regSearchBtn').onclick = async () => {
  const pattern = $('#regSearch').value.trim();
  if (!pattern) return;
  $('#regStatus').textContent = 'Searching…';
  try {
    const result = await cmd('reg.search', { hive: registry.hive, path: registry.path, pattern, maxResults: 300 });
    $('#regTable tbody').innerHTML = result.matches.map((match) => `
      <tr><td class="name-cell">${esc(match.path)}\\${esc(match.name)}</td><td>Match</td>
      <td class="mono ellipsis" title="${esc(match.data)}">${esc((match.data || '').slice(0, 120))}</td><td></td></tr>`).join('');
    $('#regStatus').textContent = `${result.matches.length} matches${result.truncated ? ' (truncated)' : ''} for "${pattern}"`;
  } catch (error) { $('#regStatus').textContent = error.message; }
};

// ------------------------------------------------------------------ agent builder
let buildInfo = null;

$('#buildAgentBtn').onclick = openBuildAgent;

async function openBuildAgent() {
  try {
    const info = buildInfo = await apiJson('/api/deploy-info');
    openModal('Build an agent package', `
      <label class="field"><span>Target OS</span>
        <select class="input" id="buildTarget">
          <option value="linux">Linux</option>
          <option value="windows">Windows</option>
        </select>
      </label>
      <div class="grid-form">
        <label class="field"><span>Client name</span><input class="input" id="buildName" value="${esc(location.hostname)}" /></label>
        <label class="field"><span>Install folder</span><input class="input mono" id="buildDir" value="/opt/argus/agent" /></label>
        <label class="field"><span>Autostart</span><select class="input" id="buildAutostart"></select></label>
        <label class="field"><span>Expires after (days, 0 = never)</span><input class="input" id="buildExpiry" type="number" value="0" min="0" /></label>
        <label class="field"><span>PSK (empty = server PSK)</span><input class="input" id="buildPsk" type="password" placeholder="${info.pskSet ? 'use the server PSK' : 'no PSK on the server'}" /></label>
        <label class="field"><span>Pinned fingerprint</span><input class="input mono" id="buildPin" value="${esc(info.fingerprint)}" /></label>
        <label class="field"><span>Reconnect delay (ms)</span><input class="input" id="buildReconnect" type="number" value="5000" min="500" /></label>
        <label class="field"><span>Process mutex (optional)</span><input class="input mono" id="buildMutex" placeholder="single instance lock" /></label>
        <label class="field"><span>HTTP proxy (optional)</span><input class="input mono" id="buildProxy" placeholder="http://proxy:8080" /></label>
        <label class="field"><span>Install name</span><input class="input mono" id="buildInstallName" placeholder="argus-agent" /></label>
        <label class="field" id="buildStartupNameWrap"><span>Startup name</span><input class="input mono" id="buildStartupName" value="ArgusAgent" /></label>
        <label class="field"><span>Package name</span><input class="input" id="buildOutput" placeholder="Argus.Agent-${esc(location.hostname)}" /></label>
      </div>
      <label class="field"><span>Server addresses (one per line, host:port or [ipv6]:port)</span>
        <textarea class="input mono" id="buildHosts" rows="2">${esc(info.defaultHost)}</textarea></label>
      <label class="inline block"><input type="checkbox" id="buildCert" /> Generate an mTLS certificate for this deployment${info.caAvailable ? ' (signed by the server CA)' : ''}</label>
      <label class="inline block" id="buildKeepaliveWrap"><input type="checkbox" id="buildKeepalive" checked /> Keepalive script</label>
      <label class="inline block" id="buildHiddenWrap"><input type="checkbox" id="buildHidden" /> Set file attributes to hidden</label>
      <label class="inline block"><input type="checkbox" id="buildLog" checked /> Log to file</label>
      <label class="inline block"><input type="checkbox" id="buildGuest" /> Guest mode (read-only commands)</label>
      <label class="inline block" id="buildBinaryWrap"><input type="checkbox" id="buildBinary" checked /> <span id="buildBinaryLabel">Include the agent binary</span></label>
      <p class="muted" id="buildBinaryHint"></p>
      <p class="muted">The package is a ZIP with the agent configuration, install/uninstall scripts and autostart - see the README inside.</p>`,
    [
      { label: 'Cancel', onClick: closeModal },
      { label: 'Build & download', className: 'primary', onClick: buildAgent }
    ]);
    $('#buildTarget').onchange = applyBuildTarget;
    applyBuildTarget();
  } catch (error) { commandError(error); }
}

function applyBuildTarget() {
  const isWindows = $('#buildTarget').value === 'windows';
  $('#buildDir').value = isWindows ? '%LOCALAPPDATA%\\ArgusAgent' : '/opt/argus/agent';
  $('#buildInstallName').value = isWindows ? 'RemoteAdmin.Client.exe' : 'argus-agent';
  $('#buildAutostart').innerHTML = isWindows
    ? '<option value="startup">Startup folder (recommended)</option><option value="run">registry Run key</option><option value="none">none</option>'
    : '<option value="systemd">systemd service</option><option value="cron">cron (@reboot)</option><option value="none">none</option>';
  $('#buildStartupNameWrap').hidden = !isWindows;
  $('#buildHiddenWrap').hidden = !isWindows;

  const available = isWindows ? buildInfo.windowsBinaryAvailable : buildInfo.binaryAvailable;
  const binaryName = isWindows ? buildInfo.windowsBinaryName : buildInfo.binaryName;
  $('#buildBinaryWrap').hidden = !available;
  $('#buildBinary').checked = available;
  $('#buildBinaryLabel').textContent = `Include the agent binary (${binaryName || 'argus-agent'})`;
  $('#buildBinaryHint').textContent = available
    ? ''
    : isWindows
      ? 'No Windows agent binary configured on the server: the package contains the config and install scripts only (start the server with --agent-binary-win PATH).'
      : 'No agent binary found next to the server: the package contains the scripts and configuration only (start the server with --agent-binary PATH).';
}

async function buildAgent() {
  const request = {
    targetOs: $('#buildTarget').value,
    name: $('#buildName').value,
    hosts: $('#buildHosts').value.split('\n').map((line) => line.trim()).filter(Boolean),
    psk: $('#buildPsk').value || null,
    pinnedFingerprint: $('#buildPin').value,
    generateCertificate: $('#buildCert').checked,
    installDirectory: $('#buildDir').value,
    autostart: $('#buildAutostart').value,
    keepalive: $('#buildKeepalive')?.checked ?? false,
    expiresAfterDays: Number($('#buildExpiry').value) || 0,
    guestMode: $('#buildGuest').checked,
    includeBinary: $('#buildBinary')?.checked ?? false,
    outputName: $('#buildOutput').value || null,
    reconnectDelayMs: Number($('#buildReconnect').value) || 5000,
    mutex: $('#buildMutex').value || null,
    proxy: $('#buildProxy').value || null,
    installName: $('#buildInstallName').value || null,
    startupName: $('#buildStartupName')?.value || null,
    hidden: $('#buildHidden')?.checked ?? false,
    logToFile: $('#buildLog').checked
  };
  try {
    const response = await api('/api/build-client', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(request)
    });
    if (!response.ok) {
      const data = await response.json().catch(() => ({}));
      throw new Error(data.error || `Build failed (HTTP ${response.status})`);
    }

    const blob = await response.blob();
    const disposition = response.headers.get('Content-Disposition') || '';
    const match = disposition.match(/filename\*=UTF-8''([^;]+)/i) || disposition.match(/filename="?([^";]+)"?/i);
    const name = match ? decodeURIComponent(match[1]) : 'argus-agent.zip';
    const link = document.createElement('a');
    link.href = URL.createObjectURL(blob);
    link.download = name;
    link.click();
    setTimeout(() => URL.revokeObjectURL(link.href), 5000);
    closeModal();
    toast(`Package ${name} downloaded`);
  } catch (error) { commandError(error); }
}

// ------------------------------------------------------------------ admin
for (const button of $$('.admin-sub')) {
  button.onclick = () => {
    for (const other of $$('.admin-sub')) other.classList.toggle('active', other === button);
    loadAdminPane(button.dataset.sub);
  };
}

function loadAdminPane(pane) {
  for (const section of $$('.admin-pane')) section.hidden = section.id !== `admin-${pane}`;
  const loaders = { users: loadUsers, groups: loadGroups, firewall: loadFirewall, disks: loadDisks, drivers: loadDrivers, devices: loadDevices, updates: loadUpdates, events: loadEvents, tasks: loadTasks, printers: loadPrinters, rdp: loadRdp, pagefile: loadPageFile, restore: () => {}, license: loadLicense, power: loadPower, jobs: loadJobs };
  loaders[pane]?.();
}

// ------------------------------------------------------------------ license
function loadLicense() {
  const output = $('#licenseOutput');
  if (output) output.textContent = 'Choose an action.';
}

$('#licenseShow').onclick = async () => {
  try {
    const license = await cmd('admin.license');
    $('#licenseOutput').textContent = [
      `Product: ${license.productName}`,
      `Edition: ${license.edition}`,
      `Version: ${license.displayVersion} (build ${license.build})`,
      `Owner: ${license.owner}`,
      `Activation status: ${license.licenseStatus}`,
      `Partial key: ${license.partialKey || '-'}`
    ].join('\n');
  } catch (error) { commandError(error); }
};

$('#licenseKeyShow').onclick = async () => {
  if (!confirm('Show the product key of the target?')) return;
  try {
    const key = await cmd('admin.productKey');
    $('#licenseOutput').textContent = key.key || '(no key reported)';
  } catch (error) { commandError(error); }
};

$('#licenseKeySet').onclick = async () => {
  const key = await promptModal('Set product key', 'New product key (25 characters)');
  if (!key) return;
  if (!confirm('Install this product key on the target? Windows validates it; activation may need to run again afterwards.')) return;
  try {
    const result = await cmd('admin.productKeySet', { key });
    $('#licenseOutput').textContent = `${result.output || '(no output)'}\n\nExit code: ${result.exitCode}`;
  } catch (error) { commandError(error); }
};

$('#licenseKeyClear').onclick = async () => {
  if (!confirm('Remove the stored product key? The machine loses activation until a new key is installed.')) return;
  try {
    const result = await cmd('admin.productKeyClear');
    $('#licenseOutput').textContent = `${result.output || '(no output)'}\n\nExit code: ${result.exitCode}`;
  } catch (error) { commandError(error); }
};

$('#licenseKeySave').onclick = async () => {
  try {
    const key = await cmd('admin.productKey');
    const blob = new Blob([`${key.key || ''}\n`], { type: 'text/plain' });
    const link = document.createElement('a');
    link.href = URL.createObjectURL(blob);
    link.download = 'product-key.txt';
    link.click();
    setTimeout(() => URL.revokeObjectURL(link.href), 5000);
  } catch (error) { commandError(error); }
};

// ------------------------------------------------------------------ power
async function loadPower() {
  try {
    const power = await cmd('admin.battery');
    $('#powerSummary').textContent = power.acOnline === null
      ? 'AC line: unknown'
      : power.acOnline ? 'AC line: online' : 'AC line: on battery';
    $('#powerTable tbody').innerHTML = power.devices.map((device) => `<tr>
      <td>${esc(device.name)}</td><td>${esc(device.kind || 'battery')}</td><td>${esc(device.status)}</td>
      <td>${device.chargePercent} %</td><td>${device.estimatedMinutes > 0 ? device.estimatedMinutes + ' min' : 'n/a'}</td>
      <td>${esc(device.chemistry || '-')}</td><td>${device.designVoltageMv > 0 ? device.designVoltageMv + ' mV' : '-'}</td></tr>`).join('');
    const notes = [];
    if (power.powerSupplyState) notes.push('Power supply (firmware): ' + power.powerSupplyState);
    for (const ups of power.upsDevices || []) notes.push('UPS: ' + ups);
    if (power.cmosBattery) notes.push(power.cmosBattery);
    $('#powerNotes').textContent = notes.join('\n');
  } catch (error) { commandError(error); }
}
$('#powerRefresh').onclick = loadPower;

async function loadUsers() {
  try {
    const list = await cmd('admin.users.list');
    $('#usersTable tbody').innerHTML = list.users.map((user) => `
      <tr data-name="${esc(user.name)}" data-admin="${user.isAdmin}">
        <td class="mono">${esc(user.name)}</td>
        <td class="ellipsis">${esc(user.description)}</td>
        <td>${user.isAdmin ? '<span class="badge ok">admin</span>' : ''}</td>
        <td>${user.enabled ? '<span class="badge ok">yes</span>' : '<span class="badge err">locked</span>'}</td>
        <td class="actions">
          <button class="btn small" data-action="password">Password</button>
          <button class="btn small" data-action="admin">${user.isAdmin ? 'Revoke admin' : 'Make admin'}</button>
          <button class="btn small" data-action="active">${user.enabled ? 'Lock' : 'Unlock'}</button>
          <button class="btn small danger" data-action="delete">Delete</button>
        </td>
      </tr>`).join('');
    for (const row of $$('#usersTable tbody tr')) {
      const name = row.dataset.name;
      const isAdmin = row.dataset.admin === 'true';
      for (const button of $$('button', row)) {
        button.onclick = async () => {
          try {
            switch (button.dataset.action) {
              case 'password': {
                const password = await promptModal(`Password for ${name}`, 'New password');
                if (!password) return;
                await cmd('admin.users.password', { name, password });
                break;
              }
              case 'admin':
                await cmd('admin.users.admin', { name, isAdmin: !isAdmin });
                break;
              case 'active':
                await cmd('admin.users.active', { name, active: !row.querySelector('.badge.ok') });
                break;
              case 'delete':
                if (!confirm(`Delete user ${name} and their home folder?`)) return;
                await cmd('admin.users.delete', { name });
                break;
            }
            toast('Done');
            loadUsers();
          } catch (error) { commandError(error); }
        };
      }
    }
  } catch (error) { commandError(error); }
}

$('#usersRefresh').onclick = loadUsers;
$('#usersCreate').onclick = async () => {
  const name = await promptModal('Create user', 'User name');
  if (!name) return;
  const password = await promptModal('Create user', 'Initial password');
  if (!password) return;
  try { await cmd('admin.users.create', { name, password }); loadUsers(); } catch (error) { commandError(error); }
};

async function loadFirewall() {
  try {
    const [state, rules] = await Promise.all([cmd('admin.firewall.state'), cmd('admin.firewall.rules')]);
    $('#fwTable tbody').innerHTML = rules.rules.map((rule) => `
      <tr><td class="mono">${esc(rule.name)}</td><td>${esc(rule.action)}</td>
      <td class="actions"><button class="btn small danger" data-name="${esc(rule.name)}">Remove</button></td></tr>`).join('');
    $('#fwEnable').classList.toggle('primary', !state.public);
    for (const button of $$('#fwTable .btn.danger')) {
      button.onclick = async () => {
        try { await cmd('admin.firewall.ruleSet', { name: button.dataset.name, enabled: false }); loadFirewall(); } catch (error) { commandError(error); }
      };
    }
    toast(`Firewall: ${state.public ? 'active' : 'inactive'}`);
  } catch (error) { commandError(error); }
}

$('#fwRefresh').onclick = loadFirewall;
$('#fwEnable').onclick = async () => { try { await cmd('admin.firewall.set', { domain: true, private: true, public: true }); loadFirewall(); } catch (error) { commandError(error); } };
$('#fwDisable').onclick = async () => { try { await cmd('admin.firewall.set', { domain: false, private: false, public: false }); loadFirewall(); } catch (error) { commandError(error); } };

async function loadDisks() {
  try {
    const [disks, volumes] = await Promise.all([cmd('admin.disks.list'), cmd('admin.volumes.list')]);
    $('#disksTable tbody').innerHTML = disks.disks.map((disk) => `
      <tr><td class="mono">${esc(disk.status)}</td><td>${esc(disk.model)}</td><td>${esc(disk.mediaType)}</td><td>${fmtBytes(disk.sizeBytes)}</td><td>${disk.partitions}</td></tr>`).join('');
    $('#volumesTable tbody').innerHTML = volumes.volumes.map((volume) => `
      <tr><td class="mono">${esc(volume.volumePath)}</td><td class="mono">${esc((volume.mountPoints || []).join(', '))}</td></tr>`).join('');
  } catch (error) { commandError(error); }
}

$('#disksRefresh').onclick = loadDisks;
$('#disksSpeed').onclick = async () => {
  toast('Running disk speed test…');
  try {
    const result = await cmd('admin.disks.speed');
    toast(`Write ${result.writeMbps} MB/s · Read ${result.readMbps} MB/s (${fmtBytes(result.bytes)})`);
  } catch (error) { commandError(error); }
};

async function loadUpdates() {
  try {
    const list = await cmd('admin.updates.list');
    $('#updatesTable tbody').innerHTML = list.updates.map((update) => `
      <tr><td class="mono">${esc(update.title)}</td><td>${update.sizeBytes ? fmtBytes(update.sizeBytes) : ''}</td></tr>`).join('');
  } catch (error) { commandError(error); }
}

$('#updatesRefresh').onclick = loadUpdates;
$('#updatesHistory').onclick = async () => {
  try {
    const history = await cmd('admin.updates.history');
    $('#updatesTable tbody').innerHTML = history.updates.map((update) => `
      <tr><td class="mono">${esc(update.id)}</td><td>${esc(update.description)} ${esc(update.installedOn)}</td></tr>`).join('');
  } catch (error) { commandError(error); }
};

async function loadEvents() {
  $('#eventsOutput').textContent = 'Loading…';
  try {
    const log = await cmd('admin.events.list', {
      log: $('#eventsUnit').value || 'System',
      count: Number($('#eventsCount').value) || 200,
      recentErrors: $('#eventsErrors').checked
    });
    $('#eventsOutput').textContent = (log.entries || [])
      .map((entry) => `${entry.time} ${entry.level} ${entry.source}: ${entry.message}`).join('\n');
  } catch (error) { $('#eventsOutput').textContent = error.message; }
}

$('#eventsRefresh').onclick = loadEvents;
$('#eventsExport').onclick = () => {
  const blob = new Blob([$('#eventsOutput').textContent], { type: 'text/plain' });
  const link = document.createElement('a');
  link.href = URL.createObjectURL(blob);
  link.download = 'journal.txt';
  link.click();
};

async function loadGroups() {
  try {
    const list = await cmd('admin.groups.list');
    $('#groupsTable tbody').innerHTML = list.groups.map((group) => `
      <tr data-name="${esc(group.name)}">
        <td class="mono">${esc(group.name)}</td>
        <td class="ellipsis">${esc(group.description)}</td>
        <td class="ellipsis">${esc((group.members || []).join(', '))}</td>
        <td class="actions"><button class="btn small" data-action="add">Add member…</button></td>
      </tr>`).join('');
    for (const row of $$('#groupsTable tbody tr')) {
      const name = row.dataset.name;
      $('.btn', row).onclick = async () => {
        const account = await promptModal(`Add a member to ${name}`, 'User name');
        if (!account) return;
        try { await cmd('admin.groups.member', { group: name, account, add: true }); toast('Member added'); loadGroups(); }
        catch (error) { commandError(error); }
      };
    }
  } catch (error) { commandError(error); }
}

async function loadDrivers() {
  try {
    const list = await cmd('admin.drivers.list');
    $('#driversTable tbody').innerHTML = list.drivers.map((driver) => `
      <tr data-name="${esc(driver.name)}">
        <td class="mono">${esc(driver.name)}</td>
        <td>${esc(driver.displayName)}</td>
        <td>${esc(driver.startMode)}</td>
        <td class="ellipsis" title="${esc(driver.imagePath)}">${esc(driver.imagePath)}</td>
        <td class="actions"><button class="btn small" data-action="toggle">${/boot|system|auto|running|loaded/i.test(driver.startMode) ? 'Disable' : 'Enable'}</button></td>
      </tr>`).join('');
    for (const row of $$('#driversTable tbody tr')) {
      const name = row.dataset.name;
      const button = $('.btn', row);
      const enabled = button.textContent === 'Disable';
      button.onclick = async () => {
        try { await cmd('admin.driver.set', { name, enabled: !enabled }); toast('Driver updated'); loadDrivers(); }
        catch (error) { commandError(error); }
      };
    }
  } catch (error) { commandError(error); }
}

async function loadDevices() {
  try {
    const list = await cmd('admin.devices.list');
    $('#devicesTable tbody').innerHTML = list.devices.map((device) => `
      <tr><td class="ellipsis" title="${esc(device.deviceId)}">${esc(device.name)}</td><td>${esc(device.manufacturer)}</td>
      <td>${esc(device.status)}</td><td>${esc(device.class)}</td></tr>`).join('');
  } catch (error) { commandError(error); }
}

$('#groupsRefresh').onclick = loadGroups;
$('#driversRefresh').onclick = loadDrivers;
$('#devicesRefresh').onclick = loadDevices;

async function loadPrinters() {
  try {
    const list = await cmd('admin.printers.list');
    $('#printersTable tbody').innerHTML = list.printers.map((printer) => `
      <tr><td>${esc(printer.name)}</td><td>${esc(printer.driver)}</td><td>${esc(printer.port)}</td><td>${esc(printer.shareName)}</td>
      <td class="actions"><button class="btn small" data-name="${esc(printer.name)}">Set default</button></td></tr>`).join('');
    for (const button of $$('#printersTable .btn')) {
      button.onclick = async () => {
        try { await cmd('admin.printers.default', { name: button.dataset.name }); toast('Default printer set'); }
        catch (error) { commandError(error); }
      };
    }
  } catch (error) { commandError(error); }
}

async function loadPrintQueue() {
  try {
    const queue = await cmd('admin.printers.queue');
    $('#printQueueTable tbody').innerHTML = queue.jobs.map((job) => `
      <tr><td>${job.id}</td><td>${esc(job.document)}</td><td>${esc(job.owner)}</td><td>${esc(job.status)}</td>
      <td class="actions"><button class="btn small danger" data-id="${job.id}">Cancel</button></td></tr>`).join('');
    for (const button of $$('#printQueueTable .btn')) {
      button.onclick = async () => {
        try { await cmd('admin.printers.cancel', { id: Number(button.dataset.id) }); loadPrintQueue(); }
        catch (error) { commandError(error); }
      };
    }
  } catch (error) { commandError(error); }
}

async function loadRdp() {
  try {
    const status = await cmd('admin.rdp.state');
    $('#rdpState').textContent = status.enabled ? 'RDP is enabled' : 'RDP is disabled';
  } catch (error) { commandError(error); }
}

$('#printersRefresh').onclick = loadPrinters;
$('#printQueueRefresh').onclick = loadPrintQueue;
$('#rdpRefresh').onclick = loadRdp;
$('#rdpEnable').onclick = async () => { try { await cmd('admin.rdp.set', { enabled: true }); loadRdp(); } catch (error) { commandError(error); } };
$('#rdpDisable').onclick = async () => { try { await cmd('admin.rdp.set', { enabled: false }); loadRdp(); } catch (error) { commandError(error); } };

// ------------------------------------------------------------------ admin: swap / restore / jobs
async function loadPageFile() {
  try {
    const list = await cmd('admin.pagefile.list');
    $('#pagefileTable tbody').innerHTML = list.entries.map((entry) =>
      `<tr><td class="mono">${esc(entry.path)}</td><td>${entry.initialMb}</td><td>${entry.maxMb}</td></tr>`).join('');
  } catch (error) { commandError(error); }
}

$('#pagefileRefresh').onclick = loadPageFile;
$('#pagefileSet').onclick = async () => {
  const path = $('#pagefilePath').value.trim();
  const size = Number($('#pagefileSize').value);
  if (!path || !size) { toast('A path and a size in MB are required', 'error'); return; }
  if (!confirm(`Create or resize the swap file ${path} (${size} MB) on the target?`)) return;
  try { await cmd('admin.pagefile.set', { path, initialMb: size, maxMb: size }); toast('Swap configuration applied'); loadPageFile(); }
  catch (error) { commandError(error); }
};

$('#restoreCreate').onclick = async () => {
  const description = $('#restoreDescription').value.trim() || 'Argus snapshot';
  if (!confirm(`Create a restore point "${description}" on the target?`)) return;
  try { await cmd('admin.restore.create', { description }); toast('Restore point created'); }
  catch (error) { commandError(error); }
};

async function loadJobs() {
  try {
    const list = await cmd('admin.job.list');
    $('#jobsTable tbody').innerHTML = list.jobs.map((job) => `
      <tr data-id="${job.id}">
        <td>${job.id}</td><td>${job.pid}</td>
        <td class="ellipsis" title="${esc(job.command)}">${esc(job.command)}</td>
        <td>${job.running ? '<span class="badge ok">running</span>' : '<span class="badge">stopped</span>'}</td>
        <td class="actions">
          <button class="btn small" data-action="output">Output</button>
          <button class="btn small danger" data-action="stop">Stop</button>
        </td>
      </tr>`).join('');
    for (const row of $$('#jobsTable tbody tr')) {
      const id = Number(row.dataset.id);
      for (const button of $$('button', row)) {
        button.onclick = async () => {
          try {
            if (button.dataset.action === 'output') {
              const result = await cmd('admin.job.output', { id });
              $('#jobsOutput').textContent = result.output + (result.running ? '\n[running]' : '\n[finished]');
            } else {
              await cmd('admin.job.stop', { id });
              loadJobs();
            }
          } catch (error) { commandError(error); }
        };
      }
    }
  } catch (error) { commandError(error); }
}

$('#jobsRefresh').onclick = loadJobs;
$('#jobsStart').onclick = async () => {
  const command = $('#jobsCommand').value.trim();
  if (!command) return;
  try {
    await cmd('admin.job.start', { command, shellType: 'bash' });
    $('#jobsCommand').value = '';
    loadJobs();
  } catch (error) { commandError(error); }
};

async function loadTasks() {
  try {
    const list = await cmd('admin.tasks.list');
    $('#tasksTable tbody').innerHTML = list.tasks.map((task) => `
      <tr data-name="${esc(task.name)}">
        <td class="mono ellipsis" title="${esc(task.name)}">${esc(task.name)}</td>
        <td>${esc(task.status)}</td>
        <td>${esc(task.runAs)}</td>
        <td class="ellipsis" title="${esc(task.action)}">${esc(task.action)}</td>
        <td class="actions"><button class="btn small danger">Delete</button></td>
      </tr>`).join('');
    for (const row of $$('#tasksTable tbody tr')) {
      const name = row.dataset.name;
      $('.btn', row).onclick = async () => {
        if (!confirm(`Delete task ${name}?`)) return;
        try { await cmd('admin.tasks.delete', { name }); loadTasks(); } catch (error) { commandError(error); }
      };
    }
  } catch (error) { commandError(error); }
}

$('#tasksRefresh').onclick = loadTasks;$('#tasksCreate').onclick = () => {
  openModal('Create a scheduled task', `
    <div class="grid-form">
      <label class="field"><span>Name</span><input class="input" id="taskName" /></label>
      <label class="field"><span>Schedule</span><select class="input" id="taskSchedule">
        <option value="daily">daily</option><option value="hourly">hourly</option>
        <option value="weekly">weekly</option><option value="monthly">monthly</option>
        <option value="boot">at boot</option>
      </select></label>
      <label class="field"><span>Time (HH:mm)</span><input class="input" id="taskTime" value="03:00" /></label>
      <label class="field"><span>Command</span><input class="input mono" id="taskCommand" placeholder="/usr/local/bin/backup.sh" /></label>
    </div>`,
  [
    { label: 'Cancel', onClick: closeModal },
    { label: 'Create', className: 'primary', onClick: async () => {
      try {
        await cmd('admin.tasks.create', {
          name: $('#taskName').value, command: $('#taskCommand').value,
          schedule: $('#taskSchedule').value, time: $('#taskTime').value, runAsSystem: false
        });
        closeModal();
        toast('Task created');
        loadTasks();
      } catch (error) { commandError(error); }
    } }
  ]);
};

$('#adminConsoleInput').addEventListener('keydown', async (event) => {
  if (event.key !== 'Enter') return;
  const command = $('#adminConsoleInput').value;
  $('#adminConsoleInput').value = '';
  const output = $('#adminConsoleOutput');
  output.textContent += `# ${command}\n`;
  try {
    const result = await cmd('admin.shell', { command });
    output.textContent += result.output + `\n[exit ${result.exitCode}]\n`;
  } catch (error) {
    output.textContent += error.message + '\n';
  }
  output.scrollTop = output.scrollHeight;
});

// ------------------------------------------------------------------ server panel
$('#serverBtn').onclick = async () => {
  try {
    const [server, audit] = await Promise.all([apiJson('/api/server'), apiJson('/api/audit?count=80')]);
    openModal('Server', `
      <div class="kv">
        <div><dt>Name</dt><dd>${esc(server.name)}</dd></div>
        <div><dt>Version</dt><dd>${esc(server.version)}</dd></div>
        <div><dt>Agent port</dt><dd>${server.agentPort}</dd></div>
        <div><dt>Web port</dt><dd>${server.webPort}</dd></div>
        <div><dt>PSK</dt><dd>${server.pskSet ? 'set' : 'not set'}</dd></div>
        <div><dt>mTLS</dt><dd>${server.mtls ? 'on' : 'off'}</dd></div>
        <div><dt>Agents</dt><dd>${server.connectedAgents}</dd></div>
      </div>
      <h3>Certificate fingerprint</h3>
      <p class="mono small-text">${esc(server.fingerprint)}</p>
      <h3>Audit log (last entries)</h3>
      <pre class="console small">${esc((audit.entries || []).join('\n'))}</pre>
      <h3>Two-factor authentication</h3>
      <div class="row wrap" id="totpSection">
        <span class="muted">Loading…</span>
      </div>
      <h3>Server settings</h3>
      <div class="grid-form">
        <label class="field"><span>PSK for the agents</span><input class="input" id="settingPsk" placeholder="(unchanged)" /></label>
        <label class="field"><span>New access key (min 12 chars)</span>
          <div class="row"><input class="input" id="settingKey" placeholder="(unchanged)" /><button class="btn" id="settingKeyGenerate">Generate</button><span id="settingKeyStrength"></span></div>
        </label>
        <label class="field"><span>Current access key</span><input class="input" id="settingCurrentKey" type="password" /></label>
        <label class="field"><span>Session hours</span><input class="input" id="settingSessionHours" type="number" min="1" max="720" /></label>
        <label class="field"><span>Syslog server</span><input class="input" id="settingSyslog" placeholder="host or host:port" /></label>
      </div>
      <label class="inline block"><input type="checkbox" id="settingReadOnly" /> Read-only role (blocks every action)</label>
      <button class="btn primary" id="settingsSave">Save settings</button>`,
    [
      { label: 'Export', onClick: () => {
        const blob = new Blob([(audit.entries || []).join('\n')], { type: 'text/plain' });
        const link = document.createElement('a');
        link.href = URL.createObjectURL(blob);
        link.download = 'argus-audit.log';
        link.click();
        setTimeout(() => URL.revokeObjectURL(link.href), 5000);
      } },
      { label: 'Verify chain', onClick: async () => {
        try {
          const result = await apiJson('/api/audit/verify');
          toast(result.ok ? result.message : 'Audit broken: ' + result.message, result.ok ? 'info' : 'error');
        } catch (error) { commandError(error); }
      } },
      { label: 'Close', onClick: closeModal }
    ]);
    loadTotpSection();
    loadSettingsSection();
  } catch (error) { commandError(error); }
};

async function loadSettingsSection() {
  if (!$('#settingSessionHours')) return;
  try {
    const settings = await apiJson('/api/settings');
    $('#settingSessionHours').value = settings.sessionHours;
    $('#settingSyslog').value = settings.syslogServer || '';
    $('#settingReadOnly').checked = settings.readOnly;
    $('#settingPsk').placeholder = settings.pskSet ? '(a PSK is set - type to replace)' : '(no PSK)';
    $('#settingKeyGenerate').onclick = () => {
      const alphabet = 'ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789';
      const bytes = crypto.getRandomValues(new Uint8Array(24));
      $('#settingKey').value = Array.from(bytes, (byte) => alphabet[byte % alphabet.length]).join('');
      updateKeyStrength();
    };
    const updateKeyStrength = () => {
      const key = $('#settingKey').value;
      const hint = $('#settingKeyStrength');
      if (!hint) return;
      if (!key) { hint.textContent = ''; hint.className = ''; return; }
      const score = [
        key.length >= 8, key.length >= 12,
        /[a-z]/.test(key) && /[A-Z]/.test(key),
        /\d/.test(key), /[^A-Za-z0-9]/.test(key)
      ].filter(Boolean).length;
      hint.textContent = score >= 4 ? 'Strong' : score >= 2 ? 'Fair' : 'Weak';
      hint.className = 'badge ' + (score >= 4 ? 'ok' : score >= 2 ? 'warn' : 'err');
    };
    $('#settingKey').oninput = updateKeyStrength;
    updateKeyStrength();
    $('#settingsSave').onclick = async () => {
      try {
        const result = await apiJson('/api/settings', {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({
            psk: $('#settingPsk').value || null,
            accessKey: $('#settingKey').value || null,
            currentKey: $('#settingCurrentKey').value || null,
            readOnly: $('#settingReadOnly').checked,
            sessionHours: Number($('#settingSessionHours').value) || null,
            syslogServer: $('#settingSyslog').value
          })
        });
        if (!result.ok) throw new Error(result.error || 'Save failed');
        toast('Settings saved');
        $('#readOnlyBadge').hidden = !$('#settingReadOnly').checked;
        if (result.changed.includes('accessKey')) {
          toast('Access key changed - sign in again');
          setTimeout(() => location.reload(), 1500);
        } else {
          $('#settingPsk').value = '';
          $('#settingKey').value = '';
          $('#settingCurrentKey').value = '';
        }
      } catch (error) { commandError(error); }
    };
  } catch (error) { commandError(error); }
}

async function loadTotpSection() {
  const section = $('#totpSection');
  if (!section) return;
  try {
    const status = await apiJson('/api/totp/status');
    section.innerHTML = status.enabled
      ? '<span class="badge ok">2FA enabled</span><button class="btn small" id="totpDisable">Disable</button>'
      : '<span class="badge">2FA off</span><button class="btn small primary" id="totpEnable">Enable 2FA</button>';
    if (status.enabled) {
      $('#totpDisable').onclick = async () => {
        if (!confirm('Disable two-factor authentication?')) return;
        try {
          let result = await apiJson('/api/totp/disable', { method: 'POST' });
          if (!result.ok && result.sudoRequired && await requestSudo()) {
            result = await apiJson('/api/totp/disable', { method: 'POST' });
          }
          if (!result.ok) throw new Error(result.error || 'Disable failed');
          toast('2FA disabled');
          loadTotpSection();
        } catch (error) { commandError(error); }
      };
    } else {
      $('#totpEnable').onclick = async () => {
        const result = await apiJson('/api/totp/generate', { method: 'POST' });
        openModal('Two-factor authentication', `
          <p>Add this secret to your authenticator app (Google Authenticator, Aegis, 1Password…):</p>
          <p class="mono small-text" id="totpSecret">${esc(result.secret)}</p>
          <p class="muted small-text">otpauth URL:</p>
          <p class="mono small-text">${esc(result.url)}</p>
          <p class="muted">It is requested at the next sign-in. Keep a backup of the secret.</p>`,
        [
          { label: 'Copy secret', onClick: () => { navigator.clipboard?.writeText(result.secret); toast('Secret copied'); } },
          { label: 'Done', className: 'primary', onClick: () => { closeModal(); loadTotpSection(); } }
        ]);
      };
    }
  } catch (error) { section.innerHTML = '<span class="muted">' + esc(error.message) + '</span>'; }
}

window.addEventListener('resize', () => applyScreenZoom());

// ------------------------------------------------------------------ screens wall
let wallSockets = [];
let modalCleanup = null;

function stopWallSockets() {
  for (const socket of wallSockets) {
    try {
      socket.send(JSON.stringify({ type: 'screen.stop' }));
      socket.close();
    } catch { /* already closed */ }
  }

  wallSockets = [];
}

async function openScreensWall() {
  if (!state.machines.length) { toast('No machine connected', 'error'); return; }
  openModal('Screens wall', `<div class="screens-wall">${state.machines.map((machine) => `
    <figure class="wall-tile" data-id="${esc(machine.id)}">
      <canvas width="320" height="180"></canvas>
      <figcaption>${esc(machine.name)}</figcaption>
    </figure>`).join('')}</div>`,
  [{ label: 'Close', onClick: closeModal }]);
  modalCleanup = stopWallSockets;

  for (const machine of state.machines) {
    const canvas = document.querySelector(`.wall-tile[data-id="${machine.id}"] canvas`);
    const protocol = location.protocol === 'https:' ? 'wss:' : 'ws:';
    const socket = new WebSocket(`${protocol}//${location.host}/ws/machines/${machine.id}`);
    socket.binaryType = 'arraybuffer';
    socket.onopen = () => socket.send(JSON.stringify({
      type: 'screen.start',
      payload: { monitor: 0, maxWidth: 480, quality: 35, fps: 2, codec: 'jpeg' }
    }));
    socket.onmessage = async (event) => {
      if (typeof event.data === 'string') return;
      const view = new DataView(event.data);
      if (view.getInt32(0) !== 1) return;
      try {
        const bitmap = await createImageBitmap(new Blob([event.data.slice(4)]));
        if (canvas.width !== bitmap.width || canvas.height !== bitmap.height) {
          canvas.width = bitmap.width;
          canvas.height = bitmap.height;
        }
        canvas.getContext('2d').drawImage(bitmap, 0, 0);
        bitmap.close();
      } catch { /* incomplete frame */ }
    };
    wallSockets.push(socket);
  }
}

$('#screensWallBtn').onclick = openScreensWall;

// ------------------------------------------------------------------ command palette (Ctrl+K)
const paletteActions = () => {
  const actions = [
    { label: 'Refresh machines', run: loadMachines },
    { label: 'Build agent package…', run: () => $('#buildAgentBtn').click() },
    { label: 'Toggle theme', run: () => $('#themeBtn').click() },
    { label: 'Server info / audit', run: () => $('#serverBtn').click() },
    { label: 'Back to machines', run: () => { if (state.current) $('#backBtn').click(); } }
  ];
  if (state.current) {
    for (const tab of ['overview', 'screen', 'files', 'shell', 'processes', 'services', 'startup', 'software', 'network', 'registry', 'admin']) {
      actions.push({ label: `${state.current.name}: ${tab} tab`, run: () => selectTab(tab) });
    }
  }

  for (const machine of state.machines) {
    actions.push({ label: `Open ${machine.name}`, run: () => openMachine(machine.id) });
  }

  return actions;
};

let paletteIndex = 0;
let paletteMatches = [];

function openPalette() {
  $('#palette').hidden = false;
  const input = $('#paletteInput');
  input.value = '';
  input.focus();
  renderPalette();
}

function closePalette() { $('#palette').hidden = true; }

function renderPalette() {
  const query = $('#paletteInput').value.toLowerCase();
  paletteMatches = paletteActions().filter((action) => action.label.toLowerCase().includes(query)).slice(0, 12);
  paletteIndex = Math.min(paletteIndex, Math.max(0, paletteMatches.length - 1));
  $('#paletteList').innerHTML = paletteMatches.map((action, index) =>
    `<div class="palette-item ${index === paletteIndex ? 'active' : ''}" data-index="${index}">${esc(action.label)}</div>`).join('');
  for (const item of $$('#paletteList .palette-item')) {
    item.onclick = () => runPaletteItem(Number(item.dataset.index));
  }
}

function runPaletteItem(index) {
  const action = paletteMatches[index];
  closePalette();
  action?.run();
}

document.addEventListener('keydown', (event) => {
  if (event.key === 'Escape') {
    if (!$('#palette').hidden) { closePalette(); return; }
    if (!$('#modal').hidden) { closeModal(); }
    return;
  }

  if ((event.ctrlKey || event.metaKey) && event.key.toLowerCase() === 'k') {
    event.preventDefault();
    $('#palette').hidden ? openPalette() : closePalette();
    return;
  }

  if ($('#palette').hidden) return;
  if (event.key === 'Escape') closePalette();
  else if (event.key === 'ArrowDown') { paletteIndex++; renderPalette(); event.preventDefault(); }
  else if (event.key === 'ArrowUp') { paletteIndex = Math.max(0, paletteIndex - 1); renderPalette(); event.preventDefault(); }
  else if (event.key === 'Enter') runPaletteItem(paletteIndex);
});

$('#paletteInput').addEventListener('input', () => { paletteIndex = 0; renderPalette(); });
$('#palette').addEventListener('click', (event) => { if (event.target === $('#palette')) closePalette(); });

// ------------------------------------------------------------------ language (EN/FR)
// The UI is translated by matching exact English labels: static HTML and rendered
// templates are both handled (a MutationObserver translates new nodes).
// Switching language reloads the page, so nothing has to be translated back.
const FRENCH = {
  // navigation
  'Overview': 'Vue d\'ensemble', 'Screen': 'Écran', 'Files': 'Fichiers', 'Shell': 'Terminal',
  'Processes': 'Processus', 'Services': 'Services', 'Startup': 'Démarrage', 'Software': 'Logiciels',
  'Network': 'Réseau', 'Registry': 'Registre', 'Admin': 'Admin',
  // machines page
  'Machines': 'Machines', 'Refresh': 'Rafraîchir', 'Favorites': 'Favoris', 'Build agent…': 'Créer un agent…',
  'Open': 'Ouvrir', 'No agent connected.': 'Aucun agent connecté.', 'Tags / notes': 'Tags / notes',
  // common buttons
  'Start': 'Démarrer', 'Stop': 'Arrêter', 'Screenshot': 'Capture', 'Fullscreen': 'Plein écran',
  'Record': 'Enregistrer', 'PC sound': 'Son PC', 'Microphone': 'Microphone', 'Control': 'Contrôle',
  'Up': 'Parent', 'Go': 'Aller', 'New folder': 'Nouveau dossier', 'Upload…': 'Envoyer…',
  'Download folder (ZIP)': 'Dossier en ZIP', 'Mount (WebDAV)': 'Monter (WebDAV)', 'Unmount': 'Démonter',
  'Search': 'Rechercher', 'Send': 'Envoyer', 'Windows…': 'Fenêtres…', 'Create service…': 'Créer un service…',
  'Leaks…': 'Fuites…', 'Memory leaks': 'Fuites mémoire', 'Samples': 'Échantillons',
  'Growth': 'Croissance', 'Per sample': 'Par échantillon', 'Handles Δ': 'Handles Δ',
  'License': 'Licence', 'Show license': 'Voir la licence', 'Show product key': 'Voir la clé produit',
  'Set key…': 'Définir la clé…', 'Remove key…': 'Supprimer la clé…', 'Save key…': 'Enregistrer la clé…',
  'Set product key': 'Définir la clé produit',
  'Power': 'Alimentation', 'Kind': 'Type', 'Charge': 'Charge', 'Time left': 'Autonomie',
  'Chemistry': 'Chimie', 'Voltage': 'Tension', 'PDF report': 'Rapport PDF',
  'Filter: tag:web, online:yes, or « windows hors ligne »…': 'Filtrer : tag:web, online:yes, ou « windows hors ligne »…',
  'Details': 'Détails', 'Kill': 'Tuer', 'Prio': 'Prio', 'Susp': 'Susp', 'Restart': 'Redémarrer',
  'Clear': 'Effacer', 'Download selected': 'Télécharger la sélection', 'Delete selected': 'Supprimer la sélection',
  'Ctrl+C': 'Ctrl+C', 'Ctrl+V': 'Ctrl+V', 'Ctrl+Z': 'Ctrl+Z', 'Alt+Tab': 'Alt+Tab',
  'Esc': 'Échap', 'Tab': 'Tab', 'Entrée': 'Entrée', 'Home': 'Début', 'End': 'Fin',
  'PgUp': 'Page préc.', 'PgDn': 'Page suiv.', 'Suppr': 'Suppr', 'Maj': 'Maj',
  // screen
  'Monitor': 'Moniteur', 'Quality': 'Qualité', 'FPS': 'IPS', 'Width': 'Largeur', 'Zoom': 'Zoom',
  'Fit': 'Ajuster', 'Stretch': 'Étirer', 'All': 'Tous',
  'Press Start to stream the screen.': 'Appuyez sur Démarrer pour diffuser l\'écran.',
  'Type here - sent to the remote machine on Enter': 'Tapez ici - envoyé à la machine distante avec Entrée',
  // tables
  'Name': 'Nom', 'Size': 'Taille', 'Modified': 'Modifié', 'Type': 'Type', 'Data': 'Données',
  'Memory': 'Mémoire', 'Title': 'Titre', 'Service': 'Service', 'Description': 'Description',
  'Status': 'État', 'Version': 'Version', 'Publisher': 'Éditeur', 'Installed': 'Installé',
  'Proto': 'Proto', 'Local': 'Local', 'Remote': 'Distant', 'State': 'État', 'Process': 'Processus',
  'User': 'Utilisateur', 'Enabled': 'Activé', 'Action': 'Action', 'Run as': 'Exécuté en',
  'Rule': 'Règle', 'Disk': 'Disque', 'Model': 'Modèle', 'Mount point': 'Point de montage',
  'Volume': 'Volume', 'Package': 'Paquet', 'Printer': 'Imprimante', 'Driver': 'Pilote',
  'Port': 'Port', 'Share': 'Partage', 'Job': 'Travail', 'Document': 'Document', 'Owner': 'Propriétaire',
  'Location': 'Emplacement', 'Command': 'Commande', 'Class': 'Classe', 'Reason': 'Raison',
  // cards / headings
  'System': 'Système', 'Hardware': 'Matériel', 'Actions': 'Actions', 'Diagnostics': 'Diagnostics',
  'Connections': 'Connexions', 'Summary': 'Résumé', 'Sessions': 'Sessions', 'Environment': 'Environnement',
  'Clipboard': 'Presse-papiers', 'Lock': 'Verrouiller', 'Shut down': 'Éteindre',
  'Send message…': 'Envoyer un message…', 'Clipboard…': 'Presse-papiers…',
  // placeholders
  'Filter…': 'Filtrer…', 'host or IP': 'hôte ou IP', 'Filter services…': 'Filtrer les services…',
  'Filter by name, user or PID…': 'Filtrer par nom, utilisateur ou PID…',
  'Type a command and press Enter': 'Tapez une commande puis Entrée',
  'Search pattern (e.g. *.log)': 'Motif (ex. *.log)', 'command': 'commande',
  'Path (empty = hive root)': 'Chemin (vide = racine)', 'Search under this path…': 'Rechercher sous ce chemin…',
  // login
  'Sign in to Argus': 'Connexion à Argus', 'Access key': 'Clé d\'accès', 'Sign in': 'Se connecter',
  '2FA code': 'Code 2FA',
  // admin
  'Users': 'Utilisateurs', 'Firewall': 'Pare-feu', 'Disks': 'Disques', 'Updates': 'Mises à jour',
  'Journal': 'Journal', 'Tasks (cron)': 'Tâches (cron)', 'Printers': 'Imprimantes', 'RDP': 'RDP',
  'Admin shell': 'Shell admin', 'Create user…': 'Créer un utilisateur…', 'Enable': 'Activer',
  'Disable': 'Désactiver', 'Speed test': 'Test de vitesse', 'Available updates': 'Mises à jour dispo',
  'History': 'Historique', 'Load': 'Charger', 'Download': 'Télécharger', 'Errors only': 'Erreurs seules',
  'Create task…': 'Créer une tâche…', 'Print queue': 'File d\'impression', 'Set default': 'Par défaut',
  'Enable RDP': 'Activer RDP', 'Disable RDP': 'Désactiver RDP',
  // server / builder
  'Server': 'Serveur', 'Build agent': 'Créer un agent', 'Target OS': 'OS cible',
  'Client name': 'Nom du client', 'Install folder': 'Dossier d\'installation',
  'Autostart': 'Démarrage auto', 'PSK (empty = server PSK)': 'PSK (vide = PSK du serveur)',
  'Pinned fingerprint': 'Empreinte épinglée', 'Package name': 'Nom du paquet',
  'Expires after (days, 0 = never)': 'Expire après (jours, 0 = jamais)',
  'Reconnect delay (ms)': 'Délai de reconnexion (ms)', 'Process mutex (optional)': 'Mutex (optionnel)',
  'HTTP proxy (optional)': 'Proxy HTTP (optionnel)', 'Install name': 'Nom d\'installation',
  'Startup name': 'Nom du démarrage',
  'Generate an mTLS certificate for this deployment': 'Générer un certificat mTLS pour ce déploiement',
  'Keepalive script': 'Script keepalive', 'Set file attributes to hidden': 'Attributs cachés',
  'Log to file': 'Journal fichier', 'Guest mode (read-only commands)': 'Mode invité (lecture seule)',
  'Include the agent binary': 'Inclure le binaire de l\'agent',
  'Cancel': 'Annuler', 'Save': 'Enregistrer', 'Close': 'Fermer', 'Delete': 'Supprimer',
  'Apply': 'Appliquer', 'Create': 'Créer', 'Build & download': 'Générer et télécharger',
  'OK': 'OK', 'Verify chain': 'Vérifier la chaîne', 'Export': 'Exporter',
  'Two-factor authentication': 'Authentification à deux facteurs', 'Enable 2FA': 'Activer le 2FA',
  'Audit log (last entries)': 'Journal d\'audit (dernières entrées)',
  'Certificate fingerprint': 'Empreinte du certificat',
  // dynamic templates
  'Download': 'Télécharger', 'Download ZIP': 'Télécharger ZIP', 'SHA-256': 'SHA-256',
  'Hex view': 'Vue hex', 'Diff with…': 'Comparer avec…', 'Compare folder…': 'Comparer dossier…',
  'Properties': 'Propriétés', 'ACL': 'ACL', 'Take ownership': 'Prendre possession',
  'Edit text': 'Éditer', 'Extract…': 'Extraire…', 'Play on target': 'Lire sur la cible',
  'Create manifest': 'Créer un manifeste', 'Verify manifest': 'Vérifier le manifeste',
  'Rename…': 'Renommer…', 'Delete': 'Supprimer', 'Windows': 'Fenêtres', 'Activate': 'Activer',
  'Password': 'Mot de passe', 'Make admin': 'Passer admin', 'Revoke admin': 'Retirer admin',
  'Lock': 'Verrouiller', 'Unlock': 'Déverrouiller', 'Remove': 'Retirer',
  'Firewall': 'Pare-feu', 'Disks': 'Disques', 'Updates': 'Mises à jour', 'Tasks': 'Tâches',
  'Generate 2FA': 'Générer le 2FA', 'Disable 2FA': 'Désactiver le 2FA', '2FA enabled': '2FA activé',
  '2FA off': '2FA désactivé', 'Enable 2FA': 'Activer le 2FA', 'Disable': 'Désactiver',
  'No machine selected': 'Aucune machine sélectionnée', 'live': 'direct',
  'Copy URL': 'Copier l\'URL', 'Copy secret': 'Copier le secret', 'Done': 'Terminé',
  'Sign in to Argus': 'Connexion à Argus', 'Access key': 'Clé d\'accès',
  'The access key was printed by the server on first start (or set with --access-key).':
    'La clé d\'accès a été affichée par le serveur au premier démarrage (ou passée avec --access-key).',
  'Target OS': 'OS cible', 'Linux': 'Linux', 'Windows': 'Windows',
  'systemd service': 'service systemd', 'cron (@reboot)': 'cron (@reboot)',
  'Startup folder (recommended)': 'Dossier Démarrage (recommandé)',
  'registry Run key': 'clé Run du registre', 'none': 'aucun',
  'Server addresses (one per line, host:port or [ipv6]:port)': 'Adresses du serveur (une par ligne, hôte:port ou [ipv6]:port)',
  'read-only': 'lecture seule', 'live': 'direct', 'Screens wall': 'Mur d\'écrans',
  'Upload folder…': 'Envoyer un dossier…', 'Create user…': 'Créer un utilisateur…',
  'New key…': 'Nouvelle clé…', 'New value…': 'Nouvelle valeur…', 'Go': 'Aller',
  'Grep': 'Chercher dedans', 'Open': 'Ouvrir',
  'No machine connected': 'Aucune machine connectée',
  'Server settings': 'Réglages du serveur', 'PSK for the agents': 'PSK des agents',
  'New access key (min 8 chars)': 'Nouvelle clé d\'accès (8 car. min)', 'Generate': 'Générer',
  'New access key (min 12 chars)': 'Nouvelle clé d\'accès (12 car. min)',
  'Current access key': 'Clé d\'accès actuelle', 'Session hours': 'Durée de session (h)',
  'Syslog server': 'Serveur syslog', 'Save settings': 'Enregistrer les réglages',
  'Read-only role (blocks every action)': 'Rôle lecture seule (bloque toute action)',
  'Swap': 'Échange', 'Restore': 'Restauration', 'Jobs': 'Tâches de fond',
  'Create / resize…': 'Créer / redimensionner…', 'Start job': 'Lancer la tâche',
  'Output': 'Sortie', 'Snapshot description': 'Description du snapshot',
  'Create restore point…': 'Créer un point de restauration…',
  'Path': 'Chemin', 'Initial MB': 'Mo initiaux', 'Max MB': 'Mo max', 'Running': 'En cours',
  // notifications
  'Saved': 'Enregistré', 'Screenshot saved': 'Capture enregistrée', 'Recording saved': 'Enregistrement sauvegardé',
  'Settings saved': 'Réglages enregistrés', 'Service created': 'Service créé', 'Task created': 'Tâche créée',
  'Message sent': 'Message envoyé', 'Clipboard updated': 'Presse-papiers mis à jour',
  'Priority updated': 'Priorité mise à jour', 'Process killed': 'Processus tué',
  'Folder uploaded': 'Dossier envoyé', '2FA disabled': '2FA désactivé', 'WebDAV unmounted': 'WebDAV démonté',
  'Window activated': 'Fenêtre activée', 'DHCP lease renewed': 'Bail DHCP renouvelé',
  'Default printer set': 'Imprimante par défaut définie', 'Extracted': 'Extrait',
  'Playing on target': 'Lecture sur la cible', 'Package downloaded': 'Paquet téléchargé'
};

const currentLanguage = () =>
  localStorage.getItem('argus-lang')
  || ((navigator.language || '').toLowerCase().startsWith('fr') ? 'fr' : 'en');

function translateTree(root) {
  if (currentLanguage() !== 'fr' || !root) return;
  const element = root.nodeType === 1 ? root : root.parentElement;
  if (!element || element.closest('.console, script, style, textarea, .mono')) return;
  const walker = document.createTreeWalker(root.nodeType === 1 ? root : root.parentNode, NodeFilter.SHOW_TEXT);
  while (walker.nextNode()) {
    const node = walker.currentNode;
    if (!node.parentElement || node.parentElement.closest('.console, script, style, textarea')) continue;
    const trimmed = node.nodeValue.trim();
    if (trimmed && FRENCH[trimmed]) node.nodeValue = node.nodeValue.replace(trimmed, FRENCH[trimmed]);
  }

  if (root.nodeType !== 1) return;
  for (const candidate of [root, ...root.querySelectorAll('[placeholder], [title], option')]) {
    for (const attribute of ['placeholder', 'title']) {
      const value = candidate.getAttribute?.(attribute);
      if (value && FRENCH[value]) candidate.setAttribute(attribute, FRENCH[value]);
    }
  }
}

function applyLanguage() {
  document.documentElement.lang = currentLanguage();
  translateTree(document.body);
}

// Translate whatever gets rendered later (templates, modals, tables).
const languageObserver = new MutationObserver((mutations) => {
  if (currentLanguage() !== 'fr') return;
  for (const mutation of mutations) {
    for (const node of mutation.addedNodes) {
      if (node.nodeType === 1 || node.nodeType === 3) translateTree(node);
    }
  }
});

// ------------------------------------------------------------------ theme
$('#themeBtn').onclick = () => {
  document.body.classList.toggle('light');
  localStorage.setItem('argus-theme', document.body.classList.contains('light') ? 'light' : 'dark');
};
if (localStorage.getItem('argus-theme') === 'light') document.body.classList.add('light');

$('#langBtn').onclick = () => {
  localStorage.setItem('argus-lang', currentLanguage() === 'fr' ? 'en' : 'fr');
  location.reload();
};

// ------------------------------------------------------------------ boot
applyLanguage();
languageObserver.observe(document.body, { childList: true, subtree: true });

// PWA install prompt (mobile): shown only when the browser allows installation.
let installPrompt = null;
window.addEventListener('beforeinstallprompt', (event) => {
  event.preventDefault();
  installPrompt = event;
  $('#installBtn').hidden = false;
});

$('#installBtn').onclick = async () => {
  if (!installPrompt) return;
  installPrompt.prompt();
  await installPrompt.userChoice.catch(() => {});
  installPrompt = null;
  $('#installBtn').hidden = true;
};

// Read-only role indicator.
apiJson('/api/server').then((server) => {
  $('#readOnlyBadge').hidden = !server.readOnly;
  if (server.idleLockMinutes > 0) {
    idleLockMs = server.idleLockMinutes * 60000;
    resetIdleTimer();
  }
}).catch(() => {});

// Recent failed authentication attempts (login, 2FA, sudo) from the audit log.
async function checkAuthFailures() {
  try {
    const audit = await apiJson('/api/audit?count=500');
    const cutoff = Date.now() - 24 * 3600 * 1000;
    let failed = 0;
    let last = '';
    for (const line of audit.entries || []) {
      const [time, action, details] = line.split('\t');
      if (!/loginFailed|totpFailed|sudoFailed|sudoTotpFailed/.test(action || '')) continue;
      if (!(Date.parse(time) >= cutoff)) continue;
      failed++;
      last = `${action} ${details || ''}`.trim();
    }

    const banner = $('#authFailures');
    if (banner) {
      banner.hidden = failed === 0;
      banner.textContent = failed
        ? `${failed} failed authentication attempt(s) in the last 24 h - last: ${last}`
        : '';
    }
  } catch {
    // Best effort: no banner when not signed in or the log is unavailable.
  }
}

if ('serviceWorker' in navigator) navigator.serviceWorker.register('sw.js').catch(() => {});
checkSession().then((authenticated) => { if (authenticated) { loadMachines(); checkAuthFailures(); } });

// ------------------------------------------------------------------ idle lock
// Locks the dashboard after 10 minutes without interaction (like the desktop app);
// unlocking proves the access key again through the sudo endpoint (2FA included).
const IDLE_LOCK_MS = 10 * 60 * 1000;
let idleLockMs = IDLE_LOCK_MS;
let idleTimer = null;
function resetIdleTimer() {
  clearTimeout(idleTimer);
  if (document.body.dataset.locked === '1' || loginShown) return;
  idleTimer = setTimeout(lockDashboard, idleLockMs);
}
function lockDashboard() {
  if (loginShown || document.body.dataset.locked === '1') return;
  document.body.dataset.locked = '1';
  const overlay = document.createElement('div');
  overlay.id = 'lockOverlay';
  overlay.className = 'lock-overlay';
  overlay.innerHTML = `<div class="card lock-card">
    <h2>Dashboard locked</h2>
    <p class="muted">No activity for ${Math.round(idleLockMs / 60000)} minutes. Re-enter the access key to continue.</p>
    <input class="input" id="lockKey" type="password" placeholder="Access key" autocomplete="current-password" />
    <button class="btn primary" id="lockUnlock">Unlock</button></div>`;
  document.body.append(overlay);
  const unlock = async () => {
    const key = $('#lockKey')?.value;
    if (!key) return;
    try {
      const result = await apiJson('/api/sudo', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ key, totp: $('#lockTotp')?.value ?? '' })
      });
      if (!result.ok && result.needTotp && !$('#lockTotp')) {
        const field = document.createElement('label');
        field.className = 'field';
        field.innerHTML = '<span>2FA code</span><input class="input" id="lockTotp" inputmode="numeric" />';
        overlay.querySelector('.lock-card').insertBefore(field, $('#lockUnlock'));
        $('#lockTotp').focus();
        return;
      }
      if (!result.ok) throw new Error(result.error || 'Invalid access key');
      overlay.remove();
      document.body.dataset.locked = '0';
      resetIdleTimer();
    } catch (error) { commandError(error); }
  };
  $('#lockUnlock').onclick = unlock;
  $('#lockKey').onkeydown = (event) => { if (event.key === 'Enter') unlock(); };
  $('#lockKey').focus();
}
for (const eventName of ['pointerdown', 'keydown', 'wheel', 'touchstart']) {
  document.addEventListener(eventName, resetIdleTimer, { passive: true });
}
resetIdleTimer();
