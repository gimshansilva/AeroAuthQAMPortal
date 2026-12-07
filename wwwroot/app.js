import {
  state, $, loginScreen, portal, pageContent, value, escapeHtml, isInternal, isAdmin, isAmo, initializeTheme,
  api, notify, showLogin, showPortal, signOut
} from './js/core.js?v=7';
import {
  statusPill, formatDate, tableMarkup, filtered, sectionHeading, staffRows, trainingRows,
  approvalRows, nominationRows, reviewRows, renderReferenceData, renderOverview
} from './js/render.js';

initializeTheme();

let registerExportUrl = null;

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
    ['aircraftTypes', `/api/reference/aircraft-types${isAdmin() ? '?includeInactive=true' : ''}`],
    ['naas', `/api/reference/issuing-naas${isAdmin() ? '?includeInactive=true' : ''}`],
    ['freezeReasons', `/api/reference/freeze-reasons${isAdmin() ? '?includeInactive=true' : ''}`]
  ];
  if (isInternal()) jobs.push(['review', '/api/review/queue'], ['audit', '/api/audit?take=8']);
  const results = await Promise.allSettled(jobs.map(([, path]) => api(path)));
  results.forEach((result, index) => {
    const [key] = jobs[index];
    state.data[key] = result.status === 'fulfilled' && Array.isArray(result.value) ? result.value : [];
    if (result.status === 'rejected') console.warn(`Could not load ${key}:`, result.reason.message);
  });
  const failed = results.filter((result) => result.status === 'rejected');
  renderPage();
  if (failed.length === jobs.length) notify('Could not load portal data. Check the API and database connection.', true);
  else if (failed.length) notify(`${failed.length} section${failed.length === 1 ? '' : 's'} could not be loaded.`, true);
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
    approvals: 'CAASL approvals', 'training-materials': 'Training materials', review: 'Review queue', audit: 'Audit trail',
    organizations: 'Organizations', 'reference-data': 'Reference data', overview: 'Overview'
  };
  const title = titles[page] || 'Overview';
  $('#page-title').textContent = title;
  renderPage();
}

function optionMarkup(items, idKey, label, placeholder = 'Select an option', includeEmpty = true) {
  const empty = includeEmpty ? `<option value="">${escapeHtml(placeholder)}</option>` : '';
  return empty + items.map((item) => `<option value="${escapeHtml(value(item, idKey))}">${escapeHtml(typeof label === 'function' ? label(item) : value(item, label))}</option>`).join('');
}

function organizationField() {
  if (!isAdmin()) return '';
  return `<div class="field"><label for="form-organization">Organization</label><select id="form-organization" name="organizationId" required>${optionMarkup(state.data.organizations, 'organizationId', (item) => `${value(item, 'name')} (${value(item, 'abbreviation')})`)}</select></div>`;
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
  return `<div class="repeatable-row aml-row"><div class="field"><label for="aml-naa-${index}">Issuing authority</label><select id="aml-naa-${index}" name="naaId">${optionMarkup(naas, 'id', (item) => `${value(item, 'name')} · ${value(item, 'description') || value(item, 'id')}`)}</select></div><div class="field"><label for="aml-number-${index}">AML number</label><input id="aml-number-${index}" name="amlNumber" maxlength="50"></div><div class="field"><label for="aml-issue-${index}">Issue date</label><input id="aml-issue-${index}" name="issueDate" type="date"></div><div class="field"><label for="aml-expiry-${index}">Expiry date</label><input id="aml-expiry-${index}" name="expiryDate" type="date"></div><button class="action-button row-remove" type="button" data-remove-row="aml" aria-label="Remove licence">Remove</button></div>`;
}

function scopeRowMarkup(today, index = 0) {
  const aircraft = state.data.aircraftTypes.filter((item) => value(item, 'isActive') !== false);
  return `<div class="repeatable-row scope-row"><div class="field"><label for="scope-aircraft-${index}">Aircraft type</label><select id="scope-aircraft-${index}" name="aircraftTypeId" required>${optionMarkup(aircraft, 'id', 'name')}</select></div><div class="field"><label for="scope-basis-${index}">Scope basis</label><select id="scope-basis-${index}" name="scopeBasis" required><option value="AMLEndorsed">AML endorsed</option><option value="MOETaskBased">MOE task-based</option></select></div><div class="field"><label for="scope-aml-${index}">Backing licence</label><select id="scope-aml-${index}" name="amlIndex"><option value="">Select an AML</option></select></div><div class="field"><label for="scope-category-${index}">Category</label><input id="scope-category-${index}" name="category" maxlength="50" placeholder="B1" required></div><div class="field"><label for="scope-level-${index}">Level</label><input id="scope-level-${index}" name="level" maxlength="30" placeholder="Line" required></div><div class="field"><label for="scope-location-${index}">Location</label><input id="scope-location-${index}" name="location" maxlength="100"></div><div class="field"><label for="scope-from-${index}">Effective from</label><input id="scope-from-${index}" name="effectiveFrom" type="date" value="${today}" required></div><div class="field"><label for="scope-to-${index}">Effective to</label><input id="scope-to-${index}" name="effectiveTo" type="date"></div><button class="action-button row-remove" type="button" data-remove-row="scope" aria-label="Remove scope">Remove</button></div>`;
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
  });
}

