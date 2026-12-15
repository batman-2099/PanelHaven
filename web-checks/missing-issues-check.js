// Run in the browser console on an idle Library page as an administrator.
// Requires at least one missing-issue report row. Does not write catalog data.
(async () => {
  const $ = id => document.getElementById(id);
  const assert = (value, message) => { if (!value) throw new Error(message); };
  const waitFor = async predicate => {
    const deadline = Date.now() + 15000;
    while (!predicate()) {
      if (Date.now() > deadline) throw new Error("Report navigation timed out.");
      await new Promise(resolve => setTimeout(resolve, 25));
    }
  };
  assert(!$('library-view').hidden && !document.querySelector('dialog[open]'), "Start on an idle Library page.");
  const response = await fetch('/api/maintenance?kind=missing-issues');
  assert(response.ok, "Administrator access is required.");
  const report = await response.json();
  assert(report.items.length > 0, "A missing-issue report row is required.");
  const originalFetch = window.fetch;
  let catalogQuery;
  window.fetch = (input, options) => {
    const url = new URL(input instanceof Request ? input.url : input, location.href);
    if (url.pathname === '/api/books') catalogQuery = url.searchParams;
    return originalFetch(input, options);
  };
  try {
  await waitFor(() => !$('books').hasAttribute('aria-busy') && history.state?.catalog?.hash === location.hash);
  for (const entry of report.items.filter((row, index, rows) => rows.findIndex(other =>
    other.location === row.location && other.series === row.series && other.volume === row.volume) === index)) {
    const volumeLabel = entry.volume === null ? "Volume unknown" : `Vol. ${entry.volume}`;
    const matchesRun = row => {
      const label = row.querySelector('h3')?.textContent;
      return label?.endsWith(volumeLabel) && label.slice(0, -volumeLabel.length).replace(/[,·]\s*$/, '').trimEnd() === entry.series
        && row.querySelector('p.muted')?.textContent.toLowerCase() === entry.location;
    };
    const expectedFilter = { match: "all", rules: [{
      field: "Volume", operator: entry.volume === null ? "isEmpty" : "equals", value: entry.volume === null ? "" : String(entry.volume)
    }] };
    $('clear-filters').click();
    await waitFor(() => $('books').getAttribute('aria-busy') !== 'true');
    $('edit-advanced-filters').click();
    await waitFor(() => !$('smart-list-controls').disabled);
    const rule = $('list-rules').querySelector('.list-rule');
    for (const [selector, value] of [['.rule-field', 'PageCount'], ['.rule-operator', 'greaterThan'], ['.rule-value', '1000000']]) {
      const control = rule.querySelector(selector);
      control.value = value;
      control.dispatchEvent(new Event('change', { bubbles: true }));
    }
    $('list-form').requestSubmit();
    await waitFor(() => {
      const rules = history.state?.catalog?.advancedFilter?.rules;
      return !$('list-dialog').open && $('books').getAttribute('aria-busy') !== 'true' &&
        rules?.length === 1 && rules[0].field === 'PageCount' && rules[0].operator === 'greaterThan' &&
        rules[0].value === '1000000';
    });
    assert(history.state?.catalog?.advancedFilter && !$('books').querySelector('.book-selection'),
      "An applied restrictive advanced filter is required before report navigation.");
    const previousRows = $('maintenance-items').firstElementChild;
    $('maintenance').click();
    $('maintenance-kind').value = 'missing-issues';
    $('maintenance-kind').dispatchEvent(new Event('change', { bubbles: true }));
    await waitFor(() => !previousRows?.isConnected && [...$('maintenance-items').children].some(matchesRun));
    const row = [...$('maintenance-items').children].find(matchesRun);
    assert(row, "Expected report row is absent.");
    const find = row.querySelector('a');
    const search = new URL(find.href);
    assert(search.origin === 'https://getcomics.org' && search.pathname === '/' &&
      search.searchParams.get('s') === `${entry.series} ${entry.first}` &&
      find.target === '_blank' && find.relList.contains('noopener') && find.relList.contains('noreferrer'),
      "Report Find must search the exact series and first missing issue without exposing its opener.");
    $('search').value = 'must not constrain report navigation';
    $('book-status').value = 'completed';
    $('book-sort').value = 'title';
    $('group-by').value = 'publisher';
    $('stack-by').value = 'folder';
    const previousCatalog = history.state?.catalog;
    const view = row.querySelector('button');
    view.click();
    await waitFor(() => !view.disabled && !$('library-view').hidden && !$('maintenance-dialog').open &&
      $('books').getAttribute('aria-busy') !== 'true' && history.state?.catalog &&
      history.state.catalog !== previousCatalog && history.state.catalog.groupKey === entry.series &&
      history.state.catalog.location === entry.location);
    assert(catalogQuery?.get('location') === entry.location && $('group-label').textContent === entry.series
      && !$('group-navigation').hidden, "Report opened the wrong series or location.");
    assert($('search').value === '' && $('book-status').value === 'all' && $('book-sort').value === 'number'
      && $('reading-list').value === '' && $('sort-direction').value === 'asc'
      && $('group-by').value === 'none' && $('stack-by').value === 'series', "Old filters hid the report series.");
    assert(catalogQuery && JSON.stringify(JSON.parse(catalogQuery.get('filter'))) === JSON.stringify(expectedFilter)
      && JSON.stringify(history.state?.catalog?.advancedFilter) === JSON.stringify(expectedFilter),
      "Report navigation did not replace old filters with the selected volume.");
    for (const checkbox of $('books').querySelectorAll('[data-book-id]')) {
      const metadataResponse = await originalFetch(`/api/books/${encodeURIComponent(checkbox.dataset.bookId)}/metadata`);
      assert(metadataResponse.ok, "Could not inspect the opened run.");
      const metadata = await metadataResponse.json();
      const value = metadata.fields.Volume;
      const volume = value === undefined || value.trim() === '' || Number(value) < 0 ? null : Number(value);
      assert(volume === entry.volume, "View series included an issue from another volume.");
    }
    assert($('books').querySelector('.book-selection') && document.activeElement === ($('library-page').parentElement.hidden ? $('library-title') : $('library-page')),
      "Series results or navigation focus are missing.");
    for (const card of $('books').querySelectorAll('.missing-issue')) {
      const issue = card.querySelector('.missing-issue-cover strong').textContent.match(/\d+/)[0];
      const link = card.querySelector('a');
      assert(new URL(link.href).searchParams.get('s') === `${entry.series} ${issue}`,
        "A missing-issue card must search its own issue, not the neighboring existing issue.");
    }
  }
  $('books').querySelector('.book-details').click();
  await waitFor(() => $('details-dialog').open && !$('edit-metadata').hidden);
  $('edit-metadata').click();
  await waitFor(() => !$('metadata-view').hidden && !$('metadata-controls').disabled);
  const draft = $('metadata-fields').querySelector('[data-field="Title"] .apply-change');
  draft.click();
  const previousRow = $('maintenance-items').firstElementChild;
  $('maintenance').click();
  await waitFor(() => $('maintenance-dialog').open && !previousRow?.isConnected && $('maintenance-items').querySelector('button'));
  const originalConfirm = window.confirm;
  try {
    let asked = false;
    window.confirm = () => { asked = true; return false; };
    $('maintenance-items').querySelector('button').click();
    assert(asked && $('maintenance-dialog').open && draft.checked && draft.isConnected,
      'View series did not protect the unsaved metadata draft.');
    window.confirm = () => true;
    $('maintenance-items').querySelector('button').click();
    await waitFor(() => !$('library-view').hidden && !$('maintenance-dialog').open && !$('books').hasAttribute('aria-busy'));
  } finally { window.confirm = originalConfirm; }
  } finally { window.fetch = originalFetch; }
  console.log('PASS: report buttons open exact series, volumes and locations, replace conflicting filters, and focus results.');
})();
