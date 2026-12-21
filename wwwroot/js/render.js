import { state, value, escapeHtml, isAdmin, isInternal, isAmo, stationMatches } from './core.js?v=11';

export function statusPill(status) {
  const normalized = String(status || 'Unknown');
  const className = normalized.toLowerCase().replace(/[^a-z]+/g, '-');
  return `<span class="status-pill status-${escapeHtml(className)}">${escapeHtml(normalized)}</span>`;
}

export function formatDate(date) {
  if (!date) return '—';
  const parsed = new Date(date);
  return Number.isNaN(parsed.getTime())
    ? escapeHtml(date)
    : parsed.toLocaleDateString(undefined, { year: 'numeric', month: 'short', day: 'numeric', timeZone: 'UTC' });
}

export function formatDateTime(date) {
  if (!date) return '—';
  const parsed = new Date(date);
  return Number.isNaN(parsed.getTime())
    ? escapeHtml(date)
    : parsed.toLocaleString(undefined, { year: 'numeric', month: 'short', day: 'numeric', hour: '2-digit', minute: '2-digit' });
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
  return query
    ? items.filter((item) => fields.some((field) => String(value(item, field) ?? '').toLowerCase().includes(query)))
    : items;
}

export function sectionHeading(title, description, searchable = false, extra = '', actions = '', filterBar = '') {
  return `<div class="page-heading"><div><p class="eyebrow">AEROAUTH / OPERATIONS</p><h1>${escapeHtml(title)}</h1><p>${escapeHtml(description)}</p></div><span class="date-label">${new Date().toLocaleDateString(undefined, { weekday: 'long', month: 'long', day: 'numeric', year: 'numeric' })}</span></div>
    <div class="content-panel"><div class="panel-heading"><div><h2>${escapeHtml(title)}</h2><p>${extra || 'Records available to your account'}</p></div><div class="panel-actions">${searchable ? '<div class="table-tools"><input id="table-search" class="search-input" type="search" placeholder="Search records" aria-label="Search records"></div>' : ''}${actions}</div></div>${filterBar}`;
}

/** GA-002: Station filter bar — All stations selected by default */
export function renderStationFilterBar(showDetailShortcut = true) {
  const stations = state.data.stations || [];
  if (!stations.length) return '';
  const allActive = state.selectedStations.length === 0;
  const chips = stations.map((s) => {
    const id = Number(value(s, 'stationId'));
    const code = value(s, 'stationCode');
    const org = value(s, 'organizationAbbreviation');
    const active = state.selectedStations.includes(id);
    const label = isAmo() ? code : `${org} · ${code}`;
    return `<button type="button" class="station-chip ${active ? 'active' : ''}" data-station-filter="${id}">${escapeHtml(label)}</button>`;
  }).join('');
  const detailShortcut = showDetailShortcut && state.selectedStations.length === 1
    ? `<button type="button" class="station-chip-detail" data-open-station="${state.selectedStations[0]}">Open station detail →</button>`
    : '';
  return `<div class="station-filter-bar" role="group" aria-label="Filter by station">
    <span class="station-filter-label">Stations:</span>
    <button type="button" class="station-chip ${allActive ? 'active' : ''}" data-station-filter="all">All stations (${stations.length})</button>
    ${chips}
    ${detailShortcut}
  </div>`;
}

/** GA-006: Inline document list markup for a staff member */
function renderInlineDocsRow(staffId, colspan) {
  const docs = state.staffDocsCache.get(String(staffId));
  if (!docs) {
    return `<tr class="inline-docs-row"><td colspan="${colspan}"><div class="inline-docs-box"><div class="inline-docs-head"><span>Loading documents…</span></div></div></td></tr>`;
  }
  const rows = docs.map((d) => {
    const docId = value(d, 'documentArchiveId');
    const status = value(d, 'status');
    const actions = [
      `<a class="action-button" href="/api/documents/${escapeHtml(docId)}/open" target="_blank" rel="noopener">Open</a>`,
      `<a class="action-button" href="/api/documents/${escapeHtml(docId)}/open?download=true" target="_blank" rel="noopener">Download</a>`
    ];
    if (isAdmin() && status !== 'VOID' && status !== 'Superseded') {
      actions.push(`<button class="action-button" data-doc-action="resend" data-id="${escapeHtml(docId)}">Resend</button>`);
      actions.push(`<button class="action-button" data-doc-action="reissue" data-id="${escapeHtml(docId)}">Reissue</button>`);
      actions.push(`<button class="action-button reject" data-doc-action="void" data-id="${escapeHtml(docId)}">Void</button>`);
    }
    return `<tr>
      <td><strong>${escapeHtml(value(d, 'referenceNumber'))}</strong></td>
      <td>${escapeHtml(value(d, 'documentType'))}${value(d, 'moduleType') ? ` · ${escapeHtml(value(d, 'moduleType'))}` : ''}</td>
      <td>${formatDate(value(d, 'issuedAt'))}</td>
      <td>${statusPill(status)}</td>
      <td><div class="row-actions">${actions.join('')}</div></td>
    </tr>`;
  });
  return `<tr class="inline-docs-row"><td colspan="${colspan}">
    <div class="inline-docs-box">
      <div class="inline-docs-head">
        <span>Issued documents &amp; certificates (${docs.length})</span>
        <button type="button" class="action-button" data-toggle-staff-docs="${escapeHtml(staffId)}">Close</button>
      </div>
      ${tableMarkup(['Reference', 'Type', 'Issued', 'Status', 'Actions'], rows, 'No documents issued for this staff member.')}
    </div>
  </td></tr>`;
}

