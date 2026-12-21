import {
  state, $, pageContent, value, escapeHtml, isInternal, isAdmin, isAmo, initializeTheme,
  api, notify, showLogin, showPortal, signOut, stationMatches, pickerMarkup, uploadFiles, formatBytes
} from './js/core.js?v=11';
import {
  statusPill, formatDate, formatDateTime, tableMarkup, filtered, sectionHeading, staffRows,
  trainingRows, approvalRows, nominationRows, reviewRows, documentRows, renderReferenceData,
  renderOverview, renderStationFilterBar, renderStaffFilterBar, getDisplayedStaff, renderStationDetailPage
} from './js/render.js?v=11';

initializeTheme();

let registerExportUrl = null;

async function loadNotifications() {
  try {
    const [notifs, countObj] = await Promise.all([
      api('/api/notifications?take=40'),
      api('/api/notifications/unread-count')
    ]);
    state.data.notifications = Array.isArray(notifs) ? notifs : [];
    const unread = Number(value(countObj, 'unreadCount') || 0);
    const badge = $('#notification-badge');
    if (badge) {
      badge.textContent = unread > 99 ? '99+' : String(unread);
      badge.hidden = unread <= 0;
    }
    renderNotificationPopover();
  } catch (err) {
    console.warn('Could not load notifications:', err.message);
  }
}

function renderNotificationPopover() {
  const listEl = $('#notification-list');
  if (!listEl) return;
  const items = state.data.notifications || [];
  if (!items.length) {
    listEl.innerHTML = '<div class="empty-state" style="padding:24px">No notifications yet.</div>';
    return;
  }
  listEl.innerHTML = items.map((n) => {
    const type = String(value(n, 'notificationType') || 'Info');
    const unread = !value(n, 'isRead');
    return `<div class="notification-item ${unread ? 'unread' : ''} type-${escapeHtml(type.toLowerCase())}" data-notif-id="${escapeHtml(value(n, 'notificationId'))}" data-notif-entity="${escapeHtml(value(n, 'entityType') || '')}">
      <div class="notification-item-head">
        <span class="notif-tag">${escapeHtml(type.replace(/([A-Z])/g, ' $1').trim())}</span>
        <time>${formatDateTime(value(n, 'createdAt'))}</time>
      </div>
      <strong>${escapeHtml(value(n, 'title'))}</strong>
      <p>${escapeHtml(value(n, 'message'))}</p>
    </div>`;
  }).join('');
}

async function loadData() {
  pageContent.innerHTML = '<div class="loading-state">Loading authorization data…</div>';
  const jobs = [
    ['staff', '/api/staff'],
    ['training', '/api/training-sessions'],
    ['nominations', '/api/trainer-nominations'],
    ['approvals', '/api/caasl-approvals'],
    ['organizations', '/api/organizations'],
    ['stations', '/api/stations'],
    ['materials', `/api/training-materials${isAdmin() ? '?includeInactive=true' : ''}`],
    ['documents', '/api/documents'],
    ['verificationDashboard', '/api/staff/verification-dashboard'],
    ['aircraftTypes', `/api/reference/aircraft-types${isAdmin() ? '?includeInactive=true' : ''}`],
    ['naas', `/api/reference/issuing-naas${isAdmin() ? '?includeInactive=true' : ''}`],
    ['freezeReasons', `/api/reference/freeze-reasons${isAdmin() ? '?includeInactive=true' : ''}`]
  ];
  if (isInternal()) jobs.push(['review', '/api/review/queue'], ['audit', '/api/audit?take=25']);
  const results = await Promise.allSettled(jobs.map(([, path]) => api(path)));
  results.forEach((result, index) => {
    const [key] = jobs[index];
    if (key === 'verificationDashboard') {
      state.data[key] = result.status === 'fulfilled' ? result.value : null;
    } else {
      state.data[key] = result.status === 'fulfilled' && Array.isArray(result.value) ? result.value : [];
    }
    if (result.status === 'rejected') console.warn(`Could not load ${key}:`, result.reason.message);
  });
  await loadNotifications();
  const failed = results.filter((result) => result.status === 'rejected');
  renderPage();
  if (failed.length === jobs.length) notify('Could not load portal data. Check the API and database connection.', true);
  else if (failed.length) notify(`${failed.length} section${failed.length === 1 ? '' : 's'} could not be loaded.`, true);
}

async function loadStaffWithScopeFilters() {
  const f = state.staffFilters;
  const params = new URLSearchParams();
  if (f.organizationId) params.set('organizationId', f.organizationId);
  if (f.status) params.set('status', f.status);
  if (f.verificationStatus) params.set('verificationStatus', f.verificationStatus);
  if (f.aircraftTypeId) params.set('aircraftTypeId', f.aircraftTypeId);
  if (f.scopeBasis) params.set('scopeBasis', f.scopeBasis);
  if (state.selectedStations.length) params.set('stationIds', state.selectedStations.join(','));
  try {
    state.data.staff = await api(`/api/staff${params.toString() ? `?${params.toString()}` : ''}`);
  } catch (err) {
    notify(err.message, true);
  }
}

function setPage(page) {
  state.page = page;
  state.query = '';
  document.querySelectorAll('.nav-link').forEach((button) => {
    const active = button.dataset.page === page;
    button.classList.toggle('active', active);
    if (active) {
      button.setAttribute('aria-current', 'page');
      button.scrollIntoView({ behavior: 'smooth', block: 'nearest', inline: 'center' });
    } else {
      button.removeAttribute('aria-current');
    }
  });
  const titles = {
    staff: 'Certifying staff', training: 'Training sessions', 'trainer-nominations': 'Trainer nominations',
    approvals: 'CAASL approvals', 'training-materials': 'Training materials', documents: 'Documents',
    review: 'Review queue', audit: 'Audit trail', organizations: 'Organizations',
    'reference-data': 'Reference data', 'station-detail': 'Station detail', overview: 'Overview'
  };
  $('#page-title').textContent = titles[page] || 'Overview';
  renderPage();
}

async function openStationDetail(stationId) {
  state.page = 'station-detail';
  state.stationTab = 'activity';
  state.stationActivityFilter = 'All';
  state.activeStationDetail = null;
  pageContent.innerHTML = '<div class="loading-state">Loading station detail &amp; lifetime history…</div>';
  try {
    const [detail, activity] = await Promise.all([
      api(`/api/stations/${encodeURIComponent(stationId)}`),
      api(`/api/stations/${encodeURIComponent(stationId)}/activity?take=200`)
    ]);
    state.activeStationDetail = detail;
    state.stationActivity = Array.isArray(activity) ? activity : [];
    renderPage();
  } catch (err) {
    notify(err.message, true);
    setPage(isAmo() ? 'overview' : 'organizations');
  }
}

function optionMarkup(items, idKey, label, placeholder = 'Select an option', includeEmpty = true) {
  const empty = includeEmpty ? `<option value="">${escapeHtml(placeholder)}</option>` : '';
  return empty + items.map((item) => `<option value="${escapeHtml(value(item, idKey))}">${escapeHtml(typeof label === 'function' ? label(item) : value(item, label))}</option>`).join('');
}

function organizationField(optional = false) {
  if (!isAdmin()) return '';
  return `<div class="field"><label for="form-organization">Organization</label><select id="form-organization" name="organizationId" ${optional ? '' : 'required'}>${optionMarkup(state.data.organizations, 'organizationId', (item) => `${value(item, 'name')} (${value(item, 'abbreviation')})`, optional ? 'Global (all organizations)' : 'Select an organization')}</select></div>`;
}

function showDialog(title, content) {
  $('#record-dialog-title').textContent = title;
  $('#record-dialog-content').innerHTML = content;
  const notice = $('#dialog-notification');
  notice.textContent = '';
  notice.hidden = true;
  notice.classList.remove('error');
  $('#record-dialog').showModal();
}

function amlRowMarkup(index = 0) {
  const naas = state.data.naas.filter((item) => value(item, 'isActive') !== false);
  return `<div class="repeatable-row aml-row">
    <div class="field"><label for="aml-naa-${index}">Issuing authority</label><select id="aml-naa-${index}" name="naaId">${optionMarkup(naas, 'id', (item) => `${value(item, 'name')} · ${value(item, 'description') || value(item, 'id')}`)}</select></div>
    <div class="field"><label for="aml-number-${index}">AML number</label><input id="aml-number-${index}" name="amlNumber" maxlength="50"></div>
    <div class="field"><label for="aml-issue-${index}">Issue date</label><input id="aml-issue-${index}" name="issueDate" type="date"></div>
    <div class="field"><label for="aml-expiry-${index}">Expiry date</label><input id="aml-expiry-${index}" name="expiryDate" type="date"></div>
    <button class="action-button row-remove" type="button" data-remove-row="aml" aria-label="Remove licence">Remove</button>
  </div>`;
}

function scopeRowMarkup(today, index = 0) {
  const aircraft = state.data.aircraftTypes.filter((item) => value(item, 'isActive') !== false);
  return `<div class="repeatable-row scope-row">
    <div class="field"><label for="scope-aircraft-${index}">Aircraft type</label><select id="scope-aircraft-${index}" name="aircraftTypeId" required>${optionMarkup(aircraft, 'id', 'name')}</select></div>
    <div class="field"><label for="scope-basis-${index}">Scope basis</label><select id="scope-basis-${index}" name="scopeBasis" required><option value="AMLEndorsed">AML Endorsed</option><option value="MOETaskBased">MOE Task-Based</option></select></div>
    <div class="field"><label for="scope-aml-${index}">Backing licence</label><select id="scope-aml-${index}" name="amlIndex"><option value="">Select an AML</option></select></div>
    <div class="field"><label for="scope-category-${index}">Category</label><input id="scope-category-${index}" name="category" maxlength="50" placeholder="B1" required></div>
    <div class="field"><label for="scope-level-${index}">Level</label><input id="scope-level-${index}" name="level" maxlength="30" placeholder="Line" required></div>
    <div class="field"><label for="scope-location-${index}">Location</label><input id="scope-location-${index}" name="location" maxlength="100"></div>
    <div class="field"><label for="scope-from-${index}">Effective from</label><input id="scope-from-${index}" name="effectiveFrom" type="date" value="${today}" required></div>
    <div class="field"><label for="scope-to-${index}">Effective to</label><input id="scope-to-${index}" name="effectiveTo" type="date"></div>
    <button class="action-button row-remove" type="button" data-remove-row="scope" aria-label="Remove scope">Remove</button>
  </div>`;
}

/** GA-027: Repeatable inline station row for Add Organization */
function orgStationRowMarkup(index = 0) {
  return `<div class="repeatable-row org-station-row" style="grid-template-columns:120px 1fr 1fr auto">
    <div class="field"><label for="org-st-code-${index}">Station code</label><input id="org-st-code-${index}" name="stationCode" maxlength="10" placeholder="CMB" required></div>
    <div class="field"><label for="org-st-city-${index}">City</label><input id="org-st-city-${index}" name="city" maxlength="100" placeholder="Colombo" required></div>
    <div class="field"><label for="org-st-name-${index}">Station name (optional)</label><input id="org-st-name-${index}" name="stationName" maxlength="150" placeholder="Bandaranaike Intl"></div>
    <button class="action-button row-remove" type="button" data-remove-row="org-station" aria-label="Remove station">Remove</button>
  </div>`;
}

function syncAmlLinks() {
  const amlRows = [...document.querySelectorAll('#aml-rows .aml-row')];
  document.querySelectorAll('#scope-rows .scope-row').forEach((row) => {
    const select = row.querySelector('[name="amlIndex"]');
    const selected = select.value;
    select.innerHTML = '<option value="">Select an AML</option>' + amlRows.map((amlRow, index) => {
      const number = amlRow.querySelector('[name="amlNumber"]').value.trim() || `Licence ${index + 1}`;
      const code = amlRow.querySelector('[name="naaId"] option:checked')?.textContent || '';
      return `<option value="${index}">${escapeHtml(`${number} · ${code}`)}</option>`;
    }).join('');
    if (selected !== '') select.value = selected;
    const basis = row.querySelector('[name="scopeBasis"]').value;
    select.required = basis === 'AMLEndorsed';
    select.disabled = basis !== 'AMLEndorsed';
    if (select.disabled) select.value = '';
  });
}

/** GA-004: Prevent duplicate primary module types while allowing different module types + supplementary materials */
function syncSessionModuleRestrictions() {
  const list = $('#session-material-checklist');
  if (!list) return;
  const checkedPrimaryTypes = new Set();
  list.querySelectorAll('input[type="checkbox"]:checked').forEach((cb) => {
    if (cb.dataset.supplementary !== 'true') checkedPrimaryTypes.add(cb.dataset.moduleType);
  });
  list.querySelectorAll('input[type="checkbox"]').forEach((cb) => {
    const isSupp = cb.dataset.supplementary === 'true';
    const type = cb.dataset.moduleType;
    const conflict = !isSupp && !cb.checked && checkedPrimaryTypes.has(type);
    cb.disabled = conflict;
    cb.closest('.module-check-item')?.classList.toggle('is-disabled', conflict);
  });
}

