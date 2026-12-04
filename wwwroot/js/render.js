import { state, value, escapeHtml, isAdmin, isInternal, isAmo } from './core.js?v=6';

export function statusPill(status) {
  const normalized = String(status || 'Unknown');
  const className = normalized.toLowerCase().replace(/[^a-z]+/g, '-');
  return `<span class="status-pill status-${escapeHtml(className)}">${escapeHtml(normalized)}</span>`;
}

export function formatDate(date) {
  if (!date) return '—';
  const parsed = new Date(date);
  return Number.isNaN(parsed.getTime()) ? escapeHtml(date) : parsed.toLocaleDateString(undefined, { year: 'numeric', month: 'short', day: 'numeric', timeZone: 'UTC' });
}

export function statCard(label, count, caption, mark, orange = false) {
  return `<article class="stat-card"><div class="stat-card-head"><span>${escapeHtml(label)}</span><span class="stat-mark ${orange ? 'orange' : ''}">${escapeHtml(mark)}</span></div><strong class="stat-value">${count}<span class="stat-caption">${escapeHtml(caption)}</span></strong></article>`;
}

export function tableMarkup(headers, rows, emptyMessage = 'No records to show.') {
  if (!rows.length) return `<div class="empty-state">${escapeHtml(emptyMessage)}</div>`;
  return `<div class="table-wrap"><table><thead><tr>${headers.map((header) => `<th>${escapeHtml(header)}</th>`).join('')}</tr></thead><tbody>${rows.join('')}</tbody></table></div>`;
}

export function filtered(items, fields) {
  const query = state.query.trim().toLowerCase();
  return query ? items.filter((item) => fields.some((field) => String(value(item, field) ?? '').toLowerCase().includes(query))) : items;
}

export function sectionHeading(title, description, searchable = false, extra = '', actions = '') {
  return `<div class="page-heading"><div><p class="eyebrow">AEROAUTH / OPERATIONS</p><h1>${escapeHtml(title)}</h1><p>${escapeHtml(description)}</p></div><span class="date-label">${new Date().toLocaleDateString(undefined, { weekday: 'long', month: 'long', day: 'numeric', year: 'numeric' })}</span></div>
    <div class="content-panel"><div class="panel-heading"><div><h2>${escapeHtml(title)}</h2><p>${extra || 'Records available to your account'}</p></div><div class="panel-actions">${searchable ? '<div class="table-tools"><input id="table-search" class="search-input" type="search" placeholder="Search records" aria-label="Search records"></div>' : ''}${actions}</div></div>`;
}

export function staffRows(items, adminActions = false, showDetails = false) {
  return items.map((item) => {
    const buttons = [];
    if (showDetails) buttons.push(`<button class="action-button" data-staff-detail="${escapeHtml(value(item, 'staffId'))}">Details</button>`);
    if (isAmo() && value(item, 'isActive') && !value(item, 'isFrozen')) {
      buttons.push(`<button class="action-button" data-staff-verify="${escapeHtml(value(item, 'staffId'))}">${value(item, 'verificationStatus') === 'Verified' ? 'Verify again' : 'Verify'}</button>`);
    }
    if (adminActions) {
      buttons.push(`<button class="action-button" data-staff-edit="${escapeHtml(value(item, 'staffId'))}">Edit</button>`);
      buttons.push(`<button class="action-button" data-staff-action="${value(item, 'isFrozen') ? 'unfreeze' : 'freeze'}" data-id="${escapeHtml(value(item, 'staffId'))}">${value(item, 'isFrozen') ? 'Unfreeze' : 'Freeze'}</button>`);
    }
    const actions = buttons.length ? `<td><div class="row-actions">${buttons.join('')}</div></td>` : '';
    return `<tr><td><div class="primary-cell"><strong>${escapeHtml(value(item, 'fullName'))}</strong><span>${escapeHtml(value(item, 'staffNumber'))}</span></div></td><td>${escapeHtml(value(item, 'organizationAbbreviation'))} · ${escapeHtml(value(item, 'stationCode'))}</td><td>${escapeHtml(value(item, 'email') || '—')}</td><td>${value(item, 'isFrozen') ? statusPill('Frozen') : statusPill(value(item, 'authorizationStatus') || value(item, 'reviewStatus'))}</td><td>${statusPill(value(item, 'verificationStatus') || 'Pending')}</td><td>${value(item, 'isTrainer') ? 'Trainer' : '—'}</td>${actions}</tr>`;
  });
}

