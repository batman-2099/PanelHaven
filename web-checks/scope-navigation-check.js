// Run in the browser console on an idle Library, sign-in, or required-password screen.
// Works with an empty catalog, at desktop or mobile width; no server writes.
(async () => {
  const $ = id => document.getElementById(id);
  const assert = (ok, message) => { if (!ok) throw new Error(message); };
  const menu = $('browse-menu'), nav = $('browse-nav');
  const response = await fetch('/api/session');
  assert(response.ok, 'Could not load session.');
  const session = await response.json();
  if (!session.authenticated || session.mustChangePassword) {
    assert(menu.hidden && $('admin-actions').hidden && $('account-menu').hidden, 'Restricted session exposes navigation or administration.');
    assert($('logout').checkVisibility() === !!session.authenticated, 'Required-password users must still be able to sign out.');
    console.log('PASS: navigation is unavailable in a restricted session.');
    return;
  }
  const titles = { library: 'Your library', archived: 'Archived comicbooks', unsorted: 'Unsorted intake' };
  const loaded = () => /^Page \d+ of \d+$/.test($('library-page').textContent);
  assert(!$('library-view').hidden && !menu.hidden && $('library-title').textContent === titles.library && $('book-status').value === 'all' && !$('books').hasAttribute('aria-busy') && loaded() && !document.querySelector('dialog[open]'), 'Start in a successfully loaded Library with All books and no dialog open.');
  $('account-menu').open = true;
  assert($('server-settings').checkVisibility() === (session.role === 'admin') && $('change-password').checkVisibility(), 'Account menu does not respect this role.');
  $('change-password').focus();
  $('logout').focus();
  assert(!$('account-menu').open && document.activeElement === $('logout'), 'Account menu obscured the next keyboard target.');
  const waitForScope = async (area, view, selector) => {
    const deadline = Date.now() + 10000;
    while (location.hash !== (area === 'unsorted' ? '#unsorted' : '#library') || $('book-status').value !== view || $('books').hasAttribute('aria-busy') || !nav.querySelector(`${selector}[aria-current="page"]`)) {
      if (Date.now() > deadline) throw new Error(`Did not restore ${area}/${view} with the correct URL, filters and active destination.`);
      await new Promise(resolve => setTimeout(resolve, 25));
    }
    assert(nav.querySelectorAll('[aria-current]').length === 1, 'More than one active destination.');
    const title = selector.startsWith('[data-list') ? $('reading-list').selectedOptions[0].text.replace(/ \(smart\)$/, '')
      : view === 'all' ? titles[area] : nav.querySelector(selector).textContent.trim();
    assert($('library-title').textContent === title && document.title.startsWith(title + ' —'), 'Page and browser titles must identify the selected scope.');
    assert($('library-title').classList.contains('sr-only') === (title === titles.library), 'Only the default library heading should be hidden.');
    assert(loaded(), `${area}/${view}: ${$('library-status').textContent}`);
  };
  const choose = async (area, view, selector) => {
    if (!menu.open) menu.querySelector('summary').click();
    const button = nav.querySelector(selector);
    assert(button.checkVisibility(), 'Destination is not reachable.');
    button.click();
    await waitForScope(area, view, selector);
    assert(document.activeElement === $('library-title') && (!matchMedia('(max-width: 900px)').matches || !menu.open), 'Scope change failed to focus the heading or dismiss mobile navigation.');
  };
  await choose('archived', 'all', '[data-area="archived"]');
  await choose('library', 'in-progress', '[data-view="in-progress"]');
  history.back(); await waitForScope('archived', 'all', '[data-area="archived"]');
  history.forward(); await waitForScope('library', 'in-progress', '[data-view="in-progress"]');
  await choose('unsorted', 'all', '[data-area="unsorted"]');
  history.back(); await waitForScope('library', 'in-progress', '[data-view="in-progress"]');
  history.go(-2);
  await waitForScope('library', 'all', '[data-area="library"]');
  for (const option of [...$('reading-list').options].filter(option => option.value).slice(0, 2)) {
    const selector = `[data-list="${CSS.escape(option.value)}"]`;
    await choose('library', 'all', selector);
    assert($('reading-list').value === option.value && $('stack-by').value === 'none', 'Sidebar list did not open its issues.');
    if (!option.text.endsWith(' (smart)')) assert($('book-sort').value === 'list', 'Manual list did not use its saved order.');
    history.back(); await waitForScope('library', 'all', '[data-area="library"]');
    assert(!$('reading-list').value, 'Back did not clear the list filter.');
    history.forward(); await waitForScope('library', 'all', selector);
    assert($('reading-list').value === option.value, 'Forward lost the selected list.');
    history.back(); await waitForScope('library', 'all', '[data-area="library"]');
  }
  console.log(`PASS: scope selection, same-URL Back/Forward, Unsorted route, focus and ${session.role} permissions.`);
})();