function openActionForm(kind, arg = '') {
  const today = new Date().toISOString().slice(0, 10);
  const organizations = organizationField();
  let title = '';
  let content = '';

  if (kind === 'staff') {
    title = 'Add certifying staff';
    content = `<form class="dialog-form" data-action-form="staff">
      ${organizations}
      <div class="field"><label for="form-station">Station</label><select id="form-station" name="stationId" required><option value="">Select a station</option></select></div>
      <div class="field"><label for="form-staff-number">Staff number</label><input id="form-staff-number" name="staffNumber" maxlength="30" required></div>
      <div class="field"><label for="form-full-name">Full name</label><input id="form-full-name" name="fullName" maxlength="150" required></div>
      <div class="field"><label for="form-email">Email</label><input id="form-email" name="email" type="email" maxlength="256"></div>
      <div class="field"><label for="form-phone">Phone</label><input id="form-phone" name="phone" maxlength="40"></div>
      <div class="field"><label for="form-job-title">Job title</label><input id="form-job-title" name="jobTitle" maxlength="100"></div>
      <div class="field"><label for="form-stamp-number">Stamp number (GA-008)</label><input id="form-stamp-number" name="stampNumber" maxlength="60" placeholder="e.g. UL-CS-1042"></div>
      ${pickerMarkup({ name: 'signaturePath', id: 'form-signature-path', label: 'Staff signature image (separate record)', category: 'signatures', accept: '.png,.jpg,.jpeg,.webp', allowFolder: false })}
      ${pickerMarkup({ name: 'stampPath', id: 'form-stamp-path', label: 'Stamp specimen image (separate record)', category: 'stamps', accept: '.png,.jpg,.jpeg,.webp', allowFolder: false })}
      <section class="repeatable-section field-wide"><div class="repeatable-heading"><div><h3>Aircraft maintenance licences</h3><p>Add one or more licences (optional for MOE Task-Based scope).</p></div><button class="button button-quiet" type="button" data-add-row="aml" style="color:#015d7d;border-color:#cbdce6">Add licence</button></div><div id="aml-rows" class="repeatable-list">${amlRowMarkup()}</div></section>
      <section class="repeatable-section field-wide"><div class="repeatable-heading"><div><h3>Authorization scope</h3><p>Add multiple Scope records and choose AML Endorsed or MOE Task-Based for each.</p></div><button class="button button-quiet" type="button" data-add-row="scope" style="color:#015d7d;border-color:#cbdce6">Add scope</button></div><div id="scope-rows" class="repeatable-list">${scopeRowMarkup(today)}</div></section>
      <div class="dialog-actions field-wide"><button class="button button-quiet" type="button" data-dialog-cancel>Cancel</button><button class="button button-primary" type="submit">Submit for QA review</button></div>
    </form>`;
  } else if (kind === 'edit-staff') {
    const staff = state.data.staff.find((item) => String(value(item, 'staffId')) === String(arg));
    if (!staff) return notify('Staff record is no longer available.', true);
    const orgId = value(staff, 'organizationId');
    const orgStations = state.data.stations.filter((st) => String(value(st, 'organizationId')) === String(orgId));
    title = `Edit staff record — ${value(staff, 'fullName')}`;
    content = `<form class="dialog-form" data-action-form="edit-staff" data-id="${escapeHtml(arg)}">
      <div class="field"><label for="form-edit-name">Full name</label><input id="form-edit-name" name="fullName" maxlength="150" value="${escapeHtml(value(staff, 'fullName'))}" required></div>
      <div class="field"><label for="form-edit-station">Station</label><select id="form-edit-station" name="stationId" required>${orgStations.map((st) => `<option value="${escapeHtml(value(st, 'stationId'))}" ${String(value(st, 'stationId')) === String(value(staff, 'stationId')) ? 'selected' : ''}>${escapeHtml(value(st, 'stationCode'))} · ${escapeHtml(value(st, 'city'))}</option>`).join('')}</select></div>
      <div class="field"><label for="form-edit-email">Email</label><input id="form-edit-email" name="email" type="email" maxlength="256" value="${escapeHtml(value(staff, 'email') || '')}"></div>
      <div class="field"><label for="form-edit-phone">Phone</label><input id="form-edit-phone" name="phone" maxlength="40" value="${escapeHtml(value(staff, 'phone') || '')}"></div>
      <div class="field"><label for="form-edit-job-title">Job title</label><input id="form-edit-job-title" name="jobTitle" maxlength="100" value="${escapeHtml(value(staff, 'jobTitle') || '')}"></div>
      <div class="field"><label for="form-edit-stamp-number">Stamp number</label><input id="form-edit-stamp-number" name="stampNumber" maxlength="60" value="${escapeHtml(value(staff, 'stampNumber') || '')}"></div>
      ${isAdmin() ? `<div class="field"><label for="form-edit-active">Account status</label><select id="form-edit-active" name="isActive"><option value="true" ${value(staff, 'isActive') ? 'selected' : ''}>Active</option><option value="false" ${value(staff, 'isActive') ? '' : 'selected'}>Inactive</option></select></div>` : ''}
      ${pickerMarkup({ name: 'signaturePath', id: 'form-edit-sig', label: 'Staff signature image (separate record)', category: 'signatures', currentValue: value(staff, 'signaturePath') || '', accept: '.png,.jpg,.jpeg,.webp', allowFolder: false })}
      ${pickerMarkup({ name: 'stampPath', id: 'form-edit-stamp', label: 'Stamp specimen image (separate record)', category: 'stamps', currentValue: value(staff, 'stampPath') || '', accept: '.png,.jpg,.jpeg,.webp', allowFolder: false })}
      <div class="field field-wide"><label for="form-edit-notes">Audit note</label><textarea id="form-edit-notes" name="notes" maxlength="500" rows="2" required placeholder="Reason for update"></textarea></div>
      <div class="dialog-actions field-wide"><button class="button button-quiet" type="button" data-dialog-cancel>Cancel</button><button class="button button-primary" type="submit">Save audited change</button></div>
    </form>`;
  } else if (kind === 'aml') {
    const naas = state.data.naas.filter((item) => value(item, 'isActive') !== false);
    title = 'Add AML licence';
    content = `<form class="dialog-form" data-action-form="aml" data-id="${escapeHtml(arg)}">
      <div class="field"><label for="form-aml-naa">Issuing authority</label><select id="form-aml-naa" name="naaId" required>${optionMarkup(naas, 'id', (item) => `${value(item, 'name')} · ${value(item, 'description')}`)}</select></div>
      <div class="field"><label for="form-aml-num">AML number</label><input id="form-aml-num" name="amlNumber" maxlength="50" required></div>
      <div class="field"><label for="form-aml-issue">Issue date</label><input id="form-aml-issue" name="issueDate" type="date"></div>
      <div class="field"><label for="form-aml-expiry">Expiry date</label><input id="form-aml-expiry" name="expiryDate" type="date"></div>
      <div class="dialog-actions field-wide"><button class="button button-quiet" type="button" data-dialog-cancel>Cancel</button><button class="button button-primary" type="submit">Add licence</button></div>
    </form>`;
  } else if (kind === 'scope') {
    const staff = state.staffDetails?.staff;
    if (!staff || String(value(staff, 'staffId')) !== String(arg)) return notify('Staff details are no longer available.', true);
    const aircraftTypes = state.data.aircraftTypes.filter((item) => value(item, 'isActive') !== false);
    const amls = state.staffDetails.aml || [];
    title = isAdmin() ? 'Add authorization scope' : 'Submit scope for QA review';
    content = `<form class="dialog-form" data-action-form="scope" data-id="${escapeHtml(arg)}">
      <div class="field"><label for="form-scope-aircraft">Aircraft type</label><select id="form-scope-aircraft" name="aircraftTypeId" required>${optionMarkup(aircraftTypes, 'id', 'name')}</select></div>
      <div class="field"><label for="form-scope-basis">Scope basis</label><select id="form-scope-basis" name="scopeBasis" required><option value="AMLEndorsed">AML Endorsed</option><option value="MOETaskBased">MOE Task-Based</option></select></div>
      <div class="field"><label for="form-scope-aml">Backing AML</label><select id="form-scope-aml" name="staffAmlId" required>${optionMarkup(amls, 'staffAmlId', (item) => `${value(item, 'amlNumber')} · ${value(item, 'naaCode')}`)}</select></div>
      <div class="field"><label for="form-scope-category">Category</label><input id="form-scope-category" name="category" maxlength="50" required></div>
      <div class="field"><label for="form-scope-level">Level</label><input id="form-scope-level" name="level" maxlength="30" required></div>
      <div class="field"><label for="form-scope-location">Location</label><input id="form-scope-location" name="location" maxlength="100"></div>
      <div class="field"><label for="form-scope-from">Effective from</label><input id="form-scope-from" name="effectiveFrom" type="date" value="${today}" required></div>
      <div class="field"><label for="form-scope-to">Effective to</label><input id="form-scope-to" name="effectiveTo" type="date"></div>
      <div class="field field-wide"><label for="form-scope-notes">Audit note</label><textarea id="form-scope-notes" name="notes" maxlength="500" ${isAdmin() ? 'required' : ''}></textarea></div>
      <div class="dialog-actions field-wide"><button class="button button-quiet" type="button" data-dialog-cancel>Cancel</button><button class="button button-primary" type="submit">${isAdmin() ? 'Add approved scope' : 'Submit scope for review'}</button></div>
    </form>`;
  } else if (kind === 'scope-end') {
    const [targetStaffId, scopeId] = String(arg).split(':');
    const scope = (state.staffDetails?.scope || []).find((item) => String(value(item, 'scopeId')) === scopeId);
    if (!scope) return notify('Scope record is no longer available.', true);
    title = 'End authorization scope';
    content = `<form class="dialog-form" data-action-form="end-scope" data-id="${escapeHtml(targetStaffId)}" data-scope-id="${escapeHtml(scopeId)}">
      <p class="form-help field-wide">${escapeHtml(value(scope, 'aircraftType'))} · ${escapeHtml(value(scope, 'category'))}/${escapeHtml(value(scope, 'level'))}</p>
      <div class="field field-wide"><label for="form-scope-end-date">Effective to</label><input id="form-scope-end-date" name="effectiveTo" type="date" min="${escapeHtml(String(value(scope, 'effectiveFrom')).slice(0, 10))}" value="${today}" required></div>
      <div class="field field-wide"><label for="form-scope-end-notes">Audit note</label><textarea id="form-scope-end-notes" name="notes" maxlength="500" required></textarea></div>
      <div class="dialog-actions field-wide"><button class="button button-quiet" type="button" data-dialog-cancel>Cancel</button><button class="button button-primary" type="submit">End scope</button></div>
    </form>`;
  } else if (kind === 'training') {
    const currentMaterials = state.data.materials.filter((item) => value(item, 'isCurrent') && value(item, 'isActive') !== false);
    const checklist = currentMaterials.map((m) => {
      const supp = Boolean(value(m, 'isSupplementary'));
      const mType = value(m, 'moduleType');
      return `<label class="module-check-item">
        <input type="checkbox" name="materialIds" value="${escapeHtml(value(m, 'materialId'))}" data-module-type="${escapeHtml(mType)}" data-supplementary="${supp ? 'true' : 'false'}">
        <span><strong>${escapeHtml(value(m, 'title'))}</strong> · Ed. ${escapeHtml(value(m, 'edition'))}</span>
        <span class="module-type-tag ${supp ? 'supp' : ''}">${escapeHtml(supp ? `Supp (${value(m, 'supplementsModuleType') || mType})` : mType)}</span>
      </label>`;
    }).join('');
    title = 'Log training session';
    content = `<form class="dialog-form" data-action-form="training">
      ${organizations}
      <div class="field"><label for="form-station">Station</label><select id="form-station" name="stationId" required><option value="">Select a station</option></select></div>
      <div class="field"><label for="form-trainer">Approved trainer</label><select id="form-trainer" name="trainerStaffId" required><option value="">Select a trainer</option></select></div>
      <div class="field"><label for="form-session-date">Session date</label><input id="form-session-date" name="sessionDate" type="date" value="${today}" required></div>
      <div class="field"><label for="form-venue">Venue</label><input id="form-venue" name="venue" maxlength="200"></div>
      <div class="field field-wide">
        <label>Training modules &amp; materials <small>(one primary material per module type; supplementary materials allowed)</small></label>
        <div id="session-material-checklist" class="module-checklist">${checklist || '<div class="empty-state">No current materials available.</div>'}</div>
      </div>
      ${pickerMarkup({ name: 'attendanceSheetPath', id: 'form-attendance-path', label: 'Attendance sheet / supporting folder (optional)', category: 'attendance', allowFolder: true })}
      <div class="field field-wide"><label for="form-attendees">Approved attendees</label><select id="form-attendees" name="attendeeStaffIds" multiple size="5" required></select><small>Hold Ctrl/Cmd to select multiple approved staff members.</small></div>
      <div class="dialog-actions field-wide"><button class="button button-quiet" type="button" data-dialog-cancel>Cancel</button><button class="button button-primary" type="submit">Submit session for review</button></div>
    </form>`;
  } else if (kind === 'nomination') {
    const candidates = state.data.staff.filter((item) =>
      value(item, 'isActive') && !value(item, 'isFrozen') && !value(item, 'isTrainer') &&
      value(item, 'reviewStatus') === 'Approved' && value(item, 'proceduresTrainingComplete') === true);
    title = 'Nominate a trainer';
    content = `<form class="dialog-form" data-action-form="nomination">
      <div class="field field-wide"><label for="form-nominee">Eligible staff member</label><select id="form-nominee" name="staffId" required>${optionMarkup(candidates, 'staffId', (item) => `${value(item, 'fullName')} · ${value(item, 'staffNumber')} · ${value(item, 'stationCode')}`)}</select></div>
      <section class="repeatable-section field-wide"><div class="repeatable-heading"><div><h3>Prerequisite evidence</h3><p>Attach supporting file or folder using the picker below.</p></div></div>
        <div class="repeatable-list"><div class="evidence-row" style="display:grid;gap:10px;padding:12px;border:1px solid var(--line);border-radius:9px;background:#fbfdfe">
          <div class="field"><label>Basis</label><select name="evidenceBasis" required><option value="">Select basis</option><option>Train-the-trainer qualification</option><option>Equivalent letter from another operator</option><option>CAMO QM letter of acceptance</option><option>Other</option></select></div>
          ${pickerMarkup({ name: 'evidenceDocument', id: 'form-evidence-path', label: 'Supporting evidence file or folder', category: 'evidence', required: true, allowFolder: true })}
        </div></div>
      </section>
      <p class="form-help field-wide">The nomination stays pending until Admin QA approves it. Approval issues a numbered trainer authorization letter.</p>
      <div class="dialog-actions field-wide"><button class="button button-quiet" type="button" data-dialog-cancel>Cancel</button><button class="button button-primary" type="submit" ${candidates.length ? '' : 'disabled'}>Submit nomination</button></div>
    </form>${candidates.length ? '' : '<div class="empty-state">No approved, active staff with completed Procedures Training are currently eligible for nomination.</div>'}`;
  } else if (kind === 'approval') {
    title = 'Add CAASL approval';
    content = `<form class="dialog-form" data-action-form="approval">${organizations}<div class="field"><label for="form-reference">Reference number</label><input id="form-reference" name="referenceNumber" maxlength="60" required></div><div class="field"><label for="form-valid-to">Valid to</label><input id="form-valid-to" name="validTo" type="date" required></div><div class="dialog-actions field-wide"><button class="button button-quiet" type="button" data-dialog-cancel>Cancel</button><button class="button button-primary" type="submit">Save approval</button></div></form>`;
  } else if (kind === 'organization') {
    // GA-027: Add multiple stations during organization creation
    title = 'Add organization';
    content = `<form class="dialog-form" data-action-form="organization">
      <div class="field"><label for="form-org-name">Organization name</label><input id="form-org-name" name="name" maxlength="200" required></div>
      <div class="field"><label for="form-org-abbreviation">Abbreviation</label><input id="form-org-abbreviation" name="abbreviation" maxlength="20" required></div>
      <div class="field"><label for="form-contact-name">Quality contact</label><input id="form-contact-name" name="qualityContactName" maxlength="150"></div>
      <div class="field"><label for="form-contact-email">Contact email</label><input id="form-contact-email" name="qualityContactEmail" type="email" maxlength="256"></div>
      <div class="field"><label for="form-contact-phone">Contact phone</label><input id="form-contact-phone" name="qualityContactPhone" maxlength="40"></div>
      <div class="field"><label for="form-qm-login">Primary QM AD login</label><input id="form-qm-login" name="primaryQMAdLogin" type="email" maxlength="256"></div>
      <div class="field"><label for="form-contract-start">Contract start</label><input id="form-contract-start" name="contractStart" type="date" value="${today}" required></div>
      <div class="field"><label for="form-contract-end">Contract end</label><input id="form-contract-end" name="contractEnd" type="date"></div>
      <div class="field field-wide"><label for="form-org-address">Address</label><input id="form-org-address" name="address" maxlength="500"></div>
      ${pickerMarkup({ name: 'contractDocumentPath', id: 'form-contract-doc', label: 'Contract document / folder (optional)', category: 'contracts', allowFolder: true })}
      <section class="repeatable-section field-wide">
        <div class="repeatable-heading">
          <div><h3>Stations (GA-027)</h3><p>Add one or more stations before saving this organization.</p></div>
          <button class="button button-quiet" type="button" data-add-row="org-station" style="color:#015d7d;border-color:#cbdce6">+ Add station</button>
        </div>
        <div id="org-station-rows" class="repeatable-list">${orgStationRowMarkup(0)}</div>
      </section>
      <div class="dialog-actions field-wide"><button class="button button-quiet" type="button" data-dialog-cancel>Cancel</button><button class="button button-primary" type="submit">Create organization &amp; stations</button></div>
    </form>`;
  } else if (kind === 'station') {
    title = 'Add station';
    content = `<form class="dialog-form" data-action-form="station">
      ${organizations}
      <div class="field"><label for="form-station-code">Station code</label><input id="form-station-code" name="stationCode" maxlength="10" required></div>
      <div class="field"><label for="form-station-city">City</label><input id="form-station-city" name="city" maxlength="100" required></div>
      <div class="field field-wide"><label for="form-station-name">Station name (optional)</label><input id="form-station-name" name="stationName" maxlength="150"></div>
      <div class="dialog-actions field-wide"><button class="button button-quiet" type="button" data-dialog-cancel>Cancel</button><button class="button button-primary" type="submit">Create station</button></div>
    </form>`;
  } else if (kind === 'edit-station') {
    const st = state.data.stations.find((s) => String(value(s, 'stationId')) === String(arg)) || state.activeStationDetail?.station;
    if (!st) return notify('Station record not found.', true);
    title = `Edit station — ${value(st, 'stationCode')}`;
    content = `<form class="dialog-form" data-action-form="edit-station" data-id="${escapeHtml(arg)}">
      <div class="field"><label for="form-edit-st-code">Station code</label><input id="form-edit-st-code" name="stationCode" maxlength="10" value="${escapeHtml(value(st, 'stationCode'))}" required></div>
      <div class="field"><label for="form-edit-st-city">City</label><input id="form-edit-st-city" name="city" maxlength="100" value="${escapeHtml(value(st, 'city'))}" required></div>
      <div class="field field-wide"><label for="form-edit-st-name">Station name</label><input id="form-edit-st-name" name="stationName" maxlength="150" value="${escapeHtml(value(st, 'stationName') || '')}"></div>
      <div class="dialog-actions field-wide"><button class="button button-quiet" type="button" data-dialog-cancel>Cancel</button><button class="button button-primary" type="submit">Save station details</button></div>
    </form>`;
  } else if (kind === 'station-status') {
    const [stationId, nextActive] = String(arg).split(':');
    const activating = nextActive === 'true';
    title = `${activating ? 'Activate' : 'Deactivate'} station`;
    content = `<form class="dialog-form" data-action-form="station-status" data-id="${escapeHtml(stationId)}" data-next-active="${escapeHtml(nextActive)}">
      <p class="form-help field-wide">Station Active/Inactive status is recorded independently of CAASL Approval History with the date, QA user, and reason.</p>
      <div class="field field-wide"><label for="form-st-reason">Reason for status change (required)</label><textarea id="form-st-reason" name="reason" maxlength="500" rows="3" required placeholder="Explain why this station is being ${activating ? 'activated' : 'deactivated'}"></textarea></div>
      <div class="dialog-actions field-wide"><button class="button button-quiet" type="button" data-dialog-cancel>Cancel</button><button class="button button-primary" type="submit">${activating ? 'Activate station' : 'Deactivate station'}</button></div>
    </form>`;
  } else if (kind === 'reference') {
    title = `Add ${arg === 'issuing-naas' ? 'issuing authority' : arg === 'aircraft-types' ? 'aircraft type' : 'freeze reason'}`;
    content = `<form class="dialog-form" data-action-form="reference" data-list="${escapeHtml(arg)}"><div class="field field-wide"><label for="form-reference-value">${arg === 'issuing-naas' ? 'Authority code' : 'Value'}</label><input id="form-reference-value" name="value" maxlength="200" required></div>${arg === 'issuing-naas' ? '<div class="field field-wide"><label for="form-reference-description">Authority name</label><input id="form-reference-description" name="description" maxlength="200" required></div>' : ''}<div class="dialog-actions field-wide"><button class="button button-quiet" type="button" data-dialog-cancel>Cancel</button><button class="button button-primary" type="submit">Add value</button></div></form>`;
  } else if (kind === 'material') {
    title = 'Upload training material edition';
    content = `<form class="dialog-form" data-action-form="material">
      <div class="field field-wide"><label for="form-material-title">Material title</label><input id="form-material-title" name="title" maxlength="200" required></div>
      <div class="field"><label for="form-module-type">Module type</label><select id="form-module-type" name="moduleType" required><option value="Procedures">Procedures (Global)</option><option value="Refresher">Refresher (Global)</option><option value="Adhoc">Adhoc (Org/Station Scoped)</option></select></div>
      <div class="field"><label for="form-edition">Edition</label><input id="form-edition" name="edition" maxlength="30" required placeholder="e.g. Rev 4.0"></div>
      <div class="field"><label for="form-effective-date">Effective date</label><input id="form-effective-date" name="effectiveDate" type="date" value="${today}"></div>
      <div class="field"><label for="form-supplementary">Material classification</label><select id="form-supplementary" name="isSupplementary"><option value="false">Primary module material</option><option value="true">Supplementary material</option></select></div>
      <div id="adhoc-scope-fields" class="form-grid" hidden>
        ${organizationField(true)}
        <div class="field"><label for="form-station">Station scope (optional)</label><select id="form-station" name="stationId"><option value="">All stations in org</option></select></div>
      </div>
      ${pickerMarkup({ name: 'filePath', id: 'form-file-path', label: 'Training material file or folder (GA-024)', category: 'materials', required: true, allowFolder: true })}
      <div class="dialog-actions field-wide"><button class="button button-quiet" type="button" data-dialog-cancel>Cancel</button><button class="button button-primary" type="submit">Upload &amp; notify AMOs</button></div>
    </form>`;
  } else if (kind === 'freeze') {
    title = 'Freeze staff authorization';
    const reasons = state.data.freezeReasons.filter((item) => value(item, 'isActive'));
    content = `<form class="dialog-form" data-action-form="freeze" data-id="${escapeHtml(arg)}"><div class="field field-wide"><label for="form-freeze-reason">Freeze reason</label><select id="form-freeze-reason" name="freezeReasonId" required>${optionMarkup(reasons, 'id', 'name')}</select></div><div class="field field-wide"><label for="form-freeze-notes">Notes</label><textarea id="form-freeze-notes" name="notes" maxlength="500" rows="3"></textarea></div><div class="dialog-actions field-wide"><button class="button button-quiet" type="button" data-dialog-cancel>Cancel</button><button class="button button-primary" type="submit">Freeze staff</button></div></form>`;
  } else if (kind === 'unfreeze') {
    title = 'Unfreeze staff authorization';
    content = `<form class="dialog-form" data-action-form="unfreeze" data-id="${escapeHtml(arg)}"><div class="field field-wide"><label for="form-unfreeze-notes">Reason for unfreezing</label><textarea id="form-unfreeze-notes" name="notes" maxlength="500" rows="3"></textarea></div><div class="dialog-actions field-wide"><button class="button button-quiet" type="button" data-dialog-cancel>Cancel</button><button class="button button-primary" type="submit">Unfreeze staff</button></div></form>`;
  } else if (kind === 'doc-action') {
    const [action, docId] = String(arg).split(':');
    const verb = action.charAt(0).toUpperCase() + action.slice(1);
    title = `${verb} controlled document`;
    content = `<form class="dialog-form" data-action-form="doc-action" data-doc-op="${escapeHtml(action)}" data-id="${escapeHtml(docId)}">
      <p class="form-help field-wide">Controlled action (${verb}) is restricted to Admin QA and recorded in the permanent audit trail.</p>
      <div class="field field-wide"><label for="form-doc-reason">Reason for ${escapeHtml(action)} (required)</label><textarea id="form-doc-reason" name="reason" maxlength="500" rows="3" required></textarea></div>
      <div class="dialog-actions field-wide"><button class="button button-quiet" type="button" data-dialog-cancel>Cancel</button><button class="button ${action === 'void' ? 'action-button reject' : 'button-primary'}" type="submit">Confirm ${escapeHtml(action)}</button></div>
    </form>`;
  }

  showDialog(title, content);
  populateOperationalOptions();
}

