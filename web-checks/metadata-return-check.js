// Run as administrator on an idle Library containing two selectable comics on the same page. No writes.
(async () => {
  const $ = id => document.getElementById(id);
  const assert = (ok, message) => { if (!ok) throw new Error(message); };
  const wait = async predicate => {
    const end = Date.now() + 10000;
    while (!predicate()) {
      if (Date.now() > end) throw new Error(`Metadata return timed out: ${predicate}`);
      await new Promise(resolve => setTimeout(resolve, 25));
    }
  };
  const idle = area => !$('library-view').hidden && $('library-title').textContent === (area === 'archived' ? 'Archived comicbooks' : 'Your library') && !$('books').hasAttribute('aria-busy') && /^Page \d+ of \d+$/.test($('library-page').textContent);
  const editor = () => !$('metadata-view').hidden && !$('metadata-controls').disabled;
  assert(idle('library') && !$('admin-actions').hidden && !document.querySelector('dialog[open]'), 'Start on the idle Library as administrator.');
  $('catalog-arrangement').open = true;
  $('stack-by').value = 'none';
  $('stack-by').dispatchEvent(new Event('change', { bubbles: true }));
  await wait(() => idle('library'));
  for (const bulk of [true, false]) {
    const card = $('books').querySelector('.book-card:not(.group-card)');
    assert(card, 'A Library comicbook is required.');
    const id = card.querySelector('[data-book-id]').dataset.bookId;
    if (bulk) {
      card.querySelector('[data-book-id]').click();
      const second = [...$('books').querySelectorAll('[data-book-id]')].find(input => input.dataset.bookId !== id);
      assert(second, 'A second Library comicbook is required for bulk selection.');
      second.click();
      document.querySelector('.selection-tools').open = true;
      $('bulk-metadata').click();
    } else {
      card.querySelector('.book-details').click();
      await wait(() => $('edit-metadata').checkVisibility());
      $('edit-metadata').click();
    }
    await wait(editor);
    $('browse-menu').open = true;
    const destination = $('browse-nav').querySelector(bulk ? '[data-area="archived"]' : '[data-view="completed"]');
    const arrived = () => idle(bulk ? 'archived' : 'library') && destination.getAttribute('aria-current') === 'page';
    destination.click();
    await wait(arrived);
    history.back(); await wait(editor);
    history.forward(); await wait(arrived);
    assert($('selection-count').textContent.startsWith('0 ') && !$('details-dialog').open, 'Forward leaked metadata context into another catalog scope.');
    history.back(); await wait(editor);
    history.back();
    await wait(() => idle('library') && (bulk ? $('books').querySelectorAll('[data-book-id]:checked').length === 2 && $('books').querySelector(`[data-book-id="${CSS.escape(id)}"]`)?.checked : $('edit-metadata').checkVisibility()));
    if (bulk) $('clear-selection').click();
    else $('details-dialog').querySelector('[data-close]').click();
  }
  console.log('PASS: Back restores the originating selection or details; Forward to Archived or Completed restores neither.');
})();