export function trainingRows(items) {
  return items.map((item) => `<tr><td><strong>${escapeHtml(value(item, 'organizationAbbreviation'))} · ${escapeHtml(value(item, 'stationCode'))}</strong></td><td>${formatDate(value(item, 'sessionDate'))}</td><td>${escapeHtml(value(item, 'trainerName'))}</td><td>${escapeHtml(value(item, 'attendees'))}</td><td>${statusPill(value(item, 'status'))}</td><td><button class="action-button" data-session-detail="${escapeHtml(value(item, 'sessionId'))}">Details</button></td></tr>`);
}

export function approvalRows(items) {
  return items.map((item) => {
    const days = Number(value(item, 'daysRemaining'));
    const urgency = Number.isFinite(days) && days <= 90 && value(item, 'status') === 'Active';
    const id = escapeHtml(value(item, 'approvalId'));
    return `<tr><td>${escapeHtml(value(item, 'organizationAbbreviation'))}</td><td><strong>${escapeHtml(value(item, 'referenceNumber'))}</strong></td><td>${formatDate(value(item, 'validTo'))}</td><td>${Number.isFinite(days) ? `${days} days` : '—'}</td><td>${urgency ? `<span class="status-pill status-pending">${escapeHtml(value(item, 'status'))}</span>` : statusPill(value(item, 'status'))}</td><td><div class="row-actions"><button class="action-button" data-remarks="${id}">Remarks</button>${isAdmin() && value(item, 'status') === 'Active' ? `<button class="action-button reject" data-discontinue="${id}">Discontinue</button>` : ''}</div></td></tr>`;
  });
}

export function nominationRows(items) {
  return items.map((item) => {
    const letter = value(item, 'authorizationLetterNumber');
    const output = letter ? `<button class="action-button" data-letter="${escapeHtml(value(item, 'trainerNominationId'))}">View letter</button>` : '—';
    return `<tr><td><div class="primary-cell"><strong>${escapeHtml(value(item, 'staffName'))}</strong><span>${escapeHtml(value(item, 'staffNumber'))}</span></div></td><td>${escapeHtml(value(item, 'organizationAbbreviation'))}</td><td>${statusPill(value(item, 'status'))}</td><td>${formatDate(value(item, 'submittedAt'))}</td><td>${escapeHtml(letter || '—')}</td><td>${output}</td></tr>`;
  });
}

export function reviewRows(items) {
  return items.map((item) => {
    const type = value(item, 'itemType');
    const id = value(item, 'itemId');
    const actions = isAdmin() ? `<div class="row-actions"><button class="action-button approve" data-review="approve" data-type="${escapeHtml(type)}" data-id="${escapeHtml(id)}">Approve</button><button class="action-button reject" data-review="reject" data-type="${escapeHtml(type)}" data-id="${escapeHtml(id)}">Reject</button></div>` : '—';
    return `<tr><td>${statusPill(type)}</td><td><strong>${escapeHtml(value(item, 'description'))}</strong></td><td>${escapeHtml(value(item, 'organizationId'))}</td><td>${formatDate(value(item, 'submittedAt'))}</td><td>${actions}</td></tr>`;
  });
}

export function referencePanel(list, title, items, valueField = 'name') {
  const rows = items.map((item) => {
    const active = Boolean(value(item, 'isActive'));
    return `<tr><td>${escapeHtml(value(item, valueField))}</td><td>${statusPill(active ? 'Active' : 'Inactive')}</td>${isAdmin() ? `<td><button class="action-button" data-reference-active="${active ? 'false' : 'true'}" data-reference-list="${list}" data-id="${escapeHtml(value(item, 'id'))}">${active ? 'Deactivate' : 'Activate'}</button></td>` : ''}</tr>`;
  });
  const headers = isAdmin() ? ['Value', 'Status', 'Action'] : ['Value', 'Status'];
  const add = isAdmin() ? `<button class="button button-primary" data-reference-add="${list}">Add</button>` : '';
  return `<section class="content-panel"><div class="panel-heading"><div><h2>${escapeHtml(title)}</h2><p>${items.length} values</p></div>${add}</div>${tableMarkup(headers, rows, 'No values configured.')}</section>`;
}