function populateOperationalOptions() {
  const organizationId = $('#form-organization')?.value;
  const scopedItems = (items) => isAdmin() && organizationId
    ? items.filter((item) => String(value(item, 'organizationId')) === organizationId)
    : items;
  const station = $('#form-station');
  if (station) station.innerHTML = optionMarkup(scopedItems(state.data.stations), 'stationId', (item) => `${value(item, 'stationCode')} · ${value(item, 'city')}`);
  const trainer = $('#form-trainer');
  if (trainer) {
    const trainers = scopedItems(state.data.staff).filter((item) => value(item, 'isTrainer') && value(item, 'isActive') && !value(item, 'isFrozen') && value(item, 'reviewStatus') === 'Approved');
    trainer.innerHTML = optionMarkup(trainers, 'staffId', (item) => `${value(item, 'fullName')} · ${value(item, 'staffNumber')}`);
  }
  const attendees = $('#form-attendees');
  if (attendees) {
    const staff = scopedItems(state.data.staff).filter((item) => value(item, 'isActive') && !value(item, 'isFrozen') && value(item, 'reviewStatus') === 'Approved');
    attendees.innerHTML = optionMarkup(staff, 'staffId', (item) => `${value(item, 'fullName')} · ${value(item, 'staffNumber')}`, '', false);
  }
  if ($('#aml-rows')) syncAmlLinks();
}

