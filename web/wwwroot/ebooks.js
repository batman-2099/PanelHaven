const $ = id => document.getElementById(id);
const area = $("reading-area");
const shelfSize = 48;
const pdfAssets = "/vendor/pdfjs-6.5.438/";
const endpoint = id => `/api/ebooks/${encodeURIComponent(id)}`;
const clamp = (n, lo, hi) => Math.max(lo, Math.min(hi, n));
const compare = new Intl.Collator("en", { sensitivity: "base", numeric: true }).compare;
const uncategorized = "Uncategorized";
let routeController, reader, account, catalog = [], saveTimer, writing, signedOut = false;
let role, incoming = false, pageBooks = [], queue, moving;
const selected = new Map();
const unsaved = new Map();

function element(tag, text, className) {
  const node = document.createElement(tag);
  if (text != null) node.textContent = text;
  if (className) node.className = className;
  return node;
}
function urlWith(changes) {
  const url = new URL(location.href);
  url.hash = "";
  for (const [key, value] of Object.entries(changes)) {
    if (value == null) url.searchParams.delete(key);
    else url.searchParams.set(key, value);
  }
  return url.pathname + url.search;
}
function signIn() {
  if (signedOut) return;
  signedOut = true;
  clearTimeout(saveTimer);
  routeController?.abort();
  closeQueue();
  disposeReader();
  unsaved.clear();
  $("main").hidden = true;
  location.replace("/#library");
}
async function request(url, options = {}) {
  const response = await fetch(url, { credentials: "same-origin", ...options });
  if (!response.ok) {
    const details = await response.json().catch(() => ({}));
    options.signal?.throwIfAborted();
    if (response.status === 401 || (response.status === 403 && details.mustChangePassword)) signIn();
    throw Object.assign(new Error(details.error || `Request failed (${response.status}).`), { status: response.status });
  }
  return response;
}
async function json(url, signal) { return (await request(url, { signal })).json(); }
async function sendJson(url, method, body, signal) {
  const response = await request(url, {
    method, signal, body: JSON.stringify(body),
    headers: { "Content-Type": "application/json", "X-PanelHaven-Request": "1" }
  });
  return response.json();
}
async function checkSession(signal) {
  const session = await json("/api/session", signal);
  signal?.throwIfAborted();
  if (!session.authenticated || session.mustChangePassword || (account && account !== session.id)) { signIn(); return; }
  if (account && role !== session.role) { location.reload(); return; }
  role = session.role;
  account = session.id;
}
function position() {
  const overflow = area.scrollHeight - area.clientHeight;
  return { page: reader.page, offset: overflow > 0 ? clamp(area.scrollTop / overflow, 0, 1) : 0 };
}
function restoreOffset(offset) { area.scrollTop = offset * Math.max(0, area.scrollHeight - area.clientHeight); }