export function staffRows(items, showFullActions = false, showDetails = false) {
  const canEdit = isAdmin() || isAmo(); // GA-010 & GA-026: Edit accessible to both AdminQA and own-org ExternalAMO
  const out = [];
  items.forEach((item) => {
    const staffId = value(item, 'staffId');
    const certCount = Number(value(item, 'certificateCount') || 0);
    const docCount = Number(value(item, 'documentCount') || 0);
    const isExpanded = state.expandedStaffDocs.has(String(staffId));
    const buttons = [];
    if (showDetails) {
      buttons.push(`<button class="action-button" data-staff-detail="${escapeHtml(staffId)}">Details</button>`);
      if (canEdit) buttons.push(`<button class="action-button" data-staff-edit="${escapeHtml(staffId)}">Edit</button>`);
      if ((isAmo() || isAdmin()) && value(item, 'isActive') && !value(item, 'isFrozen') && value(item, 'reviewStatus') === 'Approved') {
        buttons.push(`<button class="action-button" data-staff-verify="${escapeHtml(staffId)}">${value(item, 'verificationStatus') === 'Verified' ? 'Re-verify' : 'Verify'}</button>`);
      }
      if (isAdmin() && showFullActions) {
        buttons.push(`<button class="action-button" data-staff-action="${value(item, 'isFrozen') ? 'unfreeze' : 'freeze'}" data-id="${escapeHtml(staffId)}">${value(item, 'isFrozen') ? 'Unfreeze' : 'Freeze'}</button>`);
      }
    }
    const stationBtn = `<button type="button" class="station-pill-btn" data-open-station="${escapeHtml(value(item, 'stationId'))}">${escapeHtml(value(item, 'stationCode'))}</button>`;
    if (!showDetails) {
      out.push(`<tr>
        <td><div class="primary-cell"><strong>${escapeHtml(value(item, 'fullName'))}</strong><span>${escapeHtml(value(item, 'staffNumber'))}</span></div></td>
        <td>${escapeHtml(value(item, 'organizationAbbreviation'))} · ${stationBtn}</td>
        <td>${escapeHtml(value(item, 'email') || '—')}</td>
        <td>${value(item, 'isFrozen') ? statusPill('Frozen') : statusPill(value(item, 'authorizationStatus') || value(item, 'reviewStatus'))}</td>
      </tr>`);
      return;
    }

    const certBtn = `<button type="button" class="cert-count-btn" data-toggle-staff-docs="${escapeHtml(staffId)}" title="View inline certificate & document list">
      ${certCount} cert${certCount === 1 ? '' : 's'}${docCount > certCount ? ` (${docCount} docs)` : ''} ${isExpanded ? '▾' : '▸'}
    </button>`;
    out.push(`<tr>
      <td><div class="primary-cell"><strong>${escapeHtml(value(item, 'fullName'))}</strong><span>${escapeHtml(value(item, 'staffNumber'))}${value(item, 'stampNumber') ? ` · Stamp ${escapeHtml(value(item, 'stampNumber'))}` : ''}</span></div></td>
      <td>${escapeHtml(value(item, 'organizationAbbreviation'))} · ${stationBtn}</td>
      <td>${escapeHtml(value(item, 'email') || '—')}</td>
      <td>${value(item, 'isFrozen') ? statusPill('Frozen') : statusPill(value(item, 'authorizationStatus') || value(item, 'reviewStatus'))}</td>
      <td>${statusPill(value(item, 'verificationStatus') || 'Pending')}<small class="table-subtext">${value(item, 'lastVerifiedDate') ? formatDate(value(item, 'lastVerifiedDate')) : 'Never'}</small></td>
      <td>${certBtn}</td>
      <td>${value(item, 'isTrainer') ? statusPill('Trainer') : '—'}</td>
      <td><div class="row-actions">${buttons.join('')}</div></td>
    </tr>`);

    if (isExpanded) {
      out.push(renderInlineDocsRow(staffId, 8));
    }
  });
  return out;
}