function renderPage() {
  $('#review-count').textContent = state.data.review.length;
  $('#review-count').hidden = !state.data.review.length || !isInternal();

  if (state.page === 'overview') {
    pageContent.innerHTML = renderOverview();
    return;
  }
  if (state.page === 'station-detail') {
    pageContent.innerHTML = renderStationDetailPage();
    return;
  }

  let title = '';
  let description = '';
  let headers = [];
  let rows = [];
  let search = true;
  let actions = '';
  let filterBar = '';
  let topBar = '';

  if (state.page === 'staff') {
    title = 'Certifying staff';
    description = 'Staff authorization, verification, licences, scopes, signatures/stamps, and inline certificates.';
    headers = ['Staff member', 'Organization · station', 'Email', 'Status', 'Verification', 'Certificates', 'Designation', 'Actions'];
    topBar = renderStationFilterBar(true);
    filterBar = renderStaffFilterBar();
    const displayed = getDisplayedStaff();
    rows = staffRows(displayed, isAdmin(), true);
    const eligibleCount = displayed.filter((s) => value(s, 'reviewStatus') === 'Approved' && value(s, 'isActive')).length;
    actions = `
      ${isAdmin() || isAmo() ? '<button class="button button-primary" data-open-form="staff">Add staff</button>' : ''}
      ${isAdmin() || isAmo() ? `<button class="button button-quiet" data-verify-all style="color:#015d7d;border-color:#cbdce6">Verify all (${eligibleCount})</button>` : ''}
      ${isAdmin() ? '<button class="button button-quiet" data-run-overdue-check style="color:#b94a0b;border-color:#f1c9b5">Check overdue</button>' : ''}
      ${isAdmin() ? '<button class="button button-quiet" data-register style="color:#015d7d;border-color:#cbdce6">Print / PDF register</button>' : ''}`;
  } else if (state.page === 'training') {
    title = 'Training sessions';
    description = 'Recorded procedures training sessions, module acknowledgments, and review status.';
    headers = ['Organization · station', 'Session date', 'Trainer', 'Summary', 'Status', 'Actions'];
    topBar = renderStationFilterBar(true);
    const scoped = state.data.training.filter((item) => stationMatches(value(item, 'stationId')));
    rows = trainingRows(filtered(scoped, ['organizationAbbreviation', 'stationCode', 'trainerName', 'status']));
    if (isAdmin() || isAmo()) actions = '<button class="button button-primary" data-open-form="training">Log session</button>';
  } else if (state.page === 'trainer-nominations') {
    title = 'Trainer nominations';
    description = 'Nominate eligible staff and track QA-issued authorization letters.';
    headers = ['Staff member', 'Organization', 'Status', 'Submitted', 'Letter number', 'Letter'];
    const scoped = state.data.nominations.filter((item) => stationMatches(value(item, 'stationId')));
    rows = nominationRows(filtered(scoped, ['staffName', 'staffNumber', 'organizationAbbreviation', 'status', 'authorizationLetterNumber']));
    if (isAmo() || isAdmin()) actions = '<button class="button button-primary" data-open-form="nomination">Nominate trainer</button>';
  } else if (state.page === 'approvals') {
    title = 'CAASL approvals';
    description = 'Approval references, expiry tracking, and Stop-Work Notice workflow (informational only — never auto-freezes records).';
    headers = ['Organization', 'Reference', 'Valid to', 'Remaining', 'Status', 'Actions'];
    rows = approvalRows(filtered(state.data.approvals, ['organizationAbbreviation', 'referenceNumber', 'status']));
    if (isAdmin()) {
      actions = '<button class="button button-quiet" data-run-expiry-check style="color:#a6022a;border-color:#f1c9d1">Run expiry / Stop-Work check</button><button class="button button-primary" data-open-form="approval">Add approval</button>';
    }
  } else if (state.page === 'training-materials') {
    const materials = state.data.materials.filter((item) => (!isAmo() || value(item, 'isActive') !== false) && stationMatches(value(item, 'stationId')));
    const headerAction = isAdmin() ? '<button class="button button-primary" data-material-add>Upload training material</button>' : '';
    const grouped = ['Procedures', 'Refresher', 'Adhoc'].map((moduleType) => {
      const items = materials.filter((item) => value(item, 'moduleType') === moduleType);
      const cards = items.map((item) => {
        const mId = escapeHtml(value(item, 'materialId'));
        const scopeLabel = moduleType !== 'Adhoc'
          ? 'Global (all AMOs)'
          : `${value(item, 'organizationAbbreviation') || 'All orgs'}${value(item, 'stationCode') ? ` · ${value(item, 'stationCode')}` : ''}`;
        const adminBtns = isAdmin() && !value(item, 'isCurrent')
          ? `<button class="action-button" data-material-current="${mId}">Set current</button>` : '';
        return `<tr>
          <td><strong>${escapeHtml(value(item, 'title'))}</strong><small class="table-subtext">${escapeHtml(value(item, 'edition') || 'Edition')}</small></td>
          <td>${escapeHtml(scopeLabel)}</td>
          <td>${escapeHtml(value(item, 'effectiveDate') ? formatDate(value(item, 'effectiveDate')) : '—')}</td>
          <td>${value(item, 'isSupplementary') ? statusPill('Supplementary') : statusPill('Primary')}</td>
          <td><div class="row-actions">
            <button type="button" class="action-button" data-preview-material="${mId}" data-title="${escapeHtml(value(item, 'title'))}">Preview</button>
            <a class="action-button" href="/api/training-materials/${mId}/file" target="_blank" rel="noopener">Open</a>
            <a class="action-button" href="/api/training-materials/${mId}/file?download=true" target="_blank" rel="noopener">Download</a>
            ${adminBtns}
          </div></td>
        </tr>`;
      }).join('');
      const sectionName = moduleType === 'Adhoc' ? 'Adhoc Training (Scoped)' : moduleType === 'Refresher' ? 'Procedures Refresher (Global)' : 'Procedures Training (Global)';
      return `<section class="content-panel"><div class="panel-heading"><div><h2>${sectionName}</h2><p>${items.length} available material${items.length === 1 ? '' : 's'}</p></div></div>${tableMarkup(['Title', 'Scope', 'Effective date', 'Type', 'Actions'], cards ? [cards] : [], 'No materials available in your scope.')}</section>`;
    }).join('');
    pageContent.innerHTML = `<div class="page-heading"><div><p class="eyebrow">AEROAUTH / TRAINING</p><h1>Training materials</h1><p>${isAmo() ? 'Read-only organization & station scoped training library — preview, open and download.' : 'Training material library maintained by Admin QA.'}</p></div>${headerAction}</div>${renderStationFilterBar(false)}${grouped}`;
    return;
  } else if (state.page === 'documents') {
    title = 'Documents';
    description = isAdmin()
      ? 'Controlled document archive — Admin QA may open, download, resend, reissue or void.'
      : 'Controlled document archive (read-only) — open and download your issued PDFs.';
    headers = ['Reference', 'Type', 'Org', 'Staff member', 'Issued', 'Status', 'Actions'];
    const df = state.docFilters;
    filterBar = `<div class="filter-bar">
      <select class="filter-select" data-doc-filter="documentType">
        <option value="">All types</option>
        <option value="Certificate" ${df.documentType === 'Certificate' ? 'selected' : ''}>Certificates</option>
        <option value="TrainerLetter" ${df.documentType === 'TrainerLetter' ? 'selected' : ''}>Trainer letters</option>
        <option value="Register" ${df.documentType === 'Register' ? 'selected' : ''}>Staff registers</option>
      </select>
      <select class="filter-select" data-doc-filter="status">
        <option value="">All statuses</option>
        <option value="Issued" ${df.status === 'Issued' ? 'selected' : ''}>Issued</option>
        <option value="Superseded" ${df.status === 'Superseded' ? 'selected' : ''}>Superseded</option>
        <option value="VOID" ${df.status === 'VOID' ? 'selected' : ''}>VOID</option>
      </select>
    </div>`;
    const list = filtered(state.data.documents, ['referenceNumber', 'staffName', 'staffNumber', 'documentType', 'organizationAbbreviation'])
      .filter((d) => !df.documentType || value(d, 'documentType') === df.documentType)
      .filter((d) => !df.status || value(d, 'status') === df.status);
    rows = documentRows(list);
  } else if (state.page === 'review') {
    title = 'Review queue';
    description = 'Inspect complete submissions (including attendees, modules, evidence, and supporting documents) before approval.';
    headers = ['Item type', 'Submission', 'Organization ID', 'Submitted', 'Action'];
    rows = reviewRows(filtered(state.data.review, ['itemType', 'description', 'organizationId']));
    search = false;
  } else if (state.page === 'audit') {
    title = 'Audit trail';
    description = 'Append-only administrative and document actions recorded by the portal.';
    headers = ['Date', 'Performed by', 'Action', 'Staff member', 'Notes'];
    rows = filtered(state.data.audit, ['performedBy', 'actionType', 'staffName', 'notes']).map((item) => `<tr><td>${formatDateTime(value(item, 'actionAt'))}</td><td>${escapeHtml(value(item, 'performedBy'))}</td><td>${escapeHtml(value(item, 'actionType'))}</td><td>${escapeHtml(value(item, 'staffName') || '—')}</td><td>${escapeHtml(value(item, 'notes') || '—')}</td></tr>`);
    search = false;
  } else if (state.page === 'reference-data') {
    pageContent.innerHTML = renderReferenceData();
    return;
  } else {
    title = 'Organizations';
    description = 'Organizations and stations visible within your account scope. Click any station to view its lifetime history.';
    headers = ['Organization', 'Abbreviation', 'Stations (click for detail)', 'Quality contact', 'Contract period', 'Status'];
    rows = filtered(state.data.organizations, ['name', 'abbreviation', 'qualityContactName', 'qualityContactEmail']).map((item) => {
      const orgId = value(item, 'organizationId');
      const orgStations = state.data.stations.filter((st) => String(value(st, 'organizationId')) === String(orgId));
      const stationPills = orgStations.length
        ? orgStations.map((st) => `<button type="button" class="station-pill-btn ${value(st, 'isActive') ? '' : 'inactive'}" data-open-station="${escapeHtml(value(st, 'stationId'))}" title="Open ${escapeHtml(value(st, 'city'))} lifetime history">${escapeHtml(value(st, 'stationCode'))}${value(st, 'isActive') ? '' : ' (off)'}</button>`).join('')
        : '—';
      return `<tr>
        <td><strong>${escapeHtml(value(item, 'name'))}</strong><small class="table-subtext">${escapeHtml(value(item, 'staffCount') || 0)} staff</small></td>
        <td>${escapeHtml(value(item, 'abbreviation'))}</td>
        <td>${stationPills}</td>
        <td>${escapeHtml(value(item, 'qualityContactName') || value(item, 'qualityContactEmail') || '—')}</td>
        <td>${formatDate(value(item, 'contractStart'))} – ${formatDate(value(item, 'contractEnd'))}</td>
        <td>${statusPill(value(item, 'isActive') ? 'Active' : 'Inactive')}</td>
      </tr>`;
    });
    if (isAdmin()) actions = '<button class="button button-primary" data-open-form="organization">Add organization</button><button class="button button-quiet" data-open-form="station" style="color:#015d7d;border-color:#cbdce6">Add station</button>';
  }

  pageContent.innerHTML = `${topBar}${sectionHeading(title, description, search, `${rows.length} record${rows.length === 1 ? '' : 's'}`, actions, filterBar)}${tableMarkup(headers, rows, `No ${title.toLowerCase()} found.`)}</div>`;
  const input = $('#table-search');
  if (input) {
    input.value = state.query;
    input.addEventListener('input', () => {
      state.query = input.value;
      renderPage();
      const restored = $('#table-search');
      if (restored) { restored.focus(); restored.setSelectionRange(state.query.length, state.query.length); }
    });
  }
}

async function handleReview(button, forcedComment = null) {
  const decision = button.dataset.review === 'approve' ? 'Approved' : 'Rejected';
  const comment = forcedComment !== null
    ? forcedComment
    : (decision === 'Rejected' ? window.prompt('Add a reason for rejection (required):') : '');
  if (decision === 'Rejected' && !comment?.trim()) return notify('A comment is required when rejecting.', true);
  button.disabled = true;
  try {
    const result = await api(`/api/review/${encodeURIComponent(button.dataset.type)}/${encodeURIComponent(button.dataset.id)}`, {
      method: 'PUT', body: JSON.stringify({ decision, comment: comment || null })
    });
    const letter = value(result, 'authorizationLetterNumber');
    const certCount = value(result, 'certificateCount');
    if ($('#record-dialog')?.open) $('#record-dialog').close();
    notify(letter
      ? `Approved. Authorization letter ${letter} issued.`
      : certCount !== undefined
        ? `Approved. ${certCount} individual module certificate(s) issued.`
        : `Submission ${decision.toLowerCase()}.`);
    await loadData();
  } catch (error) {
    notify(error.message, true);
    button.disabled = false;
  }
}