// Coalesce scroll events and serialize PUTs: an earlier page must never overwrite a later turn.
function writePositions() {
  if (writing || !unsaved.size || signedOut) return writing;
  writing = (async () => {
    for (const [id] of unsaved) {
      while (unsaved.has(id) && !signedOut) {
        const value = unsaved.get(id);
        try {
          await request(`${endpoint(id)}/position`, {
            method: "PUT", keepalive: true, body: JSON.stringify(value),
            headers: { "Content-Type": "application/json", "X-PanelHaven-Request": "1" }
          });
        } catch { break; } // A removed book must not block other books' saves.
        if (unsaved.get(id) === value) unsaved.delete(id);
      }
    }
    $("save-error").hidden = !unsaved.size || signedOut;
  })().finally(() => { writing = null; });
  return writing;
}
function save() {
  clearTimeout(saveTimer);
  if (!reader?.shown || signedOut) return;
  const value = position();
  if (reader.last?.page === value.page && Math.abs(reader.last.offset - value.offset) < 0.00001) return;
  if (reader.url === location.href && !document.hidden) history.replaceState(value, "");
  reader.last = value;
  unsaved.set(reader.book.id, value);
  writePositions();
}
function disposeReader() {
  if (!reader) return;
  reader.task?.destroy().catch(() => {});
  reader = null;
  area.replaceChildren();
}
function navigate(href, state = null) {
  if (reader?.shown) history.replaceState(position(), "");
  history.pushState(state, "", href);
  route(true);
}
function card(book) {
  const link = element("a");
  link.href = urlWith({ book: book.id, page: null });
  link.dataset.route = "";
  link.dataset.book = book.id;
  const cover = element("span", null, "cover-button");
  cover.setAttribute("aria-hidden", "true");
  cover.append(element("span", book.format.toUpperCase(), "cover-fallback"));
  if (book.cover) {
    const img = element("img");
    img.alt = "";
    img.loading = "lazy";
    img.decoding = "async";
    img.addEventListener("error", () => img.remove(), { once: true });
    img.src = `${endpoint(book.id)}/cover`;
    cover.append(img);
  }
  link.append(cover, element("h2", book.title));
  if (book.author) link.append(element("p", book.author, "muted"));
  link.append(element("p", `${book.category || uncategorized} · ${book.format.toUpperCase()}`, "muted"));
  const item = element("li", null, "book-card");
  item.append(link);
  if (role === "admin") {
    const edit = element("button", "Edit metadata");
    edit.type = "button";
    edit.dataset.edit = book.id;
    edit.setAttribute("aria-label", `Edit metadata for ${book.title}`);
    edit.setAttribute("aria-haspopup", "dialog");
    edit.onclick = () => openReview([book], true);
    item.append(edit);
  }
  if (incoming && role === "admin") {
    const label = element("label", null, "ebook-select");
    const check = element("input");
    check.type = "checkbox";
    check.dataset.select = book.id;
    check.setAttribute("aria-label", `Select ${book.title}`);
    check.onchange = () => {
      if (!check.checked) selected.delete(book.id);
      else if (selected.size < 100) selected.set(book.id, book);
      updateSelection();
    };
    label.append(check, "Select");
    item.append(label);
  }
  return item;
}
function showShelf(books, query, params) {
  const category = params.get("category");
  const key = category?.toLowerCase();
  const categories = new Map();
  if (category) categories.set(key, category);
  for (const book of books) {
    if (book.category) categories.set(book.category.toLowerCase(), book.category);
  }
  const filter = $("ebook-category");
  filter.replaceChildren(new Option("All categories", ""), new Option(uncategorized, ":"),
    ...[...categories.values()].sort(compare).map(name => new Option(name, `:${name}`)));
  filter.value = category === null ? "" : `:${categories.get(key) || ""}`;
  filter.disabled = false;
  const sort = $("ebook-sort").value;
  const value = book => sort === "category" ? book.category || uncategorized : book[sort];
  books = books.filter(book => category === null || (book.category || "").toLowerCase() === key)
    .sort((a, b) => compare(value(a), value(b)) || compare(a.title, b.title) || compare(a.author, b.author) || a.id.localeCompare(b.id));
  const pages = Math.max(1, Math.ceil(books.length / shelfSize));
  const current = clamp(Number.parseInt(params.get("shelf"), 10) || 1, 1, pages);
  const start = (current - 1) * shelfSize;
  pageBooks = books.slice(start, start + shelfSize);
  $("book-list").replaceChildren(...pageBooks.map(card));
  $("ebook-selection").hidden = !incoming || role !== "admin";
  updateSelection();
  $("catalog-status").textContent = books.length
    ? `${books.length} ${books.length === 1 ? "ebook" : "ebooks"}${pages > 1 ? `, page ${current} of ${pages}` : ""}`
    : category !== null ? "No ebooks match these filters. Choose All categories or change the search."
    : query ? "No ebooks match this search. Try another title, author or category."
    : incoming ? "No unsorted ebooks. Add EPUB or PDF files to the unsorted ebook folder."
    : "No ebooks yet. Ask your administrator to configure an ebook folder.";
  $("catalog-pages").hidden = pages === 1;
  $("shelf-prev").hidden = current === 1;
  $("shelf-prev").href = urlWith({ shelf: current > 2 ? current - 1 : null });
  $("shelf-next").hidden = current === pages;
  $("shelf-next").href = urlWith({ shelf: current + 1 });
}