function openActionForm(kind, staffId = '') {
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
      <div class="field field-wide"><label for="form-email">Email</label><input id="form-email" name="email" type="email" maxlength="256"></div>
      <section class="repeatable-section field-wide"><div class="repeatable-heading"><div><h3>Aircraft maintenance licences</h3><p>Optional unless a scope is AML-endorsed.</p></div><button class="button button-quiet" type="button" data-add-row="aml">Add licence</button></div><div id="aml-rows" class="repeatable-list">${amlRowMarkup()}</div></section>
      <section class="repeatable-section field-wide"><div class="repeatable-heading"><div><h3>Authorization scope</h3><p>Add every aircraft/category/level authorization being submitted.</p></div><button class="button button-quiet" type="button" data-add-row="scope">Add scope</button></div><div id="scope-rows" class="repeatable-list">${scopeRowMarkup(today)}</div></section>
      <div class="dialog-actions field-wide"><button class="button button-quiet" type="button" data-dialog-cancel>Cancel</button><button class="button button-primary" type="submit">Submit for QA review</button></div>
    </form>`;
  } else if (kind === 'edit-staff') {
    const staff = state.data.staff.find((item) => String(value(item, 'staffId')) === String(staffId));
    if (!staff) return notify('Staff record is no longer available.', true);
    title = 'Edit staff record';
    content = `<form class="dialog-form" data-action-form="edit-staff" data-id="${escapeHtml(staffId)}"><div class="field"><label for="form-edit-name">Full name</label><input id="form-edit-name" name="fullName" maxlength="150" value="${escapeHtml(value(staff, 'fullName'))}" required></div><div class="field"><label for="form-edit-email">Email</label><input id="form-edit-email" name="email" type="email" maxlength="256" value="${escapeHtml(value(staff, 'email') || '')}"></div><div class="field"><label for="form-edit-active">Account status</label><select id="form-edit-active" name="isActive"><option value="true" ${value(staff, 'isActive') ? 'selected' : ''}>Active</option><option value="false" ${value(staff, 'isActive') ? '' : 'selected'}>Inactive</option></select></div><div class="field field-wide"><label for="form-edit-notes">Audit note</label><textarea id="form-edit-notes" name="notes" maxlength="500" rows="3" required></textarea></div><div class="dialog-actions field-wide"><button class="button button-quiet" type="button" data-dialog-cancel>Cancel</button><button class="button button-primary" type="submit">Save audited change</button></div></form>`;
  } else if (kind === 'scope') {
    const staff = state.staffDetails?.staff;
    if (!staff || String(value(staff, 'staffId')) !== String(staffId)) return notify('Staff details are no longer available.', true);
    const aircraftTypes = state.data.aircraftTypes.filter((item) => value(item, 'isActive') !== false);
    const amls = state.staffDetails.aml || [];
    title = 'Add authorization scope';
    content = `<form class="dialog-form" data-action-form="scope" data-id="${escapeHtml(staffId)}">
      <div class="field"><label for="form-scope-aircraft">Aircraft type</label><select id="form-scope-aircraft" name="aircraftTypeId" required>${optionMarkup(aircraftTypes, 'id', 'name')}</select></div>
      <div class="field"><label for="form-scope-basis">Scope basis</label><select id="form-scope-basis" name="scopeBasis" required><option value="AMLEndorsed">AML endorsed</option><option value="MOETaskBased">MOE task-based</option></select></div>
      <div class="field"><label for="form-scope-aml">Backing AML</label><select id="form-scope-aml" name="staffAmlId" required>${optionMarkup(amls, 'staffAmlId', (item) => `${value(item, 'amlNumber')} · ${value(item, 'naaCode')}`)}</select></div>
      <div class="field"><label for="form-scope-category">Category</label><input id="form-scope-category" name="category" maxlength="50" required></div>
      <div class="field"><label for="form-scope-level">Level</label><input id="form-scope-level" name="level" maxlength="30" required></div>
      <div class="field"><label for="form-scope-location">Location</label><input id="form-scope-location" name="location" maxlength="100"></div>
      <div class="field"><label for="form-scope-from">Effective from</label><input id="form-scope-from" name="effectiveFrom" type="date" value="${today}" required></div>
      <div class="field"><label for="form-scope-to">Effective to</label><input id="form-scope-to" name="effectiveTo" type="date"></div>
      <div class="field field-wide"><label for="form-scope-notes">Audit note</label><textarea id="form-scope-notes" name="notes" maxlength="500" required></textarea></div>
      <div class="dialog-actions field-wide"><button class="button button-quiet" type="button" data-dialog-cancel>Cancel</button><button class="button button-primary" type="submit">Add approved scope</button></div>
    </form>`;
  } else if (kind === 'scope-end') {
    const [targetStaffId, scopeId] = String(staffId).split(':');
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
    title = 'Log training session';
    content = `<form class="dialog-form" data-action-form="training">
      ${organizations}
      <div class="field"><label for="form-station">Station</label><select id="form-station" name="stationId" required><option value="">Select a station</option></select></div>
      <div class="field"><label for="form-trainer">Approved trainer</label><select id="form-trainer" name="trainerStaffId" required><option value="">Select a trainer</option></select></div>
      <div class="field"><label for="form-session-date">Session date</label><input id="form-session-date" name="sessionDate" type="date" value="${today}" required></div>
      <div class="field"><label for="form-venue">Venue</label><input id="form-venue" name="venue" maxlength="200"></div>
      <div class="field field-wide"><label for="form-materials">Training material editions</label><select id="form-materials" name="materialIds" multiple size="4" required></select><small>Select one or more current editions.</small></div>
      <div class="field field-wide"><label for="form-attendees">Approved attendees</label><select id="form-attendees" name="attendeeStaffIds" multiple size="5" required></select><small>Select one or more approved staff members.</small></div>
      <div class="dialog-actions field-wide"><button class="button button-quiet" type="button" data-dialog-cancel>Cancel</button><button class="button button-primary" type="submit">Submit session for review</button></div>
    </form>`;
  } else if (kind === 'nomination') {
    const candidates = state.data.staff.filter((item) =>
      value(item, 'isActive') &&
      !value(item, 'isFrozen') &&
      !value(item, 'isTrainer') &&
      value(item, 'reviewStatus') === 'Approved' &&
      value(item, 'proceduresTrainingComplete') === true);
    title = 'Nominate a trainer';
    content = `<form class="dialog-form" data-action-form="nomination">
      <div class="field field-wide"><label for="form-nominee">Eligible staff member</label><select id="form-nominee" name="staffId" required>${optionMarkup(candidates, 'staffId', (item) => `${value(item, 'fullName')} · ${value(item, 'staffNumber')} · ${value(item, 'stationCode')}`)}</select></div>
      <section class="repeatable-section field-wide"><div class="repeatable-heading"><div><h3>Prerequisite evidence</h3><p>Attach every qualifying record.</p></div></div>
        <div class="repeatable-list"><div class="repeatable-row evidence-row">
          <div class="field"><label>Basis</label><select name="evidenceBasis" required><option value="">Select basis</option><option>Train-the-trainer qualification</option><option>Equivalent letter from another operator</option><option>CAMO QM letter of acceptance</option><option>Other</option></select></div>
          <div class="field field-wide"><label>Supporting document path or reference</label><input name="evidenceDocument" maxlength="500" required placeholder="e.g. /documents/TTT/EMPLOYEE.pdf"></div>
        </div></div>
      </section>
      <p class="form-help field-wide">The nomination stays pending until Admin QA approves it. Approval issues a numbered trainer authorization letter.</p>
      <div class="dialog-actions field-wide"><button class="button button-quiet" type="button" data-dialog-cancel>Cancel</button><button class="button button-primary" type="submit" ${candidates.length ? '' : 'disabled'}>Submit nomination</button></div>
    </form>${candidates.length ? '' : '<div class="empty-state">No approved, active staff are currently eligible for nomination.</div>'}`;
  } else if (kind === 'approval') {
    title = 'Add CAASL approval';
    content = `<form class="dialog-form" data-action-form="approval">${organizations}<div class="field"><label for="form-reference">Reference number</label><input id="form-reference" name="referenceNumber" maxlength="60" required></div><div class="field"><label for="form-valid-to">Valid to</label><input id="form-valid-to" name="validTo" type="date" required></div><div class="dialog-actions field-wide"><button class="button button-quiet" type="button" data-dialog-cancel>Cancel</button><button class="button button-primary" type="submit">Save approval</button></div></form>`;
  } else if (kind === 'organization') {
    title = 'Add organization';
    content = `<form class="dialog-form" data-action-form="organization"><div class="field"><label for="form-org-name">Organization name</label><input id="form-org-name" name="name" maxlength="200" required></div><div class="field"><label for="form-org-abbreviation">Abbreviation</label><input id="form-org-abbreviation" name="abbreviation" maxlength="20" required></div><div class="field"><label for="form-contact-name">Quality contact</label><input id="form-contact-name" name="qualityContactName" maxlength="150"></div><div class="field"><label for="form-contact-email">Contact email</label><input id="form-contact-email" name="qualityContactEmail" type="email" maxlength="256"></div><div class="field"><label for="form-contact-phone">Contact phone</label><input id="form-contact-phone" name="qualityContactPhone" maxlength="40"></div><div class="field"><label for="form-contract-start">Contract start</label><input id="form-contract-start" name="contractStart" type="date" value="${today}" required></div><div class="field"><label for="form-contract-end">Contract end</label><input id="form-contract-end" name="contractEnd" type="date"></div><div class="dialog-actions field-wide"><button class="button button-quiet" type="button" data-dialog-cancel>Cancel</button><button class="button button-primary" type="submit">Create organization</button></div></form>`;
  } else if (kind === 'station') {
    title = 'Add station';
    content = `<form class="dialog-form" data-action-form="station">${organizations}<div class="field"><label for="form-station-code">Station code</label><input id="form-station-code" name="stationCode" maxlength="10" required></div><div class="field"><label for="form-station-city">City</label><input id="form-station-city" name="city" maxlength="100" required></div><div class="dialog-actions field-wide"><button class="button button-quiet" type="button" data-dialog-cancel>Cancel</button><button class="button button-primary" type="submit">Create station</button></div></form>`;
  } else if (kind === 'reference') {
    title = `Add ${staffId === 'issuing-naas' ? 'issuing authority' : staffId === 'aircraft-types' ? 'aircraft type' : 'freeze reason'}`;
    content = `<form class="dialog-form" data-action-form="reference" data-list="${escapeHtml(staffId)}"><div class="field field-wide"><label for="form-reference-value">${staffId === 'issuing-naas' ? 'Authority code' : 'Value'}</label><input id="form-reference-value" name="value" maxlength="200" required></div>${staffId === 'issuing-naas' ? '<div class="field field-wide"><label for="form-reference-description">Authority name</label><input id="form-reference-description" name="description" maxlength="200" required></div>' : ''}<div class="dialog-actions field-wide"><button class="button button-quiet" type="button" data-dialog-cancel>Cancel</button><button class="button button-primary" type="submit">Add value</button></div></form>`;
  } else if (kind === 'material') {
    title = 'Add training material edition';
    content = `<form class="dialog-form" data-action-form="material"><div class="field field-wide"><label for="form-material-title">Material title</label><input id="form-material-title" name="title" maxlength="200" required></div><div class="field"><label for="form-module-type">Module type</label><select id="form-module-type" name="moduleType" required><option value="Procedures">Procedures</option><option value="Refresher">Refresher</option><option value="Adhoc">Ad hoc</option></select></div><div class="field"><label for="form-edition">Edition</label><input id="form-edition" name="edition" maxlength="30" required></div><div class="field field-wide"><label for="form-file-path">Stored file path</label><input id="form-file-path" name="filePath" maxlength="500" required></div><div class="dialog-actions field-wide"><button class="button button-quiet" type="button" data-dialog-cancel>Cancel</button><button class="button button-primary" type="submit">Save edition</button></div></form>`;
  } else if (kind === 'freeze') {
    title = 'Freeze staff authorization';
    const reasons = state.data.freezeReasons.filter((item) => value(item, 'isActive'));
    content = `<form class="dialog-form" data-action-form="freeze" data-id="${escapeHtml(staffId)}"><div class="field field-wide"><label for="form-freeze-reason">Freeze reason</label><select id="form-freeze-reason" name="freezeReasonId" required>${optionMarkup(reasons, 'id', 'name')}</select></div><div class="field field-wide"><label for="form-freeze-notes">Notes</label><textarea id="form-freeze-notes" name="notes" maxlength="500" rows="3"></textarea></div><div class="dialog-actions field-wide"><button class="button button-quiet" type="button" data-dialog-cancel>Cancel</button><button class="button button-primary" type="submit">Freeze staff</button></div></form>`;
  } else if (kind === 'unfreeze') {
    title = 'Unfreeze staff authorization';
    content = `<form class="dialog-form" data-action-form="unfreeze" data-id="${escapeHtml(staffId)}"><div class="field field-wide"><label for="form-unfreeze-notes">Reason for unfreezing</label><textarea id="form-unfreeze-notes" name="notes" maxlength="500" rows="3"></textarea></div><div class="dialog-actions field-wide"><button class="button button-quiet" type="button" data-dialog-cancel>Cancel</button><button class="button button-primary" type="submit">Unfreeze staff</button></div></form>`;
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
  const materials = $('#form-materials');
  if (materials) {
    const current = state.data.materials.filter((item) => value(item, 'isCurrent'));
    materials.innerHTML = optionMarkup(current, 'materialId', (item) => `${value(item, 'title')} · ${value(item, 'edition')}`, '', false);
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

  let title = '';
  let description = '';
  let headers = [];
  let rows = [];
  let search = true;
  let actions = '';
  if (state.page === 'staff') {
    title = 'Certifying staff'; description = 'Staff authorization status, organization and station details.'; headers = ['Staff member', 'Organization · station', 'Email', 'Status', 'Verification', 'Designation', 'Actions'];
    rows = staffRows(filtered(state.data.staff, ['fullName', 'staffNumber', 'email', 'organizationAbbreviation', 'stationCode']), isAdmin(), true);
    actions = `${isAdmin() || isAmo() ? '<button class="button button-primary" data-open-form="staff">Add staff</button>' : ''}${isAmo() ? '<button class="button button-quiet" data-verify-all>Verify all</button>' : ''}${isAdmin() ? '<button class="button button-quiet" data-register>Generate register</button>' : ''}`;
  } else if (state.page === 'training') {
    title = 'Training sessions'; description = 'Recorded procedures training and review status.'; headers = ['Organization · station', 'Session date', 'Trainer', 'Attendees', 'Status', 'Actions']; rows = trainingRows(filtered(state.data.training, ['organizationAbbreviation', 'stationCode', 'trainerName', 'status']));
    if (isAdmin() || isAmo()) actions = '<button class="button button-primary" data-open-form="training">Log session</button>';
  } else if (state.page === 'trainer-nominations') {
    title = 'Trainer nominations'; description = 'Nominate eligible staff and track QA-issued authorization letters.'; headers = ['Staff member', 'Organization', 'Status', 'Submitted', 'Letter number', 'Letter']; rows = nominationRows(filtered(state.data.nominations, ['staffName', 'staffNumber', 'organizationAbbreviation', 'status', 'authorizationLetterNumber']));
    if (isAmo()) actions = '<button class="button button-primary" data-open-form="nomination">Nominate trainer</button>';
  } else if (state.page === 'approvals') {
    title = 'CAASL approvals'; description = 'Approval references and remaining validity.'; headers = ['Organization', 'Reference', 'Valid to', 'Remaining', 'Status', 'Actions']; rows = approvalRows(filtered(state.data.approvals, ['organizationAbbreviation', 'referenceNumber', 'status']));
    if (isAdmin()) actions = '<button class="button button-primary" data-open-form="approval">Add approval</button>';
  } else if (state.page === 'training-materials') {
    const materials = state.data.materials.filter((item) => !isAmo() || value(item, 'isActive') !== false);
    const grouped = ['Procedures', 'Refresher', 'Adhoc'].map((moduleType) => {
      const items = materials.filter((item) => value(item, 'moduleType') === moduleType);
      const cards = items.map((item) => `<tr><td><strong>${escapeHtml(value(item, 'title'))}</strong><small class="table-subtext">${escapeHtml(value(item, 'edition') || 'Edition')}</small></td><td>${escapeHtml(value(item, 'effectiveDate') ? formatDate(value(item, 'effectiveDate')) : '—')}</td><td>${value(item, 'isSupplementary') ? statusPill('Supplementary') : statusPill('Primary')}</td><td><a class="action-button" href="${escapeHtml(value(item, 'filePath'))}" target="_blank" rel="noopener">Download</a></td></tr>`).join('');
      return `<section class="content-panel"><div class="panel-heading"><div><h2>${moduleType === 'Adhoc' ? 'Adhoc Training' : moduleType === 'Refresher' ? 'Procedures Refresher' : 'Procedures Training'}</h2><p>${items.length} available material${items.length === 1 ? '' : 's'}</p></div></div>${tableMarkup(['Title', 'Effective date', 'Type', 'Action'], cards, 'No materials available.')}</section>`;
    }).join('');
    pageContent.innerHTML = `<div class="page-heading"><div><p class="eyebrow">AEROAUTH / TRAINING</p><h1>Training materials</h1><p>${isAmo() ? 'Organization-scoped read-only training library.' : 'Training material library maintained by QA.'}</p></div></div>${grouped}`;
    return;
  } else if (state.page === 'review') {
    title = 'Review queue'; description = isAdmin() ? 'Review submissions awaiting an Admin QA decision.' : 'Submissions awaiting an Admin QA decision.'; headers = ['Item type', 'Submission', 'Organization ID', 'Submitted', 'Action']; rows = reviewRows(filtered(state.data.review, ['itemType', 'description', 'organizationId'])); search = false;
  } else if (state.page === 'audit') {
    title = 'Audit trail'; description = 'Recent administrative actions recorded by the portal.'; headers = ['Date', 'Performed by', 'Action', 'Staff member', 'Notes']; rows = filtered(state.data.audit, ['performedBy', 'actionType', 'staffName', 'notes']).map((item) => `<tr><td>${formatDate(value(item, 'actionAt'))}</td><td>${escapeHtml(value(item, 'performedBy'))}</td><td>${escapeHtml(value(item, 'actionType'))}</td><td>${escapeHtml(value(item, 'staffName') || '—')}</td><td>${escapeHtml(value(item, 'notes') || '—')}</td></tr>`); search = false;
  } else if (state.page === 'reference-data') {
    pageContent.innerHTML = renderReferenceData();
    return;
  } else {
    title = 'Organizations'; description = 'Organizations visible within your account scope.'; headers = ['Organization', 'Abbreviation', 'Quality contact', 'Contract period', 'Status']; rows = filtered(state.data.organizations, ['name', 'abbreviation', 'qualityContactName', 'qualityContactEmail']).map((item) => `<tr><td><strong>${escapeHtml(value(item, 'name'))}</strong></td><td>${escapeHtml(value(item, 'abbreviation'))}</td><td>${escapeHtml(value(item, 'qualityContactName') || value(item, 'qualityContactEmail') || '—')}</td><td>${formatDate(value(item, 'contractStart'))} – ${formatDate(value(item, 'contractEnd'))}</td><td>${statusPill(value(item, 'isActive') ? 'Active' : 'Inactive')}</td></tr>`);
    if (isAdmin()) actions = '<button class="button button-primary" data-open-form="organization">Add organization</button><button class="button button-quiet" data-open-form="station">Add station</button>';
  }
  pageContent.innerHTML = `${sectionHeading(title, description, search, `${rows.length} record${rows.length === 1 ? '' : 's'}`, actions)}${tableMarkup(headers, rows, `No ${title.toLowerCase()} found.`)}</div>`;
  const input = $('#table-search');
  if (input) {
    input.value = state.query;
    input.addEventListener('input', () => { state.query = input.value; renderPage(); $('#table-search')?.focus(); });
  }
}

async function handleReview(button) {
  const decision = button.dataset.review === 'approve' ? 'Approved' : 'Rejected';
  const comment = decision === 'Rejected' ? window.prompt('Add a reason for rejection (required):') : '';
  if (decision === 'Rejected' && !comment?.trim()) return;
  button.disabled = true;
  try {
    const result = await api(`/api/review/${encodeURIComponent(button.dataset.type)}/${encodeURIComponent(button.dataset.id)}`, {
      method: 'PUT', body: JSON.stringify({ decision, comment: comment || null })
    });
    const letter = value(result, 'authorizationLetterNumber');
    notify(letter ? `Approved. Authorization letter ${letter} issued.` : `Submission ${decision.toLowerCase()}.`);
    await loadData();
  } catch (error) {
    notify(error.message, true);
    button.disabled = false;
  }
}

async function showStaffDetails(id) {
  try {
    const details = await api(`/api/staff/${encodeURIComponent(id)}`);
    state.staffDetails = details;
    const staff = value(details, 'staff') || {};
    const amls = value(details, 'aml') || [];
    const scopes = value(details, 'scope') || [];
    const amlRows = amls.map((item) => `<tr><td>${escapeHtml(value(item, 'naaCode'))}</td><td>${escapeHtml(value(item, 'amlNumber'))}</td><td>${formatDate(value(item, 'issueDate'))}</td><td>${formatDate(value(item, 'expiryDate'))}</td></tr>`);
    const scopeRows = scopes.map((item) => {
      const endAction = isAdmin() && !value(item, 'effectiveTo') && value(item, 'reviewStatus') === 'Approved'
        ? `<button class="action-button" data-scope-end="${escapeHtml(value(item, 'scopeId'))}">End scope</button>` : '—';
      return `<tr><td>${escapeHtml(value(item, 'aircraftType'))}</td><td>${escapeHtml(value(item, 'category'))}</td><td>${escapeHtml(value(item, 'level'))}</td><td>${escapeHtml(value(item, 'scopeBasis'))}</td><td>${escapeHtml(value(item, 'location') || '—')}</td><td>${formatDate(value(item, 'effectiveFrom'))} – ${formatDate(value(item, 'effectiveTo'))}</td><td>${statusPill(value(item, 'reviewStatus'))}</td>${isAdmin() ? `<td>${endAction}</td>` : ''}</tr>`;
    });
    const scopeHeaders = isAdmin()
      ? ['Aircraft', 'Category', 'Level', 'Basis', 'Location', 'Effective period', 'Review status', 'Action']
      : ['Aircraft', 'Category', 'Level', 'Basis', 'Location', 'Effective period', 'Review status'];
    const scopeAction = isAdmin() && value(staff, 'reviewStatus') === 'Approved' && value(staff, 'isActive') && !value(staff, 'isFrozen')
      ? '<button class="button button-primary" data-scope-add>Add scope</button>' : '';
    showDialog('Staff authorization details', `<div class="detail-summary"><strong>${escapeHtml(value(staff, 'fullName'))}</strong><span>${escapeHtml(value(staff, 'staffNumber'))} · ${escapeHtml(value(staff, 'organizationAbbreviation'))} · ${escapeHtml(value(staff, 'stationCode'))}</span><span>${statusPill(value(staff, 'isFrozen') ? 'Frozen' : value(staff, 'authorizationStatus') || value(staff, 'reviewStatus'))}</span></div><section class="detail-section"><h3>Aircraft maintenance licences</h3>${tableMarkup(['Issuing authority', 'AML number', 'Issued', 'Expires'], amlRows, 'No aircraft maintenance licences recorded.')}</section><section class="detail-section"><div class="panel-heading"><h3>Authorized scope</h3>${scopeAction}</div>${tableMarkup(scopeHeaders, scopeRows, 'No authorization scope recorded.')}</section>`);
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
    const moduleHeaders = modules.map((item) => `${value(item, 'title')} · ${value(item, 'edition')}`);
    const rows = attendees.map((attendee) => {
      const attendeeId = value(attendee, 'attendeeId');
      const cells = modules.map((module) => {
        const moduleId = value(module, 'sessionModuleId');
        const done = acknowledgments.some((ack) => Number(value(ack, 'attendeeId')) === Number(attendeeId) && Number(value(ack, 'sessionModuleId')) === Number(moduleId));
        if (done) return `<td>${statusPill('Acknowledged')}</td>`;
        const button = isAdmin() || isAmo()
          ? `<button class="action-button" data-session-ack="${escapeHtml(id)}" data-attendee="${escapeHtml(attendeeId)}" data-module="${escapeHtml(moduleId)}">Acknowledge</button>`
          : statusPill('Pending');
        return `<td>${button}</td>`;
      }).join('');
      return `<tr><td>${escapeHtml(value(attendee, 'fullName'))}<small class="table-subtext">${escapeHtml(value(attendee, 'staffNumber'))}</small></td><td>${escapeHtml(value(attendee, 'certificateNumber') || 'Not issued')}</td>${cells}</tr>`;
    });
    const headers = ['Attendee', 'Certificate', ...moduleHeaders];
    showDialog('Training session details', `<div class="detail-summary"><strong>${escapeHtml(value(session, 'trainerName'))} · ${escapeHtml(value(session, 'stationCode'))}</strong><span>${formatDate(value(session, 'sessionDate'))}${value(session, 'venue') ? ` · ${escapeHtml(value(session, 'venue'))}` : ''}</span><span>${statusPill(value(session, 'status'))}</span></div><section class="detail-section"><h3>Attendee acknowledgments</h3>${tableMarkup(headers, rows, 'No attendees recorded.')}</section>`);
  } catch (error) {
    notify(error.message, true);
  }
}

async function showRemarks(approvalId) {
  try {
    const remarks = await api(`/api/caasl-approvals/${approvalId}/remarks`);
    const items = remarks.map((item) => `<article class="remark-item"><div><strong>${escapeHtml(value(item, 'user'))}</strong><time>${formatDate(value(item, 'createdAt'))}</time></div><p>${escapeHtml(value(item, 'remark'))}</p></article>`).join('');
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
    showDialog('Trainer authorization letter', `<article class="letter-preview" id="letter-preview"><p class="eyebrow">SRI LANKAN AIRLINES LTD · ENGINEERING QA</p><p class="letter-number">${field('authorizationLetterNumber')}</p><h3>Trainer Authorization</h3><p>This letter confirms that <strong>${field('staffName')}</strong> (Staff No. ${field('staffNumber')}) of ${field('organizationName')} is approved as a trainer for the organization’s maintenance personnel.</p><dl><div><dt>Organization</dt><dd>${field('organizationAbbreviation')}</dd></div><div><dt>Station</dt><dd>${field('stationCode')}</dd></div><div><dt>Approved by</dt><dd>${field('approvedBy') || 'Admin QA'}</dd></div><div><dt>Issued</dt><dd>${formatDate(value(letter, 'issuedAt'))}</dd></div></dl><p class="letter-signature">Quality Assurance<br>Engineering Department</p></article><div class="dialog-actions"><button class="button button-quiet" type="button" data-dialog-cancel>Close</button><button class="button button-primary" type="button" data-print-letter>Print letter</button></div>`);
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

async function generateRegister() {
  try {
    const report = await api('/api/reports/certifying-staff-register', { method: 'POST' });
    state.register = report;
    const entries = value(report, 'staff') || [];
    const rows = entries.map((entry) => {
      const staff = value(entry, 's') || {};
      const scopes = value(entry, 'scope') || [];
      const scopeText = scopes.map((scope) => `${value(scope, 'aircraftType')} ${value(scope, 'category')}/${value(scope, 'level')} · ${value(scope, 'scopeBasis')}`).join('; ');
      return `<tr><td>${escapeHtml(value(staff, 'fullName'))}</td><td>${escapeHtml(value(staff, 'organizationAbbreviation'))}</td><td>${escapeHtml(value(staff, 'stationCode'))}</td><td>${escapeHtml(scopeText || '—')}</td></tr>`;
    });
    showDialog('Certifying staff register', `<p class="register-reference">${escapeHtml(value(report, 'reference'))}</p><p class="form-help">Generated ${formatDate(value(report, 'generatedAtUtc'))}; only approved, active and unfrozen staff with scope effective today are included.</p>${tableMarkup(['Staff member', 'Organization', 'Station', 'Current scope'], rows, 'No eligible staff matched the register criteria.')}<div class="dialog-actions"><button class="button button-quiet" type="button" data-dialog-cancel>Close</button><a class="button button-primary" data-export-register>Export CSV</a></div>`);
    prepareRegisterExport(report);
  } catch (error) {
    notify(error.message, true);
  }
}

function prepareRegisterExport(report) {
  const entries = value(report, 'staff');
  const link = $('#record-dialog-content [data-export-register]');
  if (!Array.isArray(entries) || !link) {
    notify('Could not prepare the certifying staff register for export.', true);
    return;
  }

  const quote = (item) => `"${String(item ?? '').replace(/"/g, '""')}"`;
  const lines = [['Staff member', 'Organization', 'Station', 'Aircraft type', 'Category', 'Level', 'Scope basis', 'Location', 'Effective from', 'Effective to'].map(quote).join(',')];
  entries.forEach((entry) => {
    const staff = value(entry, 's') || {};
    const scopes = value(entry, 'scope') || [];
    (scopes.length ? scopes : [{}]).forEach((scope) => lines.push([
      value(staff, 'fullName'), value(staff, 'organizationAbbreviation'), value(staff, 'stationCode'),
      value(scope, 'aircraftType'), value(scope, 'category'), value(scope, 'level'), value(scope, 'scopeBasis'),
      value(scope, 'location'), value(scope, 'effectiveFrom'), value(scope, 'effectiveTo')
    ].map(quote).join(',')));
  });

  const reference = value(report, 'reference') || 'certifying-staff-register';
  const filename = `${String(reference).replace(/[<>:"/\\|?*\x00-\x1F]/g, '-').replace(/[. ]+$/g, '') || 'certifying-staff-register'}.csv`;
  try {
    const url = URL.createObjectURL(new Blob([`\uFEFF${lines.join('\r\n')}`], { type: 'text/csv;charset=utf-8' }));
    if (registerExportUrl) URL.revokeObjectURL(registerExportUrl);
    registerExportUrl = url;
    link.href = url;
    link.download = filename;
  } catch (error) {
    console.error('Could not prepare the certifying staff register:', error);
    notify('Could not prepare the certifying staff register for export.', true);
  }
}