/** GA-025: Full submission inspection modal before Admin QA approves/rejects */
async function inspectReviewItem(type, id) {
  try {
    if (type.toLowerCase().includes('training')) {
      const details = await api(`/api/training-sessions/${encodeURIComponent(id)}`);
      const s = value(details, 'session') || {};
      const modules = value(details, 'modules') || [];
      const attendees = value(details, 'attendees') || [];
      const acks = value(details, 'acknowledgments') || [];

      const modRows = modules.map((m) => `<tr>
        <td><strong>${escapeHtml(value(m, 'title'))}</strong></td>
        <td>${escapeHtml(value(m, 'moduleType'))}</td>
        <td>${escapeHtml(value(m, 'edition'))}</td>
        <td>${value(m, 'isSupplementary') ? statusPill('Supplementary') : statusPill('Primary')}</td>
        <td><a class="action-button" href="/api/training-materials/${escapeHtml(value(m, 'materialId'))}/file" target="_blank" rel="noopener">Preview</a></td>
      </tr>`);
      const attRows = attendees.map((a) => {
        const ackCount = acks.filter((k) => Number(value(k, 'attendeeId')) === Number(value(a, 'attendeeId'))).length;
        return `<tr>
          <td><strong>${escapeHtml(value(a, 'fullName'))}</strong><small class="table-subtext">${escapeHtml(value(a, 'staffNumber'))}</small></td>
          <td>${escapeHtml(value(a, 'email') || '—')}</td>
          <td>${statusPill(value(a, 'attendanceStatus') || 'Present')}</td>
          <td>${ackCount} / ${modules.length} acknowledged</td>
        </tr>`;
      });
      const expectedCerts = acks.length;
      const decisionBar = isAdmin() && value(s, 'status') === 'Pending'
        ? `<div class="review-decision-bar">
            <label for="inspect-comment"><strong>QA Review Comment</strong> (required if rejecting)</label>
            <textarea id="inspect-comment" placeholder="Optional for approval, required for rejection"></textarea>
            <div class="review-decision-actions">
              <button class="action-button reject" data-inspect-decide="reject" data-type="${escapeHtml(type)}" data-id="${escapeHtml(id)}">Reject submission</button>
              <button class="button button-primary" data-inspect-decide="approve" data-type="${escapeHtml(type)}" data-id="${escapeHtml(id)}">Approve &amp; issue ${expectedCerts} certificate(s)</button>
            </div>
          </div>`
        : '';

      showDialog(`Inspect Training Session #${id}`, `
        <div class="detail-summary">
          <strong>${escapeHtml(value(s, 'organizationName'))} (${escapeHtml(value(s, 'organizationAbbreviation'))}) · ${escapeHtml(value(s, 'stationCode'))}</strong>
          <span>Date: ${formatDate(value(s, 'sessionDate'))} · Venue: ${escapeHtml(value(s, 'venue') || '—')} · Submitted by: ${escapeHtml(value(s, 'submittedByName') || '—')}</span>
          <span>Trainer: <strong>${escapeHtml(value(s, 'trainerName'))}</strong> (${escapeHtml(value(s, 'trainerStaffNumber'))}) · ${escapeHtml(value(s, 'trainerEmail') || 'No email')}</span>
          <span>${statusPill(value(s, 'status'))} ${value(s, 'attendanceSheetPath') ? `· <a href="${escapeHtml(value(s, 'attendanceSheetPath'))}" target="_blank" rel="noopener">Open attendance sheet</a>` : ''}</span>
        </div>
        <section class="detail-section"><h3>Modules &amp; Materials (${modules.length})</h3>${tableMarkup(['Title', 'Type', 'Edition', 'Class', 'Material'], modRows, 'No modules attached.')}</section>
        <section class="detail-section"><h3>Attendees &amp; Acknowledgments (${attendees.length})</h3>${tableMarkup(['Attendee', 'Email', 'Attendance', 'Acknowledgments'], attRows, 'No attendees.')}</section>
        ${decisionBar}
      `);
    } else if (type.toLowerCase() === 'staff') {
      await showStaffDetails(id, true);
    } else if (type.toLowerCase().includes('nomination')) {
      const details = await api(`/api/trainer-nominations/${encodeURIComponent(id)}`);
      const n = value(details, 'nomination') || {};
      const evidence = value(details, 'evidence') || [];
      const evRows = evidence.map((e) => `<tr><td>${escapeHtml(value(e, 'basis'))}</td><td>${escapeHtml(value(e, 'documentName') || value(e, 'documentPath'))}</td><td><a class="action-button" href="${escapeHtml(value(e, 'documentPath'))}" target="_blank" rel="noopener">Open</a></td></tr>`);
      const decisionBar = isAdmin() && value(n, 'status') === 'Pending'
        ? `<div class="review-decision-bar">
            <label for="inspect-comment"><strong>QA Review Comment</strong></label>
            <textarea id="inspect-comment" placeholder="Optional for approval, required for rejection"></textarea>
            <div class="review-decision-actions">
              <button class="action-button reject" data-inspect-decide="reject" data-type="${escapeHtml(type)}" data-id="${escapeHtml(id)}">Reject</button>
              <button class="button button-primary" data-inspect-decide="approve" data-type="${escapeHtml(type)}" data-id="${escapeHtml(id)}">Approve &amp; issue letter</button>
            </div>
          </div>`
        : '';
      showDialog(`Inspect Trainer Nomination #${id}`, `
        <div class="detail-summary"><strong>${escapeHtml(value(n, 'staffName'))} (${escapeHtml(value(n, 'staffNumber'))})</strong><span>${escapeHtml(value(n, 'organizationName'))} · ${escapeHtml(value(n, 'stationCode'))}</span><span>${statusPill(value(n, 'status'))}</span></div>
        <section class="detail-section"><h3>Prerequisite Evidence (${evidence.length})</h3>${tableMarkup(['Basis', 'Document', 'Action'], evRows, 'No evidence attached.')}</section>
        ${decisionBar}
      `);
    } else {
      showDialog(`Inspect ${type} #${id}`, `<div class="detail-summary"><strong>Pending ${escapeHtml(type)} #${escapeHtml(id)}</strong></div>${isAdmin() ? `<div class="review-decision-bar"><label for="inspect-comment"><strong>QA Review Comment</strong></label><textarea id="inspect-comment"></textarea><div class="review-decision-actions"><button class="action-button reject" data-inspect-decide="reject" data-type="${escapeHtml(type)}" data-id="${escapeHtml(id)}">Reject</button><button class="button button-primary" data-inspect-decide="approve" data-type="${escapeHtml(type)}" data-id="${escapeHtml(id)}">Approve</button></div></div>` : ''}`);
    }
  } catch (err) {
    notify(err.message, true);
  }
}

async function showStaffDetails(id, showReviewControls = false) {
  try {
    const details = await api(`/api/staff/${encodeURIComponent(id)}`);
    state.staffDetails = details;
    const staff = value(details, 'staff') || {};
    const amls = value(details, 'aml') || [];
    const scopes = value(details, 'scope') || [];
    const docs = value(details, 'documents') || [];
    const amlRows = amls.map((item) => `<tr><td>${escapeHtml(value(item, 'naaCode'))}</td><td>${escapeHtml(value(item, 'amlNumber'))}</td><td>${formatDate(value(item, 'issueDate'))}</td><td>${formatDate(value(item, 'expiryDate'))}</td></tr>`);
    const scopeRows = scopes.map((item) => {
      const endAction = isAdmin() && !value(item, 'effectiveTo') && value(item, 'reviewStatus') === 'Approved'
        ? `<button class="action-button" data-scope-end="${escapeHtml(value(item, 'scopeId'))}">End scope</button>` : '—';
      return `<tr><td>${escapeHtml(value(item, 'aircraftType'))}</td><td>${escapeHtml(value(item, 'category'))}</td><td>${escapeHtml(value(item, 'level'))}</td><td>${escapeHtml(value(item, 'scopeBasis'))}</td><td>${escapeHtml(value(item, 'location') || '—')}</td><td>${formatDate(value(item, 'effectiveFrom'))} – ${formatDate(value(item, 'effectiveTo'))}</td><td>${statusPill(value(item, 'reviewStatus'))}</td>${isAdmin() ? `<td>${endAction}</td>` : ''}</tr>`;
    });
    const docRows = docs.map((d) => {
      const docId = value(d, 'documentArchiveId');
      return `<tr><td><strong>${escapeHtml(value(d, 'referenceNumber'))}</strong></td><td>${escapeHtml(value(d, 'documentType'))}</td><td>${formatDate(value(d, 'issuedAt'))}</td><td>${statusPill(value(d, 'status'))}</td><td><div class="row-actions"><a class="action-button" href="/api/documents/${escapeHtml(docId)}/open" target="_blank" rel="noopener">Open</a><a class="action-button" href="/api/documents/${escapeHtml(docId)}/open?download=true" target="_blank" rel="noopener">Download</a></div></td></tr>`;
    });

    const scopeHeaders = isAdmin()
      ? ['Aircraft', 'Category', 'Level', 'Basis', 'Location', 'Effective period', 'Review', 'Action']
      : ['Aircraft', 'Category', 'Level', 'Basis', 'Location', 'Effective period', 'Review'];
    const canAddScope = (isAdmin() || isAmo()) && value(staff, 'reviewStatus') === 'Approved' && value(staff, 'isActive') && !value(staff, 'isFrozen');
    const decisionBar = showReviewControls && isAdmin() && value(staff, 'reviewStatus') === 'Pending'
      ? `<div class="review-decision-bar">
          <label for="inspect-comment"><strong>QA Review Comment</strong></label>
          <textarea id="inspect-comment" placeholder="Optional for approval, required for rejection"></textarea>
          <div class="review-decision-actions">
            <button class="action-button reject" data-inspect-decide="reject" data-type="Staff" data-id="${escapeHtml(id)}">Reject staff</button>
            <button class="button button-primary" data-inspect-decide="approve" data-type="Staff" data-id="${escapeHtml(id)}">Approve staff</button>
          </div>
        </div>`
      : '';

    const sigUrl = value(staff, 'signaturePath') ? `/api/staff/${escapeHtml(id)}/signature` : '';
    const stampUrl = value(staff, 'stampPath') ? `/api/staff/${escapeHtml(id)}/stamp` : '';

    showDialog('Staff authorization details', `
      <div class="detail-summary">
        <strong>${escapeHtml(value(staff, 'fullName'))}</strong>
        <span>${escapeHtml(value(staff, 'staffNumber'))} · ${escapeHtml(value(staff, 'organizationAbbreviation'))} · ${escapeHtml(value(staff, 'stationCode'))}${value(staff, 'jobTitle') ? ` · ${escapeHtml(value(staff, 'jobTitle'))}` : ''}</span>
        <span>${escapeHtml(value(staff, 'email') || 'No email')} ${value(staff, 'phone') ? `· ${escapeHtml(value(staff, 'phone'))}` : ''} · Last verified: ${value(staff, 'lastVerifiedDate') ? formatDate(value(staff, 'lastVerifiedDate')) : 'Never'}</span>
        <span>${statusPill(value(staff, 'isFrozen') ? 'Frozen' : value(staff, 'authorizationStatus') || value(staff, 'reviewStatus'))} ${statusPill(value(staff, 'verificationStatus') || 'Pending')}</span>
      </div>
      <section class="detail-section">
        <h3>Signature, Stamp Number &amp; Stamp Specimen (GA-008)</h3>
        <div class="specimen-grid">
          <div class="specimen-card"><strong>Signature Specimen</strong>${sigUrl ? `<img src="${sigUrl}" alt="Staff signature">` : '<span class="specimen-empty">Not uploaded</span>'}</div>
          <div class="specimen-card"><strong>Stamp Number</strong><div style="font-size:15px;font-weight:800;color:#015d7d">${escapeHtml(value(staff, 'stampNumber') || 'Not recorded')}</div></div>
          <div class="specimen-card"><strong>Stamp Specimen Image</strong>${stampUrl ? `<img src="${stampUrl}" alt="Stamp specimen">` : '<span class="specimen-empty">Not uploaded</span>'}</div>
        </div>
      </section>
      <section class="detail-section">
        <div class="panel-heading" style="padding:0 0 10px"><h3>Aircraft maintenance licences</h3>${(isAdmin() || isAmo()) ? `<button class="action-button" data-aml-add="${escapeHtml(id)}">+ Add licence</button>` : ''}</div>
        ${tableMarkup(['Issuing authority', 'AML number', 'Issued', 'Expires'], amlRows, 'No aircraft maintenance licences recorded.')}
      </section>
      <section class="detail-section">
        <div class="panel-heading" style="padding:0 0 10px"><h3>Authorized scope</h3>${canAddScope ? '<button class="button button-primary" data-scope-add>+ Add scope</button>' : ''}</div>
        ${tableMarkup(scopeHeaders, scopeRows, 'No authorization scope recorded.')}
      </section>
      <section class="detail-section">
        <h3>Certificates &amp; Documents (${docs.length})</h3>
        ${tableMarkup(['Reference', 'Type', 'Issued', 'Status', 'Actions'], docRows, 'No documents issued yet.')}
      </section>
      ${decisionBar}
    `);
  } catch (error) {
    notify(error.message, true);
  }
}

async function showTrainingDetails(id) {
  try {
    const details = await api(`/api/training-sessions/${encodeURIComponent(id)}`);
    const session = value(details, 'session') || {};
    const modules = value(details, 'modules') || [];
    const attendees = value(details, 'attendees') || [];
    const acknowledgments = value(details, 'acknowledgments') || [];
    const certificates = value(details, 'certificates') || [];
    const moduleHeaders = modules.map((item) => `${value(item, 'title')} (${value(item, 'moduleType')})`);
    const rows = attendees.map((attendee) => {
      const attendeeId = value(attendee, 'attendeeId');
      const attCerts = certificates.filter((c) => Number(value(c, 'attendeeId')) === Number(attendeeId));
      const certCell = attCerts.length
        ? attCerts.map((c) => `<div><a class="action-button" href="/api/documents/${escapeHtml(value(c, 'documentArchiveId'))}/open" target="_blank" rel="noopener">${escapeHtml(value(c, 'certificateNumber'))} (${escapeHtml(value(c, 'moduleType'))})</a></div>`).join('')
        : escapeHtml(value(attendee, 'certificateNumber') || 'Not issued');
      const cells = modules.map((module) => {
        const moduleId = value(module, 'sessionModuleId');
        const done = acknowledgments.some((ack) => Number(value(ack, 'attendeeId')) === Number(attendeeId) && Number(value(ack, 'sessionModuleId')) === Number(moduleId));
        if (done) return `<td>${statusPill('Acknowledged')}</td>`;
        const button = (isAdmin() || isAmo()) && value(session, 'status') === 'Pending'
          ? `<button class="action-button" data-session-ack="${escapeHtml(id)}" data-attendee="${escapeHtml(attendeeId)}" data-module="${escapeHtml(moduleId)}">Acknowledge</button>`
          : statusPill('Pending');
        return `<td>${button}</td>`;
      }).join('');
      return `<tr><td><strong>${escapeHtml(value(attendee, 'fullName'))}</strong><small class="table-subtext">${escapeHtml(value(attendee, 'staffNumber'))}</small></td><td>${certCell}</td>${cells}</tr>`;
    });
    const headers = ['Attendee', 'Certificates (click to open PDF)', ...moduleHeaders];
    showDialog('Training session details', `
      <div class="detail-summary">
        <strong>${escapeHtml(value(session, 'trainerName'))} · ${escapeHtml(value(session, 'stationCode'))}</strong>
        <span>${formatDate(value(session, 'sessionDate'))}${value(session, 'venue') ? ` · ${escapeHtml(value(session, 'venue'))}` : ''}</span>
        <span>${statusPill(value(session, 'status'))} ${value(session, 'attendanceSheetPath') ? `· <a href="${escapeHtml(value(session, 'attendanceSheetPath'))}" target="_blank" rel="noopener">Attendance sheet</a>` : ''}</span>
      </div>
      <section class="detail-section">
        <h3>Attendee acknowledgments &amp; module certificates (${certificates.length} issued)</h3>
        ${tableMarkup(headers, rows, 'No attendees recorded.')}
      </section>
    `);
  } catch (error) {
    notify(error.message, true);
  }
}