export function getDisplayedStaff() {
  const f = state.staffFilters;
  return filtered(state.data.staff, ['fullName', 'staffNumber', 'email', 'organizationAbbreviation', 'stationCode', 'stampNumber'])
    .filter((item) => stationMatches(value(item, 'stationId')))
    .filter((item) => !f.organizationId || String(value(item, 'organizationId')) === String(f.organizationId))
    .filter((item) => !f.status || value(item, 'authorizationStatus') === f.status || value(item, 'reviewStatus') === f.status)
    .filter((item) => !f.verificationStatus || value(item, 'verificationStatus') === f.verificationStatus);
}

export function renderStaffFilterBar() {
  const f = state.staffFilters;
  const orgOpts = (state.data.organizations || [])
    .map((o) => `<option value="${escapeHtml(value(o, 'organizationId'))}" ${String(f.organizationId) === String(value(o, 'organizationId')) ? 'selected' : ''}>${escapeHtml(value(o, 'abbreviation'))}</option>`)
    .join('');
  const acOpts = (state.data.aircraftTypes || []).filter((a) => value(a, 'isActive') !== false)
    .map((a) => `<option value="${escapeHtml(value(a, 'id'))}" ${String(f.aircraftTypeId) === String(value(a, 'id')) ? 'selected' : ''}>${escapeHtml(value(a, 'name'))}</option>`)
    .join('');
  return `<div class="filter-bar">
    ${!isAmo() ? `<select class="filter-select" data-staff-filter="organizationId" aria-label="Organization filter"><option value="">All organizations</option>${orgOpts}</select>` : ''}
    <select class="filter-select" data-staff-filter="status" aria-label="Authorization status filter">
      <option value="">All statuses</option>
      <option value="Active" ${f.status === 'Active' ? 'selected' : ''}>Active</option>
      <option value="Pending" ${f.status === 'Pending' ? 'selected' : ''}>Pending</option>
      <option value="Frozen" ${f.status === 'Frozen' ? 'selected' : ''}>Frozen</option>
      <option value="NoScope" ${f.status === 'NoScope' ? 'selected' : ''}>No Scope</option>
      <option value="Expired" ${f.status === 'Expired' ? 'selected' : ''}>Expired</option>
      <option value="Rejected" ${f.status === 'Rejected' ? 'selected' : ''}>Rejected</option>
    </select>
    <select class="filter-select" data-staff-filter="verificationStatus" aria-label="Verification status filter">
      <option value="">All verification</option>
      <option value="Verified" ${f.verificationStatus === 'Verified' ? 'selected' : ''}>Verified</option>
      <option value="Overdue" ${f.verificationStatus === 'Overdue' ? 'selected' : ''}>Overdue</option>
      <option value="Pending" ${f.verificationStatus === 'Pending' ? 'selected' : ''}>Pending</option>
    </select>
    <select class="filter-select" data-staff-filter="aircraftTypeId" aria-label="Aircraft type filter"><option value="">All aircraft</option>${acOpts}</select>
    <select class="filter-select" data-staff-filter="scopeBasis" aria-label="Scope basis filter">
      <option value="">All scope bases</option>
      <option value="AMLEndorsed" ${f.scopeBasis === 'AMLEndorsed' ? 'selected' : ''}>AML Endorsed</option>
      <option value="MOETaskBased" ${f.scopeBasis === 'MOETaskBased' ? 'selected' : ''}>MOE Task-Based</option>
    </select>
    <button type="button" class="action-button" data-staff-filter-clear>Reset filters</button>
  </div>`;
}

export function trainingRows(items) {
  return items.map((item) => `<tr>
    <td><strong>${escapeHtml(value(item, 'organizationAbbreviation'))}</strong> · <button type="button" class="station-pill-btn" data-open-station="${escapeHtml(value(item, 'stationId'))}">${escapeHtml(value(item, 'stationCode'))}</button></td>
    <td>${formatDate(value(item, 'sessionDate'))}</td>
    <td>${escapeHtml(value(item, 'trainerName'))}</td>
    <td>${escapeHtml(value(item, 'moduleCount') ?? '—')} module(s) · ${escapeHtml(value(item, 'attendees'))} attendee(s)</td>
    <td>${statusPill(value(item, 'status'))}</td>
    <td><button class="action-button" data-session-detail="${escapeHtml(value(item, 'sessionId'))}">Details</button></td>
  </tr>`);
}