export function renderReferenceData() {
  const materials = state.data.materials.map((item) => {
    const current = Boolean(value(item, 'isCurrent'));
    const action = isAdmin() && !current ? `<button class="action-button" data-material-current="${escapeHtml(value(item, 'materialId'))}">Set current</button>` : '—';
    return `<tr><td>${escapeHtml(value(item, 'title'))}</td><td>${escapeHtml(value(item, 'moduleType'))}</td><td>${escapeHtml(value(item, 'edition'))}</td><td>${statusPill(current ? 'Current' : 'Archived')}</td><td>${action}</td></tr>`;
  });
  const materialAction = isAdmin() ? '<button class="button button-primary" data-material-add>Add edition</button>' : '';
  return `<div class="page-heading"><div><p class="eyebrow">AEROAUTH / ADMINISTRATION</p><h1>Reference data</h1><p>Controlled lists and training material editions used by submissions.</p></div></div>
    ${referencePanel('aircraft-types', 'Aircraft types', state.data.aircraftTypes)}
    ${referencePanel('issuing-naas', 'Issuing authorities', state.data.naas)}
    ${referencePanel('freeze-reasons', 'Freeze reasons', state.data.freezeReasons)}
    <section class="content-panel"><div class="panel-heading"><div><h2>Training materials</h2><p>${materials.length} editions on file</p></div>${materialAction}</div>${tableMarkup(['Title', 'Module', 'Edition', 'Status', 'Action'], materials, 'No training material editions on file.')}</section>`;
}

export function renderOverview() {
  const staff = state.data.staff;
  const expiring = state.data.approvals.filter((item) => {
    const daysRemaining = Number(value(item, 'daysRemaining'));
    return value(item, 'status') === 'Active' && daysRemaining >= 0 && daysRemaining <= 90;
  }).length;
  const pendingReviews = state.data.review.length;
  const upcoming = [...state.data.approvals]
    .filter((item) => value(item, 'status') === 'Active' && Number(value(item, 'daysRemaining')) >= 0)
    .sort((a, b) => Number(value(a, 'daysRemaining')) - Number(value(b, 'daysRemaining')))
    .slice(0, 4);
  const recent = [...staff].slice(0, 5);
  return `<div class="page-heading"><div><p class="eyebrow">AEROAUTH / OPERATIONS</p><h1>Good ${new Date().getHours() < 12 ? 'morning' : new Date().getHours() < 18 ? 'afternoon' : 'evening'}.</h1><p>Here is the current authorization picture for your network.</p></div><span class="date-label">${new Date().toLocaleDateString(undefined, { weekday: 'long', month: 'long', day: 'numeric', year: 'numeric' })}</span></div>
    <div class="stats-grid">${statCard('Certifying staff', staff.length, 'in scope', 'ST')}${statCard('Pending review', pendingReviews, 'items', 'QA', true)}${statCard('Training sessions', state.data.training.length, 'logged', 'TR')}${statCard('Approvals expiring', expiring, 'within 90 days', 'EX', expiring > 0)}</div>
    <div class="overview-grid"><section class="content-panel"><div class="panel-heading"><div><h2>Recently listed staff</h2><p>Latest records in your organization scope</p></div><button class="panel-link" data-go="staff">View staff →</button></div>${tableMarkup(['Staff member', 'Organization · station', 'Email', 'Status'], staffRows(recent))}</section>
    <section class="content-panel"><div class="panel-heading"><div><h2>Approval watch</h2><p>Nearest active expiry dates</p></div><button class="panel-link" data-go="approvals">All approvals →</button></div><div class="attention-list">${upcoming.length ? upcoming.map((item) => `<div class="attention-item"><span class="attention-marker"></span><div class="attention-copy"><strong>${escapeHtml(value(item, 'organizationAbbreviation'))} · ${escapeHtml(value(item, 'referenceNumber'))}</strong><span>Expires ${formatDate(value(item, 'validTo'))} · ${escapeHtml(value(item, 'daysRemaining'))} days</span></div></div>`).join('') : '<div class="empty-state">No active approvals are due soon.</div>'}</div></section></div>`;
}
