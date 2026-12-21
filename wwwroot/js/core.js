export const state = {
  token: null,
  user: null,
  page: 'overview',
  data: {
    staff: [], training: [], approvals: [], organizations: [], review: [], audit: [],
    nominations: [], stations: [], materials: [], aircraftTypes: [], naas: [], freezeReasons: [],
    documents: [], notifications: [], verificationDashboard: null
  },
  query: '',
  selectedStations: [], // empty = All stations selected by default (GA-002)
  staffFilters: {
    organizationId: '',
    status: '',
    verificationStatus: '',
    aircraftTypeId: '',
    scopeBasis: ''
  },
  docFilters: {
    documentType: '',
    status: '',
    search: ''
  },
  expandedStaffDocs: new Set(),
  staffDocsCache: new Map(),
  staffDetails: null,
  activeStationDetail: null,
  stationActivity: [],
  stationTab: 'activity',
  stationActivityFilter: 'All',
  pendingOtpUsername: null
};

export const $ = (selector) => document.querySelector(selector);
export const loginScreen = $('#login-screen');
export const portal = $('#portal');
export const pageContent = $('#page-content');

function updateThemeButtons(theme) {
  const nextTheme = theme === 'dark' ? 'light' : 'dark';
  document.querySelectorAll('[data-theme-toggle]').forEach((button) => {
    button.querySelector('.theme-toggle-icon').textContent = theme === 'dark' ? '☀' : '☾';
    button.querySelector('.theme-toggle-label').textContent = `${nextTheme === 'dark' ? 'Dark' : 'Light'} mode`;
    button.setAttribute('aria-label', `Switch to ${nextTheme} mode`);
    button.setAttribute('aria-pressed', String(theme === 'dark'));
    button.title = `Switch to ${nextTheme} mode`;
  });
}

export function initializeTheme() {
  let theme = localStorage.getItem('aeroauth-theme') === 'dark' ? 'dark' : 'light';
  document.documentElement.dataset.theme = theme;
  updateThemeButtons(theme);
  document.querySelectorAll('[data-theme-toggle]').forEach((button) => {
    button.addEventListener('click', () => {
      theme = theme === 'dark' ? 'light' : 'dark';
      document.documentElement.dataset.theme = theme;
      localStorage.setItem('aeroauth-theme', theme);
      updateThemeButtons(theme);
    });
  });
}

export function value(row, key) {
  if (!row) return undefined;
  const found = Object.keys(row).find((candidate) => candidate.toLowerCase() === key.toLowerCase());
  return found ? row[found] : undefined;
}

export function escapeHtml(text) {
  return String(text ?? '').replace(/[&<>"']/g, (character) => ({
    '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;'
  })[character]);
}

export function userRole() {
  return value(state.user, 'role') || 'User';
}

export function isInternal() {
  return ['AdminQA', 'InternalQA'].includes(userRole());
}

export function isAdmin() {
  return userRole() === 'AdminQA';
}

export function isAmo() {
  return userRole() === 'ExternalAMO';
}

export function stationMatches(stationId) {
  if (!state.selectedStations.length) return true;
  if (stationId === null || stationId === undefined || stationId === '') return true;
  return state.selectedStations.includes(Number(stationId));
}

export function formatBytes(bytes) {
  if (!Number.isFinite(bytes) || bytes <= 0) return '0 B';
  const units = ['B', 'KB', 'MB', 'GB'];
  const i = Math.min(units.length - 1, Math.floor(Math.log(bytes) / Math.log(1024)));
  return `${(bytes / Math.pow(1024, i)).toFixed(i === 0 ? 0 : 1)} ${units[i]}`;
}

/**
 * GA-024: Reusable standard File & Folder Picker control markup.
 * Lets users pick a single file OR an entire folder via OS dialogs instead of typing file paths.
 */
export function pickerMarkup({ name, id, label, category = 'general', currentValue = '', accept = '', required = false, allowFolder = true }) {
  return `<div class="field field-wide">
    <label for="${escapeHtml(id)}">${escapeHtml(label)}</label>
    <div class="file-picker-box" data-file-picker data-category="${escapeHtml(category)}" data-target-input="${escapeHtml(id)}">
      <div class="file-picker-controls">
        <label class="button button-quiet picker-btn">
          <span>Choose file</span>
          <input type="file" ${accept ? `accept="${escapeHtml(accept)}"` : ''} data-picker-file hidden>
        </label>
        ${allowFolder ? `<label class="button button-quiet picker-btn">
          <span>Choose folder</span>
          <input type="file" webkitdirectory directory multiple data-picker-folder hidden>
        </label>` : ''}
        <span class="file-picker-status" data-picker-status>${currentValue ? escapeHtml(currentValue.split('/').pop()) : 'No file or folder selected'}</span>
      </div>
      <input id="${escapeHtml(id)}" name="${escapeHtml(name)}" type="text" value="${escapeHtml(currentValue)}" ${required ? 'required' : ''} readonly placeholder="Select a file or folder using the buttons above" class="picker-path-input">
    </div>
  </div>`;
}