async function showRemarks(approvalId) {
  try {
    const remarks = await api(`/api/caasl-approvals/${approvalId}/remarks`);
    const items = remarks.map((item) => `<article class="remark-item"><div><strong>${escapeHtml(value(item, 'user'))}</strong><time>${formatDateTime(value(item, 'createdAt'))}</time></div><p>${escapeHtml(value(item, 'remark'))}</p></article>`).join('');
    const form = isAdmin() ? `<form class="dialog-form" data-action-form="remark" data-id="${escapeHtml(approvalId)}"><div class="field field-wide"><label for="form-remark">Add remark</label><textarea id="form-remark" name="remark" maxlength="1000" rows="3" required></textarea></div><div class="dialog-actions field-wide"><button class="button button-primary" type="submit">Save remark</button></div></form>` : '';
    showDialog('CAASL approval remarks', `<div class="remarks-list">${items || '<div class="empty-state">No remarks recorded.</div>'}</div>${form}`);
  } catch (error) {
    notify(error.message, true);
  }
}

async function showTrainerLetter(id) {
  try {
    const letter = await api(`/api/trainer-nominations/${id}/letter`);
    const field = (key) => escapeHtml(value(letter, key));
    const docId = value(letter, 'documentArchiveId');
    showDialog('Trainer authorization letter', `
      <article class="letter-preview" id="letter-preview">
        <p class="eyebrow">SRI LANKAN AIRLINES LTD · ENGINEERING QA</p>
        <p class="letter-number">${field('authorizationLetterNumber')}</p>
        <h3>Trainer Authorization</h3>
        <p>This letter confirms that <strong>${field('staffName')}</strong> (Staff No. ${field('staffNumber')}) of ${field('organizationName')} is approved as a trainer for the organization's maintenance personnel.</p>
        <dl>
          <div><dt>Organization</dt><dd>${field('organizationAbbreviation')}</dd></div>
          <div><dt>Station</dt><dd>${field('stationCode')}</dd></div>
          <div><dt>Approved by</dt><dd>${field('approvedBy') || 'Admin QA'}</dd></div>
          <div><dt>Issued</dt><dd>${formatDate(value(letter, 'issuedAt'))}</dd></div>
        </dl>
        <p class="letter-signature">Quality Assurance<br>Engineering Department</p>
      </article>
      <div class="dialog-actions">
        <button class="button button-quiet" type="button" data-dialog-cancel>Close</button>
        ${docId ? `<a class="button button-quiet" style="color:#015d7d;border-color:#cbdce6" href="/api/documents/${escapeHtml(docId)}/open" target="_blank" rel="noopener">Open exact PDF</a>` : ''}
        <button class="button button-primary" type="button" data-print-letter>Print letter</button>
      </div>`);
  } catch (error) {
    notify(error.message, true);
  }
}

function printTrainerLetter() {
  const letter = $('#letter-preview');
  if (!letter) return;
  const printWindow = window.open('', '_blank');
  if (!printWindow) return notify('Allow pop-ups to print the authorization letter.', true);
  printWindow.document.write(`<!doctype html><html><head><title>Trainer Authorization</title><style>body{font:16px/1.6 Arial,sans-serif;color:#1f2937;padding:48px}article{max-width:760px;margin:auto}.eyebrow{color:#027499;font-weight:bold;letter-spacing:2px}.letter-number{font-weight:bold}.letter-signature{margin-top:64px}dl div{display:flex;gap:12px;margin:6px 0}dt{font-weight:bold;min-width:120px}dd{margin:0}</style></head><body>${letter.outerHTML}</body></html>`);
  printWindow.document.close();
  printWindow.focus();
  printWindow.print();
}

/** GA-011 & GA-020: Generate Register reflecting ALL active Staff & Scope filters + PDF Snapshot */
async function generateRegister() {
  try {
    const f = state.staffFilters;
    const payload = {
      organizationId: f.organizationId ? Number(f.organizationId) : null,
      stationIds: state.selectedStations.length ? state.selectedStations : null,
      search: state.query.trim() || null,
      status: f.status || null,
      verificationStatus: f.verificationStatus || null,
      aircraftTypeId: f.aircraftTypeId ? Number(f.aircraftTypeId) : null,
      scopeBasis: f.scopeBasis || null
    };
    const report = await api('/api/reports/certifying-staff-register', {
      method: 'POST',
      body: JSON.stringify(payload)
    });
    state.register = report;
    const entries = value(report, 'staff') || [];
    const pdfUrl = value(report, 'pdfUrl');
    const filterSummary = value(value(report, 'filter'), 'summary') || 'All eligible certifying staff';
    const rows = entries.map((entry) => {
      const staff = value(entry, 's') || {};
      const scopes = value(entry, 'scope') || [];
      const scopeText = scopes.map((scope) => `${value(scope, 'aircraftType')} ${value(scope, 'category')}/${value(scope, 'level')} · ${value(scope, 'scopeBasis')}`).join('; ');
      return `<tr><td>${escapeHtml(value(staff, 'fullName'))}</td><td>${escapeHtml(value(staff, 'organizationAbbreviation'))}</td><td>${escapeHtml(value(staff, 'stationCode'))}</td><td>${escapeHtml(scopeText || '—')}</td></tr>`;
    });
    showDialog('Certifying staff register snapshot', `
      <p class="register-reference">${escapeHtml(value(report, 'reference'))}</p>
      <p class="form-help">Generated ${formatDateTime(value(report, 'generatedAtUtc'))} · Filters: <strong>${escapeHtml(filterSummary)}</strong></p>
      ${tableMarkup(['Staff member', 'Organization', 'Station', 'Current scope'], rows, 'No eligible staff matched the active filters.')}
      <div class="dialog-actions">
        <button class="button button-quiet" type="button" data-dialog-cancel>Close</button>
        <a class="button button-quiet" style="color:#015d7d;border-color:#cbdce6" data-export-register>Export CSV</a>
        ${pdfUrl ? `<a class="button button-primary" href="${escapeHtml(pdfUrl)}" target="_blank" rel="noopener">Open PDF Snapshot</a><a class="button button-quiet" style="color:#015d7d;border-color:#cbdce6" href="${escapeHtml(pdfUrl)}?download=true" target="_blank" rel="noopener">Download PDF</a>` : ''}
      </div>`);
    prepareRegisterExport(report);
  } catch (error) {
    notify(error.message, true);
  }
}

function prepareRegisterExport(report) {
  const entries = value(report, 'staff');
  const link = $('#record-dialog-content [data-export-register]');
  if (!Array.isArray(entries) || !link) return;
  const quote = (item) => `"${String(item ?? '').replace(/"/g, '""')}"`;
  const lines = [['Reference', 'Staff member', 'Organization', 'Station', 'Aircraft type', 'Category', 'Level', 'Scope basis', 'Location', 'Effective from', 'Effective to'].map(quote).join(',')];
  const ref = value(report, 'reference') || '';
  entries.forEach((entry) => {
    const staff = value(entry, 's') || {};
    const scopes = value(entry, 'scope') || [];
    (scopes.length ? scopes : [{}]).forEach((scope) => lines.push([
      ref, value(staff, 'fullName'), value(staff, 'organizationAbbreviation'), value(staff, 'stationCode'),
      value(scope, 'aircraftType'), value(scope, 'category'), value(scope, 'level'), value(scope, 'scopeBasis'),
      value(scope, 'location'), value(scope, 'effectiveFrom'), value(scope, 'effectiveTo')
    ].map(quote).join(',')));
  });
  const filename = `${String(ref || 'certifying-staff-register').replace(/[<>:"/\\|?*\x00-\x1F]/g, '-')}.csv`;
  const url = URL.createObjectURL(new Blob([`\uFEFF${lines.join('\r\n')}`], { type: 'text/csv;charset=utf-8' }));
  if (registerExportUrl) URL.revokeObjectURL(registerExportUrl);
  registerExportUrl = url;
  link.href = url;
  link.download = filename;
}

/** GA-021: Confirm and bulk-verify ONLY the currently displayed staff records */
function confirmVerifyAll() {
  const displayed = getDisplayedStaff().filter((s) => value(s, 'reviewStatus') === 'Approved' && value(s, 'isActive'));
  if (!displayed.length) return notify('No approved active staff are currently displayed to verify.', true);
  const preview = displayed.slice(0, 8).map((s) => `<li>${escapeHtml(value(s, 'fullName'))} (${escapeHtml(value(s, 'staffNumber'))})</li>`).join('');
  const more = displayed.length > 8 ? `<li><em>…and ${displayed.length - 8} more displayed record(s)</em></li>` : '';
  showDialog('Confirm Verify All', `
    <div class="detail-summary">
      <strong>Verify ${displayed.length} currently displayed staff record(s)?</strong>
      <span>This confirmed action updates LastVerifiedDate to today and logs the verification for every eligible staff member currently shown on screen.</span>
    </div>
    <section class="detail-section"><ul style="margin:0;padding-left:18px;font-size:12px;line-height:1.8">${preview}${more}</ul></section>
    <div class="dialog-actions">
      <button class="button button-quiet" type="button" data-dialog-cancel>Cancel</button>
      <button class="button button-primary" type="button" id="confirm-verify-all-btn">Confirm &amp; verify ${displayed.length} staff</button>
    </div>`);
  $('#confirm-verify-all-btn')?.addEventListener('click', async (ev) => {
    ev.currentTarget.disabled = true;
    try {
      const result = await api('/api/staff/verify-all', {
        method: 'POST',
        body: JSON.stringify({ staffIds: displayed.map((s) => Number(value(s, 'staffId'))) })
      });
      $('#record-dialog').close();
      notify(`${value(result, 'verifiedCount')} displayed staff record(s) verified.`);
      await loadData();
    } catch (err) {
      notify(err.message, true);
      ev.currentTarget.disabled = false;
    }
  });
}