async function submitDialogForm(form) {
  const formType = form.dataset.actionForm;
  const formData = new FormData(form);
  let path = '';
  let method = 'POST';
  let body = {};

  if (formType === 'staff') {
    const aml = [];
    for (const row of form.querySelectorAll('.aml-row')) {
      const naaValue = row.querySelector('[name="naaId"]').value;
      const amlNumber = row.querySelector('[name="amlNumber"]').value.trim();
      const issueDate = row.querySelector('[name="issueDate"]').value;
      const expiryDate = row.querySelector('[name="expiryDate"]').value;
      if (!naaValue && !amlNumber && !issueDate && !expiryDate) continue;
      if (!naaValue || !amlNumber) return notify('Each licence needs an issuing authority and AML number.', true);
      aml.push({ naaId: Number(naaValue), amlNumber, issueDate: issueDate || null, expiryDate: expiryDate || null });
    }
    const scope = [];
    for (const row of form.querySelectorAll('.scope-row')) {
      const basis = row.querySelector('[name="scopeBasis"]').value;
      const amlIndexValue = row.querySelector('[name="amlIndex"]').value;
      if (basis === 'AMLEndorsed' && (amlIndexValue === '' || Number(amlIndexValue) >= aml.length))
        return notify('Each AML-endorsed scope needs a backing licence.', true);
      scope.push({
        aircraftTypeId: Number(row.querySelector('[name="aircraftTypeId"]').value),
        scopeBasis: basis, amlIndex: basis === 'AMLEndorsed' ? Number(amlIndexValue) : null,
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
      staffNumber: formData.get('staffNumber'), fullName: formData.get('fullName'), email: formData.get('email') || null,
      aml, scope
    };
    path = '/api/staff';
  } else if (formType === 'edit-staff') {
    method = 'PATCH';
    body = {
      fullName: formData.get('fullName'), email: formData.get('email') || null,
      isActive: formData.get('isActive') === 'true', notes: formData.get('notes')
    };
    path = `/api/staff/${encodeURIComponent(form.dataset.id)}`;
  } else if (formType === 'scope') {
    body = {
      aircraftTypeId: Number(formData.get('aircraftTypeId')),
      scopeBasis: formData.get('scopeBasis'),
      staffAmlId: formData.get('staffAmlId') ? Number(formData.get('staffAmlId')) : null,
      category: formData.get('category'), level: formData.get('level'),
      location: formData.get('location') || null,
      effectiveFrom: formData.get('effectiveFrom'),
      effectiveTo: formData.get('effectiveTo') || null,
      notes: formData.get('notes')
    };
    path = `/api/staff/${encodeURIComponent(form.dataset.id)}/scope`;
  } else if (formType === 'end-scope') {
    body = { effectiveTo: formData.get('effectiveTo'), notes: formData.get('notes') };
    path = `/api/staff/${encodeURIComponent(form.dataset.id)}/scope/${encodeURIComponent(form.dataset.scopeId)}/end`;
    method = 'PATCH';
  } else if (formType === 'training') {
    body = {
      organizationId: isAdmin() ? Number(formData.get('organizationId')) : null,
      stationId: Number(formData.get('stationId')), trainerStaffId: Number(formData.get('trainerStaffId')),
      sessionDate: formData.get('sessionDate'), venue: formData.get('venue') || null,
      materialIds: formData.getAll('materialIds').map(Number),
      attendeeStaffIds: formData.getAll('attendeeStaffIds').map(Number)
    };
    path = '/api/training-sessions';
  } else if (formType === 'nomination') {
    const evidenceRows = [...form.querySelectorAll('.evidence-row')];
    const evidence = evidenceRows.map((row) => ({
      basis: row.querySelector('[name="evidenceBasis"]').value,
      documentPath: row.querySelector('[name="evidenceDocument"]').value.trim(),
      documentName: row.querySelector('[name="evidenceDocument"]').value.split('/').pop()
    })).filter((item) => item.basis && item.documentPath);
    if (!evidence.length) return notify('Attach at least one prerequisite evidence record.', true);
    body = { staffId: Number(formData.get('staffId')), evidence };
    path = '/api/trainer-nominations';
  } else if (formType === 'approval') {
    body = { organizationId: Number(formData.get('organizationId')), referenceNumber: formData.get('referenceNumber'), validTo: formData.get('validTo') };
    path = '/api/caasl-approvals';
  } else if (formType === 'organization') {
    body = {
      name: formData.get('name'), abbreviation: formData.get('abbreviation'),
      qualityContactName: formData.get('qualityContactName') || null,
      qualityContactEmail: formData.get('qualityContactEmail') || null,
      qualityContactPhone: formData.get('qualityContactPhone') || null,
      contractStart: formData.get('contractStart'), contractEnd: formData.get('contractEnd') || null
    };
    path = '/api/organizations';
  } else if (formType === 'station') {
    body = { organizationId: Number(formData.get('organizationId')), stationCode: formData.get('stationCode'), city: formData.get('city') };
    path = '/api/stations';
  } else if (formType === 'reference') {
    body = { value: formData.get('value'), description: formData.get('description') || null };
    path = `/api/reference/${encodeURIComponent(form.dataset.list)}`;
  } else if (formType === 'material') {
    body = { title: formData.get('title'), moduleType: formData.get('moduleType'), edition: formData.get('edition'), filePath: formData.get('filePath') };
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
  } else {
    return;
  }

  const submit = form.querySelector('button[type="submit"]');
  if (submit) submit.disabled = true;
  try {
    await api(path, { method, body: JSON.stringify(body) });
    const remarkId = formType === 'remark' ? form.dataset.id : null;
    $('#record-dialog').close();
    notify(formType === 'staff' || formType === 'training' || formType === 'nomination' ? 'Submission sent for QA review.' : 'Changes saved.');
    await loadData();
    if (remarkId) await showRemarks(remarkId);
  } catch (error) {
    notify(error.message, true);
    if (submit) submit.disabled = false;
  }
}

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

$('#navigation').addEventListener('click', (event) => {
  const button = event.target.closest('[data-page]');
  if (button && !button.hidden) setPage(button.dataset.page);
});
$('#page-content').addEventListener('click', async (event) => {
  const goButton = event.target.closest('[data-go]');
  if (goButton) return setPage(goButton.dataset.go);
  const verifyAll = event.target.closest('[data-verify-all]');
  if (verifyAll) {
    try {
      const result = await api('/api/staff/verify-all', { method: 'POST' });
      notify(`${value(result, 'verifiedCount')} staff records verified.`);
      await loadData();
    } catch (error) { notify(error.message, true); }
    return;
  }
  const staffVerify = event.target.closest('[data-staff-verify]');
  if (staffVerify) {
    try {
      await api(`/api/staff/${encodeURIComponent(staffVerify.dataset.staffVerify)}/verify`, { method: 'POST' });
      notify('Staff verification recorded.');
      await loadData();
    } catch (error) { notify(error.message, true); }
    return;
  }
  const formButton = event.target.closest('[data-open-form]');
  if (formButton) return openActionForm(formButton.dataset.openForm);
  const referenceButton = event.target.closest('[data-reference-add]');
  if (referenceButton) return openActionForm('reference', referenceButton.dataset.referenceAdd);
  if (event.target.closest('[data-material-add]')) return openActionForm('material');
  const staffDetail = event.target.closest('[data-staff-detail]');
  if (staffDetail) return showStaffDetails(staffDetail.dataset.staffDetail);
  if (event.target.closest('[data-scope-add]')) return openActionForm('scope', value(state.staffDetails?.staff, 'staffId'));
  const endScope = event.target.closest('[data-scope-end]');
  if (endScope) return openActionForm('scope-end', `${value(state.staffDetails?.staff, 'staffId')}:${endScope.dataset.scopeEnd}`);
  const staffEdit = event.target.closest('[data-staff-edit]');
  if (staffEdit) return openActionForm('edit-staff', staffEdit.dataset.staffEdit);
  const staffAction = event.target.closest('[data-staff-action]');
  if (staffAction) return openActionForm(staffAction.dataset.staffAction, staffAction.dataset.id);
  const sessionDetail = event.target.closest('[data-session-detail]');
  if (sessionDetail) return showTrainingDetails(sessionDetail.dataset.sessionDetail);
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
  const reviewButton = event.target.closest('[data-review]');
  if (reviewButton) handleReview(reviewButton);
});
$('#record-dialog-content').addEventListener('change', (event) => {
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
$('#record-dialog-content').addEventListener('click', (event) => {
  if (event.target.closest('[data-dialog-cancel]')) $('#record-dialog').close();
  if (event.target.closest('[data-print-letter]')) return printTrainerLetter();
  const addRow = event.target.closest('[data-add-row]');
  if (addRow?.dataset.addRow === 'aml') {
    const container = $('#aml-rows');
    container.insertAdjacentHTML('beforeend', amlRowMarkup(container.querySelectorAll('.aml-row').length));
    syncAmlLinks();
  } else if (addRow?.dataset.addRow === 'scope') {
    const container = $('#scope-rows');
    container.insertAdjacentHTML('beforeend', scopeRowMarkup(new Date().toISOString().slice(0, 10), container.querySelectorAll('.scope-row').length));
    syncAmlLinks();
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