export async function uploadFiles(files, category = 'general', folderName = '') {
  const list = [...(files || [])].filter((f) => f && f.size >= 0);
  if (!list.length) throw new Error('Select at least one file or folder.');
  const fd = new FormData();
  fd.append('category', category);
  if (folderName) fd.append('folderName', folderName);
  list.forEach((f) => fd.append('files', f, f.name));
  const headers = new Headers();
  if (state.token) headers.set('Authorization', `Bearer ${state.token}`);
  const response = await fetch('/api/files/upload', { method: 'POST', headers, body: fd, credentials: 'same-origin' });
  const raw = await response.text();
  let body = null;
  if (raw) { try { body = JSON.parse(raw); } catch { body = raw; } }
  if (!response.ok) {
    throw new Error(value(body, 'error') || value(body, 'title') || `Upload failed (${response.status})`);
  }
  return body;
}

export function notify(message, error = false) {
  const dialog = $('#record-dialog');
  const dialogNotice = $('#dialog-notification');
  if (dialog?.open && dialogNotice) {
    dialogNotice.textContent = message;
    dialogNotice.classList.toggle('error', error);
    dialogNotice.hidden = false;
    dialog.querySelector('.record-dialog-frame').scrollTop = 0;
    return;
  }

  const toast = $('#toast');
  toast.textContent = message;
  toast.classList.toggle('error', error);
  toast.classList.add('visible');
  clearTimeout(notify.timeout);
  notify.timeout = setTimeout(() => toast.classList.remove('visible'), 3600);
}

export function showLogin() {
  loginScreen.hidden = false;
  portal.hidden = true;
  const loginForm = $('#login-form');
  const otpForm = $('#otp-form');
  if (loginForm) loginForm.hidden = false;
  if (otpForm) otpForm.hidden = true;
  const title = $('#login-card-title');
  const subtitle = $('#login-card-subtitle');
  if (title) title.textContent = 'Sign in to AeroAuth';
  if (subtitle) subtitle.textContent = 'Enter your AeroAuth username and password.';
}

export function showPortal() {
  loginScreen.hidden = true;
  portal.hidden = false;
  const displayName = value(state.user, 'displayName') || value(state.user, 'identityName') || 'User';
  $('#user-name').textContent = displayName;
  $('#user-role').textContent = userRole();
  $('#user-avatar').textContent = displayName.split(/\s+/).slice(0, 2).map((part) => part[0]).join('').toUpperCase();
  document.querySelectorAll('.internal-only').forEach((item) => { item.hidden = !isInternal(); });
  document.querySelectorAll('.admin-only').forEach((item) => { item.hidden = !isAdmin(); });
  document.querySelectorAll('.amo-only').forEach((item) => { item.hidden = !isAmo(); });
  document.querySelectorAll('.amo-hidden').forEach((item) => { item.hidden = isAmo(); });
  document.querySelectorAll('.admin-internal-only').forEach((item) => { item.hidden = !isAdmin() && userRole() !== 'InternalQA'; });
}

export async function signOut() {
  try {
    await fetch('/api/auth/logout', { method: 'POST', credentials: 'same-origin' });
  } catch {
    // clear local state even if server is unavailable
  }
  state.token = null;
  state.user = null;
  state.selectedStations = [];
  state.expandedStaffDocs.clear();
  state.staffDocsCache.clear();
  state.activeStationDetail = null;
  state.pendingOtpUsername = null;
  showLogin();
}

export async function api(path, options = {}) {
  const headers = new Headers(options.headers || {});
  if (state.token) headers.set('Authorization', `Bearer ${state.token}`);
  if (options.body && !(options.body instanceof FormData) && !headers.has('Content-Type')) {
    headers.set('Content-Type', 'application/json');
  }
  const response = await fetch(path, { ...options, headers, credentials: 'same-origin' });
  const raw = await response.text();
  let body = null;
  if (raw) {
    try { body = JSON.parse(raw); } catch { body = raw; }
  }
  if (!response.ok) {
    if (response.status === 401) signOut();
    const message = value(body, 'title') || value(body, 'error') || (typeof body === 'string' ? body : '') || `Request failed (${response.status})`;
    throw new Error(message);
  }
  return body;
}