async function submitDialogForm(form) {
  const formType = form.dataset.actionForm;
  const formData = new FormData(form);
  let path = '';
  let method = 'POST';
  let body = {};

  if (formType === 'staff') {
    // Fix GA-009 bug: build compact AML array and remap DOM row indices -> compact indices!
    const aml = [];
    const domToCompact = new Map();
    const allAmlRows = [...form.querySelectorAll('.aml-row')];
    for (let i = 0; i < allAmlRows.length; i++) {
      const row = allAmlRows[i];
      const naaValue = row.querySelector('[name="naaId"]').value;
      const amlNumber = row.querySelector('[name="amlNumber"]').value.trim();
      const issueDate = row.querySelector('[name="issueDate"]').value;
      const expiryDate = row.querySelector('[name="expiryDate"]').value;
      if (!naaValue && !amlNumber && !issueDate && !expiryDate) continue;
      if (!naaValue || !amlNumber) return notify('Each licence needs an issuing authority and AML number.', true);
      domToCompact.set(String(i), aml.length);
      aml.push({ naaId: Number(naaValue), amlNumber, issueDate: issueDate || null, expiryDate: expiryDate || null });
    }
    const scope = [];
    for (const row of form.querySelectorAll('.scope-row')) {
      const basis = row.querySelector('[name="scopeBasis"]').value;
      const domAmlIdx = row.querySelector('[name="amlIndex"]').value;
      let compactIdx = null;
      if (basis === 'AMLEndorsed') {
        if (!domToCompact.has(domAmlIdx)) return notify('Each AML-endorsed scope needs a complete backing licence.', true);
        compactIdx = domToCompact.get(domAmlIdx);
      }
      scope.push({
        aircraftTypeId: Number(row.querySelector('[name="aircraftTypeId"]').value),
        scopeBasis: basis,
        amlIndex: compactIdx,
        category: row.querySelector('[name="category"]').value,
        level: row.querySelector('[name="level"]').value,
        location: row.querySelector('[name="location"]').value || null,
        effectiveFrom: row.querySelector('[name="effectiveFrom"]').value,
        effectiveTo: row.querySelector('[name="effectiveTo"]').value || null
      });
    }
    body = {
      organizationId: isAdmin() ? Number(formData.get('organizationId')) : null,
      stationId: Number(formData.get('stationId')),
      staffNumber: formData.get('staffNumber'),
      fullName: formData.get('fullName'),
      email: formData.get('email') || null,
      phone: formData.get('phone') || null,
      jobTitle: formData.get('jobTitle') || null,
      stampNumber: formData.get('stampNumber') || null,
      signaturePath: formData.get('signaturePath') || null,
      stampPath: formData.get('stampPath') || null,
      aml, scope
    };
    path = '/api/staff';
  } else if (formType === 'edit-staff') {
    method = 'PATCH';
    body = {
      fullName: formData.get('fullName'),
      stationId: Number(formData.get('stationId')),
      email: formData.get('email') || null,
      phone: formData.get('phone') || null,
      jobTitle: formData.get('jobTitle') || null,
      stampNumber: formData.get('stampNumber') || null,
      signaturePath: formData.get('signaturePath') || null,
      stampPath: formData.get('stampPath') || null,
      isActive: isAdmin() ? formData.get('isActive') === 'true' : null,
      notes: formData.get('notes')
    };
    path = `/api/staff/${encodeURIComponent(form.dataset.id)}`;
  } else if (formType === 'aml') {
    body = {
      naaId: Number(formData.get('naaId')),
      amlNumber: formData.get('amlNumber'),
      issueDate: formData.get('issueDate') || null,
      expiryDate: formData.get('expiryDate') || null
    };
    path = `/api/staff/${encodeURIComponent(form.dataset.id)}/aml`;
  } else if (formType === 'scope') {
    body = {
      aircraftTypeId: Number(formData.get('aircraftTypeId')),
      scopeBasis: formData.get('scopeBasis'),
      staffAmlId: formData.get('scopeBasis') === 'AMLEndorsed' && formData.get('staffAmlId') ? Number(formData.get('staffAmlId')) : null,
      category: formData.get('category'), level: formData.get('level'),
      location: formData.get('location') || null,
      effectiveFrom: formData.get('effectiveFrom'),
      effectiveTo: formData.get('effectiveTo') || null,
      notes: formData.get('notes') || null
    };
    path = `/api/staff/${encodeURIComponent(form.dataset.id)}/scope`;
  } else if (formType === 'end-scope') {
    body = { effectiveTo: formData.get('effectiveTo'), notes: formData.get('notes') };
    path = `/api/staff/${encodeURIComponent(form.dataset.id)}/scope/${encodeURIComponent(form.dataset.scopeId)}/end`;
    method = 'PATCH';
  } else if (formType === 'training') {
    const materialIds = formData.getAll('materialIds').map(Number);
    if (!materialIds.length) return notify('Select at least one training module material.', true);
    body = {
      organizationId: isAdmin() ? Number(formData.get('organizationId')) : null,
      stationId: Number(formData.get('stationId')),
      trainerStaffId: Number(formData.get('trainerStaffId')),
      sessionDate: formData.get('sessionDate'),
      venue: formData.get('venue') || null,
      attendanceSheetPath: formData.get('attendanceSheetPath') || null,
      materialIds,
      attendeeStaffIds: formData.getAll('attendeeStaffIds').map(Number)
    };
    path = '/api/training-sessions';
  } else if (formType === 'nomination') {
    const evidence = [...form.querySelectorAll('.evidence-row')].map((row) => ({
      basis: row.querySelector('[name="evidenceBasis"]').value,
      documentPath: row.querySelector('[name="evidenceDocument"]').value.trim(),
      documentName: row.querySelector('[name="evidenceDocument"]').value.split('/').pop()
    })).filter((item) => item.basis && item.documentPath);
    if (!evidence.length) return notify('Attach at least one prerequisite evidence file or folder.', true);
    body = { staffId: Number(formData.get('staffId')), evidence };
    path = '/api/trainer-nominations';
  } else if (formType === 'approval') {
    body = { organizationId: Number(formData.get('organizationId')), referenceNumber: formData.get('referenceNumber'), validTo: formData.get('validTo') };
    path = '/api/caasl-approvals';
  } else if (formType === 'organization') {
    const stations = [...form.querySelectorAll('.org-station-row')].map((row) => ({
      stationCode: row.querySelector('[name="stationCode"]').value.trim(),
      city: row.querySelector('[name="city"]').value.trim(),
      stationName: row.querySelector('[name="stationName"]').value.trim() || null
    })).filter((s) => s.stationCode && s.city);
    body = {
      name: formData.get('name'),
      abbreviation: formData.get('abbreviation'),
      qualityContactName: formData.get('qualityContactName') || null,
      qualityContactEmail: formData.get('qualityContactEmail') || null,
      qualityContactPhone: formData.get('qualityContactPhone') || null,
      primaryQMAdLogin: formData.get('primaryQMAdLogin') || null,
      contractStart: formData.get('contractStart'),
      contractEnd: formData.get('contractEnd') || null,
      address: formData.get('address') || null,
      contractDocumentPath: formData.get('contractDocumentPath') || null,
      stations
    };
    path = '/api/organizations';
  } else if (formType === 'station') {
    body = {
      organizationId: Number(formData.get('organizationId')),
      stationCode: formData.get('stationCode'),
      city: formData.get('city'),
      stationName: formData.get('stationName') || null
    };
    path = '/api/stations';
  } else if (formType === 'edit-station') {
    method = 'PATCH';
    body = {
      stationCode: formData.get('stationCode'),
      city: formData.get('city'),
      stationName: formData.get('stationName') || null
    };
    path = `/api/stations/${encodeURIComponent(form.dataset.id)}`;
  } else if (formType === 'station-status') {
    method = 'PATCH';
    body = {
      isActive: form.dataset.nextActive === 'true',
      reason: formData.get('reason')
    };
    path = `/api/stations/${encodeURIComponent(form.dataset.id)}`;
  } else if (formType === 'reference') {
    body = { value: formData.get('value'), description: formData.get('description') || null };
    path = `/api/reference/${encodeURIComponent(form.dataset.list)}`;
  } else if (formType === 'material') {
    body = {
      title: formData.get('title'),
      moduleType: formData.get('moduleType'),
      edition: formData.get('edition'),
      effectiveDate: formData.get('effectiveDate') || null,
      isSupplementary: formData.get('isSupplementary') === 'true',
      organizationId: formData.get('moduleType') === 'Adhoc' && formData.get('organizationId') ? Number(formData.get('organizationId')) : null,
      stationId: formData.get('moduleType') === 'Adhoc' && formData.get('stationId') ? Number(formData.get('stationId')) : null,
      filePath: formData.get('filePath')
    };
    path = '/api/training-materials';
  } else if (formType === 'freeze') {
    body = { freezeReasonId: Number(formData.get('freezeReasonId')), notes: formData.get('notes') || null };
    path = `/api/staff/${encodeURIComponent(form.dataset.id)}/freeze`;
  } else if (formType === 'unfreeze') {
    body = { notes: formData.get('notes') || null };
    path = `/api/staff/${encodeURIComponent(form.dataset.id)}/unfreeze`;
  } else if (formType === 'remark') {
    body = { remark: formData.get('remark') };
    path = `/api/caasl-approvals/${encodeURIComponent(form.dataset.id)}/remarks`;
  } else if (formType === 'doc-action') {
    body = { reason: formData.get('reason') };
    path = `/api/documents/${encodeURIComponent(form.dataset.id)}/${encodeURIComponent(form.dataset.docOp)}`;
  } else {
    return;
  }

  const submit = form.querySelector('button[type="submit"]');
  if (submit) submit.disabled = true;
  try {
    await api(path, { method, body: JSON.stringify(body) });
    const remarkId = formType === 'remark' ? form.dataset.id : null;
    const reopenStaffId = formType === 'aml' ? form.dataset.id : null;
    const refreshStation = (formType === 'edit-station' || formType === 'station-status') && state.page === 'station-detail' ? form.dataset.id : null;
    $('#record-dialog').close();
    notify(formType === 'staff' || formType === 'training' || formType === 'nomination'
      ? 'Submission sent for QA review.'
      : formType === 'material'
        ? 'Training material uploaded and relevant AMOs notified.'
        : 'Changes saved.');
    state.staffDocsCache.clear();
    await loadData();
    if (remarkId) await showRemarks(remarkId);
    if (reopenStaffId) await showStaffDetails(reopenStaffId);
    if (refreshStation) await openStationDetail(refreshStation);
  } catch (error) {
    notify(error.message, true);
    if (submit) submit.disabled = false;
  }
}

/* ---------------- GA-001: Login + External AMO OTP Flow ---------------- */
$('#login-form').addEventListener('submit', async (event) => {
  event.preventDefault();
  const error = $('#login-error');
  const submit = event.currentTarget.querySelector('button[type="submit"]');
  error.hidden = true;
  submit.disabled = true;
  submit.textContent = 'Signing in…';
  try {
    const response = await fetch('/api/auth/login', {
      method: 'POST', headers: { 'Content-Type': 'application/json' }, credentials: 'same-origin',
      body: JSON.stringify({ username: $('#identity').value.trim(), password: $('#password').value })
    });
    const result = await response.json();
    if (!response.ok) throw new Error(value(result, 'error') || 'Sign-in failed.');

    if (value(result, 'requiresOtp')) {
      state.pendingOtpUsername = value(result, 'username') || $('#identity').value.trim();
      $('#login-form').hidden = true;
      $('#otp-form').hidden = false;
      $('#login-card-title').textContent = 'Verify One-Time Password';
      $('#login-card-subtitle').textContent = 'External AMO accounts require OTP verification.';
      $('#otp-info').textContent = value(result, 'message') || `Enter the 6-digit OTP sent to ${state.pendingOtpUsername}.`;
      const devCode = value(result, 'devOtpCode');
      const hint = $('#otp-dev-hint');
      if (devCode) {
        hint.innerHTML = `Development OTP preview (SMTP not configured): <strong>${escapeHtml(devCode)}</strong>`;
        hint.hidden = false;
      } else {
        hint.hidden = true;
      }
      $('#otp-code').value = '';
      $('#otp-code').focus();
      return;
    }

    state.token = value(result, 'token') || null;
    state.user = value(result, 'user');
    showPortal();
    setPage('overview');
    await loadData();
  } catch (failure) {
    error.textContent = failure.message;
    error.hidden = false;
  } finally {
    submit.disabled = false;
    submit.innerHTML = 'Continue to portal <span aria-hidden="true">→</span>';
  }
});

$('#otp-form')?.addEventListener('submit', async (event) => {
  event.preventDefault();
  const error = $('#otp-error');
  const submit = event.currentTarget.querySelector('button[type="submit"]');
  error.hidden = true;
  submit.disabled = true;
  try {
    const response = await fetch('/api/auth/otp-verify', {
      method: 'POST', headers: { 'Content-Type': 'application/json' }, credentials: 'same-origin',
      body: JSON.stringify({ username: state.pendingOtpUsername, code: $('#otp-code').value.trim() })
    });
    const result = await response.json();
    if (!response.ok) throw new Error(value(result, 'error') || 'OTP verification failed.');
    state.pendingOtpUsername = null;
    state.token = value(result, 'token') || null;
    state.user = value(result, 'user');
    showPortal();
    setPage('overview');
    await loadData();
  } catch (failure) {
    error.textContent = failure.message;
    error.hidden = false;
  } finally {
    submit.disabled = false;
  }
});

$('#otp-resend-btn')?.addEventListener('click', async () => {
  if (!state.pendingOtpUsername) return;
  try {
    const res = await fetch('/api/auth/otp-challenge', {
      method: 'POST', headers: { 'Content-Type': 'application/json' }, credentials: 'same-origin',
      body: JSON.stringify({ username: state.pendingOtpUsername })
    });
    const data = await res.json();
    if (!res.ok) throw new Error(value(data, 'error') || 'Could not resend OTP.');
    const devCode = value(data, 'devOtpCode');
    const hint = $('#otp-dev-hint');
    if (devCode && hint) {
      hint.innerHTML = `New Development OTP preview: <strong>${escapeHtml(devCode)}</strong>`;
      hint.hidden = false;
    }
    notify(value(data, 'message') || 'A new OTP has been sent.');
  } catch (err) {
    $('#otp-error').textContent = err.message;
    $('#otp-error').hidden = false;
  }
});

$('#otp-back-btn')?.addEventListener('click', () => {
  state.pendingOtpUsername = null;
  showLogin();
});

/* ---------------- Notification Bell ---------------- */
$('#notification-button')?.addEventListener('click', (event) => {
  event.stopPropagation();
  const pop = $('#notification-popover');
  if (pop) pop.hidden = !pop.hidden;
});
document.addEventListener('click', (event) => {
  const pop = $('#notification-popover');
  if (pop && !pop.hidden && !event.target.closest('.notification-anchor')) pop.hidden = true;
});
$('#notification-read-all')?.addEventListener('click', async () => {
  await api('/api/notifications/read-all', { method: 'POST' });
  await loadNotifications();
  if (state.page === 'overview') renderPage();
});
$('#notification-list')?.addEventListener('click', async (event) => {
  const item = event.target.closest('[data-notif-id]');
  if (!item) return;
  await api(`/api/notifications/${encodeURIComponent(item.dataset.notifId)}/read`, { method: 'POST' });
  await loadNotifications();
  const entity = item.dataset.notifEntity;
  $('#notification-popover').hidden = true;
  if (entity === 'TrainingMaterial') setPage('training-materials');
  else if (entity === 'CaaslApproval') setPage('approvals');
  else if (entity === 'Organization') setPage('staff');
  else if (entity === 'TrainingSession' || entity === 'Staff' || entity === 'TrainerNomination' || entity === 'StaffScope') setPage(isInternal() ? 'review' : 'overview');
});

/* ---------------- Navigation & Main Interactions ---------------- */
$('#navigation').addEventListener('click', (event) => {
  const button = event.target.closest('[data-page]');
  if (button && !button.hidden) setPage(button.dataset.page);
});

