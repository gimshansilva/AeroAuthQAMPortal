export const state = {
  token: null,
  user: null,
  page: 'overview',
  data: {
    staff: [], training: [], approvals: [], organizations: [], review: [], audit: [],
    nominations: [], stations: [], materials: [], aircraftTypes: [], naas: [], freezeReasons: []
  },
  query: ''
};

export const $ = (selector) => document.querySelector(selector);
export const loginScreen = $('#login-screen');
export const portal = $('#portal');
export const pageContent = $('#page-content');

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
  notify.timeout = setTimeout(() => toast.classList.remove('visible'), 3200);
}

export function showLogin() {
  loginScreen.hidden = false;
  portal.hidden = true;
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
  document.querySelectorAll('.admin-internal-only').forEach((item) => { item.hidden = !isAdmin() && !['InternalQA'].includes(userRole()); });
}

export async function signOut() {
  try {
    await fetch('/api/auth/logout', { method: 'POST', credentials: 'same-origin' });
  } catch {
    // The local sign-out state still must be cleared if the server is unavailable.
  }
  state.token = null;
  state.user = null;
  showLogin();
}

export async function api(path, options = {}) {
  const headers = new Headers(options.headers || {});
  if (state.token) headers.set('Authorization', `Bearer ${state.token}`);
  if (options.body && !headers.has('Content-Type')) headers.set('Content-Type', 'application/json');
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