function updateSelection() {
  const count = selected.size;
  $("selection-count").textContent = `${count} of 100 selected`;
  $("clear-selection").disabled = !count;
  $("process-ebooks").textContent = count ? `Process selected (${count})…` : "Process current page…";
  $("process-ebooks").disabled = !count && !pageBooks.length;
  for (const check of $("book-list").querySelectorAll("input[data-select]")) {
    check.checked = selected.has(check.dataset.select);
    check.disabled = !check.checked && count >= 100;
  }
}
$("clear-selection").onclick = () => { selected.clear(); updateSelection(); };
$("process-ebooks").onclick = () => {
  if (role !== "admin" || !incoming || queue || moving || $("ebook-selection").hidden) return;
  const books = selected.size ? [...selected.values()] : pageBooks;
  if (!books.length || books.length > 100) return;
  openReview(books, false);
};
function openReview(books, edit) {
  if (role !== "admin" || moving || queue) return;
  queue = { books, edit, index: 0, moved: 0 };
  $("intake-title").textContent = edit ? "Edit ebook metadata" : "Process ebooks";
  $("intake-scope").textContent = edit ? "Save these details to the library without changing or moving the ebook file."
    : (selected.size ? "Selected ebooks across pages" : "Current page only") +
      `: ${books.length}. Accept saves the details and moves the file using its title and author. Skip leaves it in Unsorted.`;
  $("intake-paths").hidden = $("intake-actions").hidden = edit;
  $("preview-intake").textContent = edit ? "Save metadata" : "Update preview";
  $("queue-result").hidden = true;
  $("intake-dialog").showModal();
  reviewNext();
}
function closeQueue(outcome) {
  if (!queue) return;
  const { moved, controller, edit } = queue;
  clearMatches();
  controller?.abort();
  queue = null;
  $("intake-dialog").close();
  if (!outcome || edit) return;
  if (moved) {
    const params = new URLSearchParams(location.search);
    showShelf(catalog, params.get("q"), params);
  }
  $("queue-result").textContent = `${outcome} ${moved} moved to the ebook library.`;
  $("queue-result").hidden = false;
  ($("process-ebooks").disabled ? $("shelf-title") : $("process-ebooks")).focus();
}
function reviewNext() {
  const book = queue.books[queue.index];
  if (!book) { closeQueue("Review complete."); return; }
  clearMatches();
  $("queue-item").textContent = queue.edit ? book.title : `${queue.index + 1} of ${queue.books.length}: ${book.title}`;
  $("filing-title").value = book.title;
  $("filing-author").value = book.author || "";
  $("filing-category").value = book.category || "";
  $("intake-status").textContent = "";
  $("preview-intake").disabled = false;
  $("intake-source").textContent = "—";
  $("queue-item").focus();
  if (!queue.edit) previewIntake();
}
function invalidatePreview(message) {
  queue.controller?.abort();
  queue.approval = null;
  $("accept-intake").disabled = true;
  $("intake-destination").textContent = "—";
  $("preview-intake").disabled = false;
  $("intake-status").textContent = message;
}
async function previewIntake() {
  if (!queue || moving) return;
  invalidatePreview("Checking the source and destination…");
  const hints = reviewedFields();
  if (!hints.title) { $("intake-status").textContent = "Enter a title, then update the preview."; return; }
  const { signal } = queue.controller = new AbortController();
  const book = queue.books[queue.index];
  $("preview-intake").disabled = true;
  try {
    const result = await sendJson(`${endpoint(book.id)}/intake/preview`, "POST", hints, signal);
    signal.throwIfAborted();
    if (!result?.source || !result.destination || !result.revision) throw new Error("Incomplete preview from the server.");
    $("intake-source").textContent = result.source;
    $("intake-destination").textContent = result.destination;
    queue.approval = { ...hints, revision: result.revision };
    $("accept-intake").disabled = false;
    $("intake-status").textContent = "Review the details and destination before accepting this move.";
  } catch (error) {
    if (!signal.aborted) invalidatePreview(`${error.message} Update the preview to try again, or skip this ebook.`);
  }
}
function reviewedFields() {
  return { title: $("filing-title").value.trim(), author: $("filing-author").value.trim(), category: $("filing-category").value.trim() };
}
function clearMatches() {
  queue?.matching?.abort();
  $("ebook-matches").replaceChildren();
  $("ebook-matches").hidden = true;
  $("match-status").textContent = "";
  $("search-matches").disabled = false;
}
$("search-matches").onclick = async () => {
  if (!queue || moving) return;
  clearMatches();
  const { title, author } = reviewedFields();
  if (!title) { $("match-status").textContent = "Enter a title to search Open Library."; $("filing-title").focus(); return; }
  const { signal } = queue.matching = new AbortController();
  $("search-matches").disabled = true;
  $("match-status").textContent = "Searching Open Library…";
  try {
    const results = await json(`/api/ebooks/matches?${new URLSearchParams({ title, author })}`, signal);
    signal.throwIfAborted();
    $("match-status").textContent = results.length
      ? "Choose a suggestion to copy its available fields, then review your changes."
      : "No suggestions found. Change the title or author, or enter the details yourself.";
    for (const match of results) {
      const choice = element("button", `Use ${[match.title, match.author, match.category].filter(Boolean).join(" · ")}`);
      choice.type = "button";
      choice.onclick = () => {
        for (const field of ["title", "author", "category"]) {
          if (match[field]) $(`filing-${field}`).value = match[field];
        }
        $("filing-hints").dispatchEvent(new Event("input"));
        $("match-status").textContent = "Suggestion copied. Review the fields before saving.";
        $("filing-title").focus();
      };
      const row = element("li");
      row.append(choice);
      $("ebook-matches").append(row);
    }
    $("ebook-matches").hidden = !results.length;
  } catch (error) {
    if (!signal.aborted) $("match-status").textContent = `${error.message} Retry the search or enter the details yourself.`;
  } finally {
    if (!signal.aborted) $("search-matches").disabled = false;
  }
};
$("filing-hints").oninput = () => {
  if (!queue || moving) return;
  clearMatches();
  if (queue.edit) $("intake-status").textContent = "";
  else invalidatePreview("Details changed. Update the preview before accepting.");
};
$("filing-hints").onsubmit = event => { event.preventDefault(); if (queue?.edit) commitReview(); else previewIntake(); };
$("skip-intake").onclick = event => { if (queue && !moving && event.detail <= 1) { queue.index++; reviewNext(); } };
$("cancel-intake").onclick = () => { if (!moving) closeQueue("Review cancelled."); };
$("intake-dialog").oncancel = event => { event.preventDefault(); if (!moving) closeQueue("Review cancelled."); };
$("accept-intake").onclick = event => { if (event.detail <= 1 && queue?.approval) commitReview(); };
async function commitReview() {
  if (role !== "admin" || !queue || moving) return;
  const state = queue, book = state.books[state.index], edit = state.edit;
  const payload = edit ? reviewedFields() : state.approval;
  if (!payload?.title) { $("intake-status").textContent = "Enter a title before saving."; $("filing-title").focus(); return; }
  state.approval = null;
  $("accept-intake").disabled = true;
  clearMatches();
  const controls = [...$("filing-hints").elements, $("skip-intake"), $("cancel-intake")];
  for (const control of controls) control.disabled = true;
  $("intake-status").textContent = edit ? "Saving metadata…" : "Moving ebook. Keep this page open…";
  try {
    moving = edit ? sendJson(`${endpoint(book.id)}/metadata`, "PUT", payload) : sendJson(`${endpoint(book.id)}/intake/process`, "POST", payload);
    const result = await moving;
    if (!result?.id) throw new Error("The server did not confirm the change.");
    if (edit) {
      if (selected.has(book.id)) selected.set(book.id, result);
      if (queue === state) {
        closeQueue();
        route(false, book.id);
        $("queue-result").textContent = `Metadata saved for ${result.title}.`;
        $("queue-result").hidden = false;
      }
      return;
    }
    selected.delete(book.id);
    catalog = catalog.filter(entry => entry.id !== book.id);
    if (queue !== state) return;
    state.index++;
    state.moved++;
  } catch (error) {
    if (queue === state) {
      if (edit) $("intake-status").textContent = `${error.message} Your edits have not been saved.`;
      else invalidatePreview(`${error.message} Check the details and update the preview, or skip this ebook.`);
    }
    return;
  } finally {
    moving = null;
    for (const control of controls) control.disabled = false;
  }
  reviewNext();
}
async function openPdf(r, signal) {
  const pdfjs = await import(`${pdfAssets}pdf.min.mjs`);
  signal.throwIfAborted();
  pdfjs.GlobalWorkerOptions.workerSrc = `${pdfAssets}pdf.worker.min.mjs`;
  r.task = pdfjs.getDocument({
    url: `${endpoint(r.book.id)}/pdf`, cMapUrl: `${pdfAssets}cmaps/`, standardFontDataUrl: `${pdfAssets}standard_fonts/`,
    wasmUrl: `${pdfAssets}wasm/`, useWasm: false, enableXfa: false
  });
  r.pdf = await r.task.promise;
  r.count = r.pdf.numPages;
}
async function pdfPage(r, page, signal) {
  const source = await r.pdf.getPage(page + 1);
  signal.throwIfAborted();
  const zoom = Number($("zoom").value);
  const natural = source.getViewport({ scale: 1 });
  const cssWidth = Math.max(1, area.clientWidth * zoom);
  const cssHeight = natural.height * cssWidth / natural.width;
  // Limit raster memory, not the displayed size, on high-DPI screens and tall foldouts.
  const density = Math.min(devicePixelRatio || 1, 8192 / Math.max(cssWidth, cssHeight), Math.sqrt(12_000_000 / (cssWidth * cssHeight)));
  const viewport = source.getViewport({ scale: cssWidth / natural.width * density });
  const canvas = element("canvas");
  canvas.width = Math.max(1, Math.ceil(viewport.width));
  canvas.height = Math.max(1, Math.ceil(viewport.height));
  canvas.style.width = `${100 * zoom}%`;
  canvas.setAttribute("aria-hidden", "true");
  const rendering = source.render({ canvas, viewport });
  const cancel = () => rendering.cancel();
  signal.addEventListener("abort", cancel, { once: true });
  try { await rendering.promise; } finally { signal.removeEventListener("abort", cancel); }
  signal.throwIfAborted();
  const text = await source.getTextContent();
  source.cleanup();
  signal.throwIfAborted();
  const readable = text.items.map(item => item.str).join(" ").trim();
  return [canvas, element("p", readable || "This PDF page has no embedded text.", "sr-only")];
}
async function chapter(r, page, signal) {
  const data = await json(`${endpoint(r.book.id)}/chapter/${page}`, signal);
  const article = element("article");
  article.append(element("h2", data.title || `Chapter ${page + 1}`));
  for (const text of data.paragraphs) article.append(element("p", text));
  if (!data.paragraphs.length) article.append(element("p", "This chapter contains no readable text."));
  return { article, count: data.count };
}
async function display(r, requested, offset, signal) {
  let page = clamp(requested, 0, (r.count || Number.MAX_SAFE_INTEGER) - 1);
  const pdf = r.book.format === "pdf";
  let nodes;
  if (pdf) nodes = await pdfPage(r, page, signal);
  else {
    let result;
    try { result = await chapter(r, page, signal); }
    catch (error) {
      // The book may have been replaced with a shorter edition since the last visit.
      if (!page || r.count || ![400, 404, 416].includes(error.status)) throw error;
      result = await chapter(r, 0, signal);
      page = Math.min(page, result.count - 1);
      if (page > 0) result = await chapter(r, page, signal);
      offset = 0;
    }
    r.count = result.count;
    nodes = [result.article];
  }
  signal.throwIfAborted();
  $("reader-tools").hidden = false;
  $("page-number").max = String(r.count);
  $("page-number").value = String(page + 1);
  $("page-total").textContent = `of ${r.count}`;
  $("previous").disabled = page === 0;
  $("next").disabled = page + 1 >= r.count;
  $("reading-status").textContent = `${pdf ? "Page" : "Chapter"} ${page + 1} of ${r.count}`;
  area.replaceChildren(...nodes);
  area.scrollLeft = 0;
  restoreOffset(offset);
  r.page = page;
  r.url = location.href;
  r.shown = true;
  save();
}
async function route(restoreHistory = false, editedId = null) {
  const params = new URLSearchParams(location.search);
  const id = params.get("book");
  const query = params.get("q") || "";
  closeQueue();
  const unsorted = params.get("location") === "unsorted";
  if (unsorted !== incoming) { selected.clear(); catalog = []; }
  incoming = unsorted;
  const shelfTitle = incoming ? "Unsorted ebooks" : "Ebooks";
  const catalogUrl = incoming ? "/api/ebooks?location=unsorted" : "/api/ebooks";
  $("ebook-location").value = incoming ? "unsorted" : "library";
  $("ebook-category").disabled = true;
  $("ebook-sort").value = ["author", "category"].includes(params.get("sort")) ? params.get("sort") : "title";
  $("shelf-title").textContent = shelfTitle;
  $("clear-search").href = urlWith({ q: null, shelf: null, book: null, page: null });
  $("back-to-ebooks").textContent = incoming ? "Back to unsorted ebooks" : "Back to ebooks";
  $("ebook-selection").hidden = $("queue-result").hidden = true;
  save();
  routeController?.abort();
  routeController = new AbortController();
  const { signal } = routeController;
  const previousId = reader?.book.id;
  if (reader && (previousId !== id || (reader.task && !reader.pdf))) disposeReader();
  if (reader) reader.shown = false;
  $("load-error").hidden = true;
  $("shelf").hidden = !!id;
  $("ebook-reader").hidden = !id;
  $("query").value = query;
  $("back-to-ebooks").href = urlWith({ book: null, page: null });
  $("reader-tools").hidden = !reader?.count;
  $("reading-status").textContent = "Loading book…";
  area.replaceChildren();
  $("catalog-pages").hidden = true;
  $("catalog-status").textContent = "Loading ebooks…";
  $("book-list").replaceChildren();
  try {
    if (!account) await checkSession(signal);
    if (moving) await moving.catch(() => {});
    signal.throwIfAborted();
    if (!id) {
      document.title = `Panel Haven: ${shelfTitle}`;
      const url = new URL(catalogUrl, location.origin);
      if (query) url.searchParams.set("q", query);
      const books = await json(url, signal);
      signal.throwIfAborted();
      catalog = books;
      showShelf(books, query, params);
      if (previousId) ($("book-list").querySelector(`[data-book="${CSS.escape(previousId)}"]`) || $("shelf-title")).focus();
      if (editedId) ($("book-list").querySelector(`[data-edit="${CSS.escape(editedId)}"]`) || $("shelf-title")).focus();
      return;
    }
    const newBook = !reader;
    if (newBook) {
      $("book-title").textContent = "Ebook reader";
      let book = catalog.find(entry => entry.id === id);
      if (!book) book = (await json(catalogUrl, signal)).find(entry => entry.id === id);
      signal.throwIfAborted();
      if (!book) throw new Error("This ebook is no longer in the library.");
      reader = { book, shown: false };
    }
    const r = reader;
    const pdf = r.book.format === "pdf";
    $("book-title").textContent = r.book.title;
    document.title = `${r.book.title} — Panel Haven`;
    $("unit").textContent = pdf ? "Page" : "Chapter";
    $("zoom-control").hidden = !pdf;
    $("font-control").hidden = pdf;
    if (!r.last) {
      await writing;
      const stored = unsaved.get(id) || await json(`${endpoint(id)}/position`, signal);
      signal.throwIfAborted();
      r.last = { page: stored?.page || 0, offset: stored?.offset || 0 };
    }
    if (pdf && !r.pdf) await openPdf(r, signal);
    signal.throwIfAborted();
    const explicit = Number(params.get("page"));
    const remembered = restoreHistory ? history.state : null;
    const page = Number.isSafeInteger(explicit) && explicit > 0 ? explicit - 1 : remembered?.page ?? r.last.page;
    const offset = remembered?.page === page ? remembered.offset : r.last.page === page ? r.last.offset : 0;
    await display(r, page, clamp(Number(offset) || 0, 0, 1), signal);
    if (newBook) $("book-title").focus({ preventScroll: true });
  } catch (error) {
    if (signal.aborted || signedOut) return;
    if (error.status === 401 || (reader?.book.format === "pdf" && error.status === 403)) { signIn(); return; }
    if (reader?.task && !reader.pdf) disposeReader();
    $("reading-status").textContent = "";
    $("catalog-status").textContent = "";
    $("load-message").textContent = error.name === "PasswordException" ? "This PDF is password-protected. Add an unlocked copy to the library." : `${id ? "Could not open this ebook." : "Could not load ebooks."} ${error.message}`;
    $("load-error").hidden = false;
  }
}
function turn(page) {
  if (reader?.shown && Number.isSafeInteger(page) && page >= 0 && page < reader.count && page !== reader.page)
    navigate(urlWith({ page: page + 1 }), { page, offset: 0 });
}
$("previous").onclick = () => turn(reader.page - 1);
$("next").onclick = () => turn(reader.page + 1);
$("reader-page").onsubmit = event => { event.preventDefault(); turn($("page-number").valueAsNumber - 1); };
$("ebook-location").onchange = event => navigate(urlWith({ location: event.target.value === "unsorted" ? "unsorted" : null, category: null, shelf: null, book: null, page: null }));
$("ebook-category").onchange = event => navigate(urlWith({ category: event.target.value ? event.target.value.slice(1) : null, shelf: null }));
$("ebook-sort").onchange = event => navigate(urlWith({ sort: event.target.value === "title" ? null : event.target.value, shelf: null }));
$("search-books").onsubmit = event => { event.preventDefault(); navigate(urlWith({ q: $("query").value.trim() || null, shelf: null, book: null, page: null })); };
$("retry").onclick = () => route();
$("retry-save").onclick = writePositions;
$("zoom").onchange = () => { if (reader?.shown) { history.replaceState(position(), ""); route(true); } };
try { const font = localStorage.getItem("ebook-text-size"); if ([...$("font-size").options].some(option => option.value === font)) $("font-size").value = font; } catch { /* Storage is optional. */ }
area.dataset.font = $("font-size").value;
$("font-size").onchange = () => {
  const offset = reader?.shown ? position().offset : 0;
  area.dataset.font = $("font-size").value;
  restoreOffset(offset);
  try { localStorage.setItem("ebook-text-size", area.dataset.font); } catch { /* Storage is optional. */ }
};
area.addEventListener("scroll", () => { if (reader?.shown) { clearTimeout(saveTimer); saveTimer = setTimeout(save, 350); } }, { passive: true });
document.addEventListener("click", event => {
  const link = event.target.closest("a[data-route]");
  if (!link || event.defaultPrevented || event.button || event.ctrlKey || event.metaKey || event.altKey || event.shiftKey) return;
  event.preventDefault();
  navigate(link.href);
  if (!new URL(link.href).searchParams.has("book")) $("shelf-title").focus();
});
window.addEventListener("popstate", () => route(true));
window.addEventListener("pagehide", save);
window.addEventListener("pageshow", event => { if (event.persisted) location.reload(); });
document.addEventListener("visibilitychange", () => {
  if (document.hidden) save();
  else if (account && !signedOut) checkSession().catch(() => {}); // Network failures are reported on the next user action.
});
route();