$('#page-content').addEventListener('click', async (event) => {
  const goButton = event.target.closest('[data-go]');
  if (goButton) return setPage(goButton.dataset.go);

  // GA-002: Station filter chip toggle
  const stationChip = event.target.closest('[data-station-filter]');
  if (stationChip) {
    const val = stationChip.dataset.stationFilter;
    if (val === 'all') {
      state.selectedStations = [];
    } else {
      const id = Number(val);
      const idx = state.selectedStations.indexOf(id);
      if (idx >= 0) state.selectedStations.splice(idx, 1);
      else state.selectedStations.push(id);
    }
    if (state.page === 'staff') await loadStaffWithScopeFilters();
    renderPage();
    return;
  }

  // GA-016: Open dedicated station detail page
  const openStation = event.target.closest('[data-open-station]');
  if (openStation) return openStationDetail(openStation.dataset.openStation);

  const stationTab = event.target.closest('[data-station-tab]');
  if (stationTab) { state.stationTab = stationTab.dataset.stationTab; renderPage(); return; }

  const actFilter = event.target.closest('[data-station-activity-filter]');
  if (actFilter) { state.stationActivityFilter = actFilter.dataset.stationActivityFilter; renderPage(); return; }

  const editStation = event.target.closest('[data-open-edit-station]');
  if (editStation) return openActionForm('edit-station', editStation.dataset.openEditStation);

  const toggleStationStatus = event.target.closest('[data-toggle-station-status]');
  if (toggleStationStatus) return openActionForm('station-status', `${toggleStationStatus.dataset.toggleStationStatus}:${toggleStationStatus.dataset.nextActive}`);

  // GA-018: Dismiss notification banner
  const dismissBtn = event.target.closest('[data-dismiss-type]');
  if (dismissBtn) {
    const type = dismissBtn.dataset.dismissType;
    const toRead = (state.data.notifications || []).filter((n) => !value(n, 'isRead') && value(n, 'notificationType') === type);
    await Promise.all(toRead.map((n) => api(`/api/notifications/${encodeURIComponent(value(n, 'notificationId'))}/read`, { method: 'POST' })));
    await loadNotifications();
    renderPage();
    return;
  }

  // GA-006: Expand / collapse inline staff documents
  const toggleDocs = event.target.closest('[data-toggle-staff-docs]');
  if (toggleDocs) {
    const staffId = String(toggleDocs.dataset.toggleStaffDocs);
    if (state.expandedStaffDocs.has(staffId)) {
      state.expandedStaffDocs.delete(staffId);
      renderPage();
    } else {
      state.expandedStaffDocs.add(staffId);
      renderPage();
      if (!state.staffDocsCache.has(staffId)) {
        try {
          const docs = await api(`/api/documents?staffId=${encodeURIComponent(staffId)}`);
          state.staffDocsCache.set(staffId, Array.isArray(docs) ? docs : []);
          renderPage();
        } catch (err) {
          notify(err.message, true);
        }
      }
    }
    return;
  }

  // GA-023: Document resend/reissue/void (Admin QA only)
  const docAction = event.target.closest('[data-doc-action]');
  if (docAction) return openActionForm('doc-action', `${docAction.dataset.docAction}:${docAction.dataset.id}`);

  // GA-017: Preview training material in modal iframe
  const previewMat = event.target.closest('[data-preview-material]');
  if (previewMat) {
    const mId = previewMat.dataset.previewMaterial;
    const mTitle = previewMat.dataset.title || 'Training material preview';
    showDialog(mTitle, `
      <iframe class="preview-frame" src="/api/training-materials/${escapeHtml(mId)}/file" title="${escapeHtml(mTitle)}"></iframe>
      <div class="dialog-actions">
        <button class="button button-quiet" type="button" data-dialog-cancel>Close</button>
        <a class="button button-primary" href="/api/training-materials/${escapeHtml(mId)}/file?download=true" target="_blank" rel="noopener">Download file</a>
      </div>`);
    return;
  }

  // GA-011: Reset staff filters
  if (event.target.closest('[data-staff-filter-clear]')) {
    state.staffFilters = { organizationId: '', status: '', verificationStatus: '', aircraftTypeId: '', scopeBasis: '' };
    state.selectedStations = [];
    state.query = '';
    await loadStaffWithScopeFilters();
    renderPage();
    return;
  }

  // GA-021: Verify All (confirmed, currently displayed records)
  if (event.target.closest('[data-verify-all]')) return confirmVerifyAll();

  const staffVerify = event.target.closest('[data-staff-verify]');
  if (staffVerify) {
    try {
      await api(`/api/staff/${encodeURIComponent(staffVerify.dataset.staffVerify)}/verify`, { method: 'POST' });
      notify('Staff verification recorded.');
      await loadData();
    } catch (error) { notify(error.message, true); }
    return;
  }

  // GA-022: Manual overdue check trigger
  if (event.target.closest('[data-run-overdue-check]')) {
    try {
      const res = await api('/api/staff/run-overdue-check', { method: 'POST' });
      notify(`Overdue check complete: ${value(res, 'overdueStaffCount')} overdue staff notified.`);
      await loadNotifications();
    } catch (err) { notify(err.message, true); }
    return;
  }

  // GA-014: Manual CAASL expiry / Stop-Work check trigger
  if (event.target.closest('[data-run-expiry-check]')) {
    try {
      const res = await api('/api/caasl-approvals/run-expiry-check', { method: 'POST' });
      notify(`Expiry check complete: ${value(res, 'remindersSent')} reminder(s), ${value(res, 'stopWorkNoticesSent')} Stop-Work Notice(s) sent.`);
      await loadData();
    } catch (err) { notify(err.message, true); }
    return;
  }

  const formButton = event.target.closest('[data-open-form]');
  if (formButton) return openActionForm(formButton.dataset.openForm);
  const referenceButton = event.target.closest('[data-reference-add]');
  if (referenceButton) return openActionForm('reference', referenceButton.dataset.referenceAdd);
  if (event.target.closest('[data-material-add]')) return openActionForm('material');
  const staffDetail = event.target.closest('[data-staff-detail]');
  if (staffDetail) return showStaffDetails(staffDetail.dataset.staffDetail);
  const staffEdit = event.target.closest('[data-staff-edit]');
  if (staffEdit) return openActionForm('edit-staff', staffEdit.dataset.staffEdit);
  const staffAction = event.target.closest('[data-staff-action]');
  if (staffAction) return openActionForm(staffAction.dataset.staffAction, staffAction.dataset.id);
  const sessionDetail = event.target.closest('[data-session-detail]');
  if (sessionDetail) return showTrainingDetails(sessionDetail.dataset.sessionDetail);

  const activeButton = event.target.closest('[data-reference-active]');
  if (activeButton) {
    try {
      await api(`/api/reference/${encodeURIComponent(activeButton.dataset.referenceList)}/${encodeURIComponent(activeButton.dataset.id)}/active`, {
        method: 'PATCH', body: JSON.stringify({ isActive: activeButton.dataset.referenceActive === 'true' })
      });
      notify('Reference value updated.');
      await loadData();
    } catch (error) { notify(error.message, true); }
    return;
  }
  const materialButton = event.target.closest('[data-material-current]');
  if (materialButton) {
    try {
      await api(`/api/training-materials/${encodeURIComponent(materialButton.dataset.materialCurrent)}/current`, { method: 'PATCH' });
      notify('Current material edition updated.');
      await loadData();
    } catch (error) { notify(error.message, true); }
    return;
  }
  const materialActiveBtn = event.target.closest('[data-material-active]');
  if (materialActiveBtn) {
    try {
      await api(`/api/training-materials/${encodeURIComponent(materialActiveBtn.dataset.id)}/active`, {
        method: 'PATCH', body: JSON.stringify({ isActive: materialActiveBtn.dataset.materialActive === 'true' })
      });
      notify('Material status updated.');
      await loadData();
    } catch (error) { notify(error.message, true); }
    return;
  }
  const discontinueButton = event.target.closest('[data-discontinue]');
  if (discontinueButton) {
    try {
      await api(`/api/caasl-approvals/${encodeURIComponent(discontinueButton.dataset.discontinue)}/discontinue`, { method: 'POST' });
      notify('Approval discontinued.');
      await loadData();
    } catch (error) { notify(error.message, true); }
    return;
  }
  const remarksButton = event.target.closest('[data-remarks]');
  if (remarksButton) return showRemarks(remarksButton.dataset.remarks);
  const letterButton = event.target.closest('[data-letter]');
  if (letterButton) return showTrainerLetter(letterButton.dataset.letter);
  if (event.target.closest('[data-register]')) return generateRegister();

  // GA-025: Inspect review item before decision
  const inspectBtn = event.target.closest('[data-review-inspect]');
  if (inspectBtn) return inspectReviewItem(inspectBtn.dataset.type, inspectBtn.dataset.id);

  const reviewButton = event.target.closest('[data-review]');
  if (reviewButton) handleReview(reviewButton);
});

/* ---------------- Filter dropdown changes ---------------- */
$('#page-content').addEventListener('change', async (event) => {
  const sf = event.target.closest('[data-staff-filter]');
  if (sf) {
    state.staffFilters[sf.dataset.staffFilter] = sf.value;
    await loadStaffWithScopeFilters();
    renderPage();
    return;
  }
  const df = event.target.closest('[data-doc-filter]');
  if (df) {
    state.docFilters[df.dataset.docFilter] = df.value;
    renderPage();
  }
});

/* ---------------- Dialog Events ---------------- */
$('#record-dialog-content').addEventListener('change', async (event) => {
  // GA-024: Standard file / folder picker upload handling
  if (event.target.matches('[data-picker-file], [data-picker-folder]')) {
    const box = event.target.closest('[data-file-picker]');
    const files = [...(event.target.files || [])];
    if (!box || !files.length) return;
    const statusEl = box.querySelector('[data-picker-status]');
    const inputEl = $(`#${box.dataset.targetInput}`);
    const isFolder = event.target.matches('[data-picker-folder]');
    const firstRel = files[0].webkitRelativePath || '';
    const folderName = isFolder && firstRel ? firstRel.split('/')[0] : '';
    const totalSize = files.reduce((sum, f) => sum + f.size, 0);
    statusEl.textContent = `Uploading ${files.length} file(s) (${formatBytes(totalSize)})…`;
    try {
      const res = await uploadFiles(files, box.dataset.category || 'general', folderName);
      if (inputEl) inputEl.value = value(res, 'path') || '';
      statusEl.textContent = isFolder
        ? `Uploaded folder "${folderName}" (${value(res, 'fileCount')} files)`
        : `Uploaded: ${files[0].name} (${formatBytes(files[0].size)})`;
    } catch (err) {
      statusEl.textContent = 'Upload failed';
      notify(err.message, true);
    }
    return;
  }

  // GA-004: Enforce unique primary module type selection live
  if (event.target.closest('#session-material-checklist')) {
    syncSessionModuleRestrictions();
    return;
  }

  if (event.target.id === 'form-module-type') {
    const adhocBox = $('#adhoc-scope-fields');
    if (adhocBox) adhocBox.hidden = event.target.value !== 'Adhoc';
    return;
  }

  if (event.target.id === 'form-organization') populateOperationalOptions();
  if (event.target.name === 'scopeBasis' || event.target.closest('.aml-row')) syncAmlLinks();
  if (event.target.name === 'scopeBasis' && event.target.id === 'form-scope-basis') {
    const aml = $('#form-scope-aml');
    aml.required = event.target.value === 'AMLEndorsed';
    aml.disabled = event.target.value !== 'AMLEndorsed';
    if (aml.disabled) aml.value = '';
  }
});

$('#record-dialog-content').addEventListener('input', (event) => {
  if (event.target.closest('.aml-row')) syncAmlLinks();
});

$('#record-dialog-content').addEventListener('submit', (event) => {
  const form = event.target.closest('form[data-action-form]');
  if (!form) return;
  event.preventDefault();
  submitDialogForm(form);
});

$('#dialog-close').addEventListener('click', () => $('#record-dialog').close());
$('#record-dialog').addEventListener('click', (event) => {
  if (event.target === $('#record-dialog')) $('#record-dialog').close();
});
$('#record-dialog').addEventListener('close', () => {
  if (!registerExportUrl) return;
  const url = registerExportUrl;
  registerExportUrl = null;
  window.setTimeout(() => URL.revokeObjectURL(url), 1000);
});

$('#record-dialog-content').addEventListener('click', async (event) => {
  if (event.target.closest('[data-dialog-cancel]')) { $('#record-dialog').close(); return; }
  if (event.target.closest('[data-print-letter]')) return printTrainerLetter();
  if (event.target.closest('[data-scope-add]')) return openActionForm('scope', value(state.staffDetails?.staff, 'staffId'));
  const amlAdd = event.target.closest('[data-aml-add]');
  if (amlAdd) return openActionForm('aml', amlAdd.dataset.amlAdd);
  const endScope = event.target.closest('[data-scope-end]');
  if (endScope) return openActionForm('scope-end', `${value(state.staffDetails?.staff, 'staffId')}:${endScope.dataset.scopeEnd}`);

  const acknowledgment = event.target.closest('[data-session-ack]');
  if (acknowledgment) {
    try {
      await api(`/api/training-sessions/${encodeURIComponent(acknowledgment.dataset.sessionAck)}/acknowledgments`, {
        method: 'POST', body: JSON.stringify({ attendeeId: Number(acknowledgment.dataset.attendee), sessionModuleId: Number(acknowledgment.dataset.module) })
      });
      notify('Module acknowledgment recorded.');
      await showTrainingDetails(acknowledgment.dataset.sessionAck);
    } catch (error) { notify(error.message, true); }
    return;
  }

  // GA-025: Approve/reject directly inside Inspection modal
  const inspectDecide = event.target.closest('[data-inspect-decide]');
  if (inspectDecide) {
    const comment = $('#inspect-comment')?.value?.trim() || '';
    inspectDecide.dataset.review = inspectDecide.dataset.inspectDecide;
    return handleReview(inspectDecide, comment);
  }

  const addRow = event.target.closest('[data-add-row]');
  if (addRow?.dataset.addRow === 'aml') {
    const container = $('#aml-rows');
    container.insertAdjacentHTML('beforeend', amlRowMarkup(container.querySelectorAll('.aml-row').length));
    syncAmlLinks();
  } else if (addRow?.dataset.addRow === 'scope') {
    const container = $('#scope-rows');
    container.insertAdjacentHTML('beforeend', scopeRowMarkup(new Date().toISOString().slice(0, 10), container.querySelectorAll('.scope-row').length));
    syncAmlLinks();
  } else if (addRow?.dataset.addRow === 'org-station') {
    const container = $('#org-station-rows');
    container.insertAdjacentHTML('beforeend', orgStationRowMarkup(container.querySelectorAll('.org-station-row').length));
  }

  const removeRow = event.target.closest('[data-remove-row]');
  if (removeRow) {
    const rowType = removeRow.dataset.removeRow;
    const row = removeRow.closest('.repeatable-row');
    const container = row.parentElement;
    if (rowType === 'scope' && container.querySelectorAll('.scope-row').length <= 1)
      return notify('At least one authorization scope is required.', true);
    row.remove();
    if (rowType === 'aml') document.querySelectorAll('#scope-rows [name="amlIndex"]').forEach((select) => { select.value = ''; });
    syncAmlLinks();
  }
});

$('#refresh-button').addEventListener('click', loadData);
$('#logout-button').addEventListener('click', signOut);
document.querySelectorAll('#current-year, .current-year').forEach((element) => {
  element.textContent = new Date().getFullYear();
});

api('/api/auth/me')
  .then((result) => {
    state.user = result;
    showPortal();
    setPage('overview');
    loadData().catch((error) => notify(error.message, true));
  })
  .catch(() => showLogin());