export function approvalRows(items) {
  return items.map((item) => {
    const days = Number(value(item, 'daysRemaining'));
    const stopWork = Boolean(value(item, 'isStopWorkPending'));
    const urgency = Number.isFinite(days) && days <= 90 && value(item, 'status') === 'Active';
    const id = escapeHtml(value(item, 'approvalId'));
    const statusBadge = stopWork
      ? `<span class="status-pill status-void" title="Informational pending action — records are NOT automatically frozen or blocked">Stop-Work Notice</span>`
      : urgency ? `<span class="status-pill status-pending">${escapeHtml(value(item, 'status'))} (Expiring)</span>` : statusPill(value(item, 'status'));
    return `<tr>
      <td>${escapeHtml(value(item, 'organizationAbbreviation'))}</td>
      <td><strong>${escapeHtml(value(item, 'referenceNumber'))}</strong></td>
      <td>${formatDate(value(item, 'validTo'))}</td>
      <td>${Number.isFinite(days) ? `${days} days` : '—'}</td>
      <td>${statusBadge}</td>
      <td><div class="row-actions"><button class="action-button" data-remarks="${id}">Remarks</button>${isAdmin() && value(item, 'status') === 'Active' ? `<button class="action-button reject" data-discontinue="${id}">Discontinue</button>` : ''}</div></td>
    </tr>`;
  });
}

export function nominationRows(items) {
  return items.map((item) => {
    const letter = value(item, 'authorizationLetterNumber');
    const docId = value(item, 'documentArchiveId');
    const output = letter
      ? `<div class="row-actions">
          <button class="action-button" data-letter="${escapeHtml(value(item, 'trainerNominationId'))}">View letter</button>
          ${docId ? `<a class="action-button" href="/api/documents/${escapeHtml(docId)}/open" target="_blank" rel="noopener">PDF</a>` : ''}
        </div>`
      : '—';
    return `<tr><td><div class="primary-cell"><strong>${escapeHtml(value(item, 'staffName'))}</strong><span>${escapeHtml(value(item, 'staffNumber'))}</span></div></td><td>${escapeHtml(value(item, 'organizationAbbreviation'))}</td><td>${statusPill(value(item, 'status'))}</td><td>${formatDate(value(item, 'submittedAt'))}</td><td>${escapeHtml(letter || '—')}</td><td>${output}</td></tr>`;
  });
}

export function reviewRows(items) {
  return items.map((item) => {
    const type = value(item, 'itemType');
    const id = value(item, 'itemId');
    // GA-025: Always show Inspect submission so Admin QA can review complete details before approving
    const inspectBtn = `<button class="action-button" data-review-inspect data-type="${escapeHtml(type)}" data-id="${escapeHtml(id)}">Inspect</button>`;
    const actions = isAdmin()
      ? `<div class="row-actions">${inspectBtn}<button class="action-button approve" data-review="approve" data-type="${escapeHtml(type)}" data-id="${escapeHtml(id)}">Approve</button><button class="action-button reject" data-review="reject" data-type="${escapeHtml(type)}" data-id="${escapeHtml(id)}">Reject</button></div>`
      : inspectBtn;
    return `<tr><td>${statusPill(type)}</td><td><strong>${escapeHtml(value(item, 'description'))}</strong></td><td>${escapeHtml(value(item, 'organizationId'))}</td><td>${formatDate(value(item, 'submittedAt'))}</td><td>${actions}</td></tr>`;
  });
}

export function documentRows(items) {
  return items.map((d) => {
    const docId = value(d, 'documentArchiveId');
    const status = value(d, 'status');
    const actions = [
      `<a class="action-button" href="/api/documents/${escapeHtml(docId)}/open" target="_blank" rel="noopener">Open</a>`,
      `<a class="action-button" href="/api/documents/${escapeHtml(docId)}/open?download=true" target="_blank" rel="noopener">Download</a>`
    ];
    // GA-023: Strictly Admin QA only for Resend, Reissue, Void!
    if (isAdmin() && status !== 'VOID' && status !== 'Superseded') {
      actions.push(`<button class="action-button" data-doc-action="resend" data-id="${escapeHtml(docId)}">Resend</button>`);
      actions.push(`<button class="action-button" data-doc-action="reissue" data-id="${escapeHtml(docId)}">Reissue</button>`);
      actions.push(`<button class="action-button reject" data-doc-action="void" data-id="${escapeHtml(docId)}">Void</button>`);
    }
    return `<tr>
      <td><strong>${escapeHtml(value(d, 'referenceNumber'))}</strong></td>
      <td>${escapeHtml(value(d, 'documentType'))}${value(d, 'moduleType') ? `<small class="table-subtext">${escapeHtml(value(d, 'moduleType'))}</small>` : ''}</td>
      <td>${escapeHtml(value(d, 'organizationAbbreviation') || '—')}</td>
      <td>${escapeHtml(value(d, 'staffName') || '—')}${value(d, 'staffNumber') ? `<small class="table-subtext">${escapeHtml(value(d, 'staffNumber'))}</small>` : ''}</td>
      <td>${formatDate(value(d, 'issuedAt'))}</td>
      <td>${statusPill(status)}${value(d, 'reason') ? `<small class="table-subtext" title="${escapeHtml(value(d, 'reason'))}">${escapeHtml(String(value(d, 'reason')).slice(0, 32))}</small>` : ''}</td>
      <td><div class="row-actions">${actions.join('')}</div></td>
    </tr>`;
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
    const active = value(item, 'isActive') !== false;
    const actions = [];
    if (isAdmin() && !current) actions.push(`<button class="action-button" data-material-current="${escapeHtml(value(item, 'materialId'))}">Set current</button>`);
    if (isAdmin()) actions.push(`<button class="action-button" data-material-active="${active ? 'false' : 'true'}" data-id="${escapeHtml(value(item, 'materialId'))}">${active ? 'Deactivate' : 'Activate'}</button>`);
    return `<tr><td>${escapeHtml(value(item, 'title'))}</td><td>${escapeHtml(value(item, 'moduleType'))}</td><td>${escapeHtml(value(item, 'edition'))}</td><td>${statusPill(current ? 'Current' : 'Archived')}</td><td>${actions.join(' ') || '—'}</td></tr>`;
  });
  const materialAction = isAdmin() ? '<button class="button button-primary" data-material-add>Upload edition</button>' : '';
  return `<div class="page-heading"><div><p class="eyebrow">AEROAUTH / ADMINISTRATION</p><h1>Reference data</h1><p>Controlled lists and training material editions used by submissions.</p></div></div>
    ${referencePanel('aircraft-types', 'Aircraft types', state.data.aircraftTypes)}
    ${referencePanel('issuing-naas', 'Issuing authorities', state.data.naas)}
    ${referencePanel('freeze-reasons', 'Freeze reasons', state.data.freezeReasons)}
    <section class="content-panel"><div class="panel-heading"><div><h2>Training materials</h2><p>${materials.length} editions on file</p></div>${materialAction}</div>${tableMarkup(['Title', 'Module', 'Edition', 'Status', 'Action'], materials, 'No training material editions on file.')}</section>`;
}

/** GA-012: Built-in horizontal bar chart of overdue months (out of 6) by organization — no Power BI required */
export function renderVerificationDashboardChart() {
  const dash = state.data.verificationDashboard;
  const orgs = value(dash, 'organizations') || [];
  if (!orgs.length) return '';

  const rows = orgs.map((o) => {
    const overdueMonths = Number(value(o, 'overdueMonths') || 0);
    const maxMonths = Number(value(o, 'maxMonths') || 6);
    const pct = Math.max(overdueMonths === 0 ? 3 : 0, Math.round((overdueMonths / maxMonths) * 100));
    const level = String(value(o, 'delayLevel') || 'OnTime').toLowerCase();
    const dots = (value(o, 'monthlyBreakdown') || []).map((m) => {
      const overdue = Boolean(value(m, 'isOverdue'));
      const title = `${value(m, 'label')}: ${value(m, 'verifiedCount')}/${value(m, 'expectedCount')} verified${overdue ? ' (Overdue)' : ' (Complete)'}`;
      return `<span class="month-dot ${overdue ? 'overdue' : 'ok'}" title="${escapeHtml(title)}">${escapeHtml(String(value(m, 'label')).slice(0, 1))}</span>`;
    }).join('');
    return `<div class="verif-row">
      <div class="verif-org">
        <strong>${escapeHtml(value(o, 'organizationName'))} (${escapeHtml(value(o, 'abbreviation'))})</strong>
        <span>${value(o, 'overdueStaff')} overdue / ${value(o, 'totalStaff')} staff</span>
      </div>
      <div class="verif-bar-track" title="${overdueMonths} of ${maxMonths} months overdue (${escapeHtml(value(o, 'delayLevel'))})">
        <div class="verif-bar-fill level-${escapeHtml(level)}" style="width:${pct}%"></div>
      </div>
      <div class="verif-bar-score">${overdueMonths} / ${maxMonths} mo</div>
      <div class="verif-month-dots" aria-label="Last 6 months">${dots}</div>
    </div>`;
  }).join('');

  return `<section class="content-panel verif-chart-panel">
    <div class="panel-heading">
      <div>
        <h2>Staff Verification — Overdue Months by Organization (Last 6 Months)</h2>
        <p>Threshold: ${escapeHtml(value(dash, 'thresholdDays') || 30)} days · Built-in chart (no Power BI required)</p>
      </div>
      <div class="verif-legend">
        <span><i class="legend-dot legend-ontime"></i>0 (On time)</span>
        <span><i class="legend-dot legend-warning"></i>1–2 (Warning)</span>
        <span><i class="legend-dot legend-elevated"></i>3–4 (Elevated)</span>
        <span><i class="legend-dot legend-critical"></i>5–6 (Critical)</span>
      </div>
    </div>
    <div class="verif-chart">${rows}</div>
  </section>`;
}

/** GA-018 & GA-014: Notification banners on landing page */
function renderLandingBanners() {
  const notifs = state.data.notifications || [];
  const unreadMaterials = notifs.filter((n) => !value(n, 'isRead') && value(n, 'notificationType') === 'TrainingMaterialUploaded');
  const stopWork = notifs.filter((n) => !value(n, 'isRead') && value(n, 'notificationType') === 'StopWorkNotice');
  const parts = [];

  if (stopWork.length) {
    parts.push(`<div class="material-banner stopwork-banner">
      <div class="material-banner-body">
        <strong>⚠ Stop-Work Notice — Pending Action (${stopWork.length})</strong>
        <span>${escapeHtml(value(stopWork[0], 'message'))}</span>
      </div>
      <div class="material-banner-actions">
        ${isInternal() ? '<button type="button" class="button button-primary" data-go="approvals">View approvals</button>' : ''}
        <button type="button" class="action-button" data-dismiss-type="StopWorkNotice">Acknowledge</button>
      </div>
    </div>`);
  }

  if (unreadMaterials.length) {
    const first = unreadMaterials[0];
    parts.push(`<div class="material-banner">
      <div class="material-banner-body">
        <strong>📢 New Applicable Training Material${unreadMaterials.length > 1 ? `s (${unreadMaterials.length})` : ''} Available</strong>
        <span>${escapeHtml(value(first, 'title'))}${unreadMaterials.length > 1 ? ` and ${unreadMaterials.length - 1} more new upload(s)` : ''} — ready to preview and download in your Training Materials library.</span>
      </div>
      <div class="material-banner-actions">
        <button type="button" class="button button-primary" data-go="training-materials">Open library</button>
        <button type="button" class="action-button" data-dismiss-type="TrainingMaterialUploaded">Dismiss</button>
      </div>
    </div>`);
  }
  return parts.join('');
}

export function renderOverview() {
  const staff = state.data.staff.filter((item) => stationMatches(value(item, 'stationId')));
  const training = state.data.training.filter((item) => stationMatches(value(item, 'stationId')));
  const overdueStaff = staff.filter((item) => value(item, 'verificationStatus') === 'Overdue').length;
  const expiring = state.data.approvals.filter((item) => {
    const daysRemaining = Number(value(item, 'daysRemaining'));
    return value(item, 'status') === 'Active' && daysRemaining >= 0 && daysRemaining <= 90;
  }).length;
  const pendingReviews = state.data.review.length;
  const upcoming = [...state.data.approvals]
    .filter((item) => value(item, 'status') === 'Active')
    .sort((a, b) => Number(value(a, 'daysRemaining')) - Number(value(b, 'daysRemaining')))
    .slice(0, 4);
  const recent = [...staff].slice(0, 5);
  return `<div class="page-heading">
      <div><p class="eyebrow">AEROAUTH / OPERATIONS</p><h1>Good ${new Date().getHours() < 12 ? 'morning' : new Date().getHours() < 18 ? 'afternoon' : 'evening'}.</h1><p>Current authorization, verification and training status for your network.</p></div>
      <span class="date-label">${new Date().toLocaleDateString(undefined, { weekday: 'long', month: 'long', day: 'numeric', year: 'numeric' })}</span>
    </div>
    ${renderLandingBanners()}
    ${renderStationFilterBar(true)}
    <div class="stats-grid">
      ${statCard('Certifying staff', staff.length, state.selectedStations.length ? 'in selected station(s)' : 'in scope', 'ST')}
      ${statCard(isAmo() ? 'Overdue verification' : 'Pending review', isAmo() ? overdueStaff : pendingReviews, isAmo() ? 'staff > 30 days' : 'items', isAmo() ? 'OV' : 'QA', (isAmo() ? overdueStaff : pendingReviews) > 0)}
      ${statCard('Training sessions', training.length, 'logged', 'TR')}
      ${statCard('Approvals expiring', expiring, 'within 90 days', 'EX', expiring > 0)}
    </div>
    ${renderVerificationDashboardChart()}
    <div class="overview-grid">
      <section class="content-panel"><div class="panel-heading"><div><h2>Recently listed staff</h2><p>Latest records in your selected station scope</p></div><button class="panel-link" data-go="staff">View staff →</button></div>${tableMarkup(['Staff member', 'Organization · station', 'Email', 'Status'], staffRows(recent))}</section>
      <section class="content-panel"><div class="panel-heading"><div><h2>Approval watch</h2><p>Nearest active expiry dates</p></div>${!isAmo() ? '<button class="panel-link" data-go="approvals">All approvals →</button>' : ''}</div><div class="attention-list">${upcoming.length ? upcoming.map((item) => `<div class="attention-item"><span class="attention-marker" style="${value(item, 'isStopWorkPending') ? 'background:#a6022a' : ''}"></span><div class="attention-copy"><strong>${escapeHtml(value(item, 'organizationAbbreviation'))} · ${escapeHtml(value(item, 'referenceNumber'))}${value(item, 'isStopWorkPending') ? ' (STOP-WORK)' : ''}</strong><span>Expires ${formatDate(value(item, 'validTo'))} · ${escapeHtml(value(item, 'daysRemaining'))} days</span></div></div>`).join('') : '<div class="empty-state">No active approvals are due soon.</div>'}</div></section>
    </div>`;
}

/** GA-016 & GA-015: Dedicated Station Detail Page with complete lifetime activity history */
export function renderStationDetailPage() {
  const detail = state.activeStationDetail;
  if (!detail) return '<div class="loading-state">Loading station details…</div>';
  const st = value(detail, 'station') || {};
  const statusHistory = value(detail, 'statusHistory') || [];
  const staff = value(detail, 'staff') || [];
  const sessions = value(detail, 'sessions') || [];
  const approvals = value(detail, 'approvals') || [];
  const isActive = Boolean(value(st, 'isActive'));
  const stId = value(st, 'stationId');

  const tab = state.stationTab || 'activity';
  const filterCat = state.stationActivityFilter || 'All';
  const activityItems = (state.stationActivity || []).filter((a) => filterCat === 'All' || value(a, 'category') === filterCat);

  let tabBody = '';
  if (tab === 'activity') {
    const categories = ['All', 'Training', 'Approval', 'Staff', 'FreezeUnfreeze', 'TrainerNomination', 'AdminAction', 'StationStatus'];
    const labels = {
      All: 'All activity', Training: 'Training', Approval: 'Approvals', Staff: 'Staff',
      FreezeUnfreeze: 'Freeze / Unfreeze', TrainerNomination: 'Trainer nominations',
      AdminAction: 'Admin Action Log', StationStatus: 'Status changes'
    };
    const filterChips = categories.map((cat) => `<button type="button" class="station-chip ${filterCat === cat ? 'active' : ''}" data-station-activity-filter="${cat}">${labels[cat]}</button>`).join('');
    const listHtml = activityItems.length
      ? activityItems.map((a) => `<article class="activity-item">
          <div>${statusPill(value(a, 'category'))}</div>
          <div><strong>${escapeHtml(value(a, 'title'))}</strong><p>${escapeHtml(value(a, 'details'))}</p><div class="activity-meta">By: ${escapeHtml(value(a, 'actor') || 'System')} · Ref #${escapeHtml(value(a, 'referenceId') || '—')}</div></div>
          <time>${formatDateTime(value(a, 'occurredAt'))}</time>
        </article>`).join('')
      : '<div class="empty-state">No recorded activity for this filter.</div>';
    tabBody = `<div class="filter-bar">${filterChips}</div><div class="activity-timeline">${listHtml}</div>`;
  } else if (tab === 'staff') {
    tabBody = tableMarkup(
      ['Staff member', 'Org · Station', 'Email', 'Status', 'Verification', 'Certificates', 'Designation', 'Actions'],
      staffRows(staff, isAdmin(), true),
      'No staff assigned to this station.'
    );
  } else if (tab === 'sessions') {
    tabBody = tableMarkup(
      ['Session date', 'Venue', 'Trainer', 'Attendees', 'Status', 'Action'],
      sessions.map((s) => `<tr><td>${formatDate(value(s, 'sessionDate'))}</td><td>${escapeHtml(value(s, 'venue') || '—')}</td><td>${escapeHtml(value(s, 'trainerName'))}</td><td>${escapeHtml(value(s, 'attendees'))}</td><td>${statusPill(value(s, 'status'))}</td><td><button class="action-button" data-session-detail="${escapeHtml(value(s, 'sessionId'))}">Details</button></td></tr>`),
      'No training sessions at this station.'
    );
  } else if (tab === 'status-log') {
    tabBody = tableMarkup(
      ['Date', 'QA User', 'Previous', 'New Status', 'Reason'],
      statusHistory.map((l) => `<tr><td>${formatDateTime(value(l, 'performedAt'))}</td><td>${escapeHtml(value(l, 'performedBy'))}</td><td>${value(l, 'previousIsActive') === null || value(l, 'previousIsActive') === undefined ? '—' : statusPill(value(l, 'previousIsActive') ? 'Active' : 'Inactive')}</td><td>${statusPill(value(l, 'isActive') ? 'Active' : 'Inactive')}</td><td>${escapeHtml(value(l, 'reason'))}</td></tr>`),
      'No station status changes logged yet.'
    );
  } else if (tab === 'approvals') {
    tabBody = tableMarkup(
      ['Reference', 'Valid To', 'Remaining', 'Status'],
      approvals.map((a) => `<tr><td><strong>${escapeHtml(value(a, 'referenceNumber'))}</strong></td><td>${formatDate(value(a, 'validTo'))}</td><td>${escapeHtml(value(a, 'daysRemaining'))} days</td><td>${value(a, 'stopWorkNotifiedAt') ? statusPill('Stop-Work') : statusPill(value(a, 'status'))}</td></tr>`),
      'No CAASL approvals recorded for this organization.'
    );
  }

  return `<div class="page-heading">
      <div>
        <p class="eyebrow"><button type="button" class="station-chip-detail" data-go="${isAmo() ? 'overview' : 'organizations'}" style="color:#c9eff5">← Back</button> · STATION DETAIL</p>
        <h1>${escapeHtml(value(st, 'stationCode'))} — ${escapeHtml(value(st, 'city'))} ${statusPill(isActive ? 'Active' : 'Inactive')}</h1>
        <p>${escapeHtml(value(st, 'organizationName'))} (${escapeHtml(value(st, 'organizationAbbreviation'))})${value(st, 'stationName') ? ` · ${escapeHtml(value(st, 'stationName'))}` : ''}</p>
      </div>
      ${isAdmin() ? `<div class="row-actions">
        <button class="button button-quiet" type="button" data-open-edit-station="${escapeHtml(stId)}">Edit station</button>
        <button class="button button-primary" type="button" data-toggle-station-status="${escapeHtml(stId)}" data-next-active="${isActive ? 'false' : 'true'}">${isActive ? 'Deactivate' : 'Activate'} station</button>
      </div>` : ''}
    </div>
    <div class="stats-grid">
      ${statCard('Station staff', value(st, 'staffCount') || 0, 'assigned', 'ST')}
      ${statCard('Trainers', value(st, 'trainerCount') || 0, 'approved', 'TR')}
      ${statCard('Training sessions', value(st, 'sessionCount') || 0, 'lifetime', 'TS')}
      ${statCard('Active approvals', value(st, 'activeApprovalsCount') || 0, 'org level', 'CA', Number(value(st, 'frozenCount') || 0) > 0)}
    </div>
    <div class="content-panel">
      <div class="station-tabs" role="tablist">
        <button type="button" class="station-tab ${tab === 'activity' ? 'active' : ''}" data-station-tab="activity">Lifetime Activity (${(state.stationActivity || []).length})</button>
        <button type="button" class="station-tab ${tab === 'staff' ? 'active' : ''}" data-station-tab="staff">Station Staff (${staff.length})</button>
        <button type="button" class="station-tab ${tab === 'sessions' ? 'active' : ''}" data-station-tab="sessions">Training Sessions (${sessions.length})</button>
        <button type="button" class="station-tab ${tab === 'status-log' ? 'active' : ''}" data-station-tab="status-log">Status Audit History (${statusHistory.length})</button>
        <button type="button" class="station-tab ${tab === 'approvals' ? 'active' : ''}" data-station-tab="approvals">CAASL Approvals (${approvals.length})</button>
      </div>
      ${tabBody}
    </div>`;
}
