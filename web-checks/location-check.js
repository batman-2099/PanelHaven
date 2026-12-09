// Run in the browser console on an idle library page with a readable Unsorted comicbook.
// Uses real catalog responses; never moves files or saves server settings. Reading may save progress.
(async () => {
  const $ = id => document.getElementById(id);
  const assert = (condition, message) => { if (!condition) throw new Error(message); };
  const waitFor = async condition => {
    const deadline = Date.now() + 15000;
    while (!condition()) {
      if (Date.now() > deadline) throw new Error("Area navigation timed out.");
      await new Promise(resolve => setTimeout(resolve, 25));
    }
  };
  const change = id => $(id).dispatchEvent(new Event("change", { bubbles: true }));
  const idle = () => !$('library-view').hidden && $("books").getAttribute("aria-busy") !== "true";
  const choose = area => {
    $("browse-menu").open = true;
    const button = $("browse-nav").querySelector(`[data-area="${area}"]`);
    assert(button.checkVisibility(), `${area} must be reachable from the browse menu.`);
    button.click();
  };
  const arrived = area => idle() && $("browse-nav").querySelector(`[data-area="${area}"][aria-current="page"]`) && /^Page \d+ of \d+$/.test($("library-page").textContent);
  assert(idle() && !document.querySelector("dialog[open]"), "Start on the idle library page.");
  const originalFetch = window.fetch;
  const requests = [];
  let holdLibrary = false, blocked = false, release;
  window.fetch = async (...args) => {
    const url = new URL(args[0] instanceof Request ? args[0].url : args[0], location.href);
    const catalog = ["/api/books", "/api/book-groups", "/api/book-filters"].includes(url.pathname);
    if (catalog) requests.push(url);
    const hold = holdLibrary && url.pathname === "/api/book-groups" && url.searchParams.get("location") === "library";
    if (hold) holdLibrary = false;
    const response = await originalFetch(...args);
    if (hold) { blocked = true; await new Promise(resolve => { release = resolve; }); }
    return response;
  };
  try {
    choose("archived");
    await waitFor(() => arrived("archived"));
    assert($("library-title").textContent === "Archived comicbooks", "Archived navigation did not select its area.");
    holdLibrary = true;
    choose("library");
    await waitFor(() => blocked);
    choose("archived");
    await waitFor(() => arrived("archived"));
    const archivedResults = $("books").textContent;
    release();
    await new Promise(resolve => setTimeout(resolve, 100));
    assert($("books").textContent === archivedResults && $("library-title").textContent === "Archived comicbooks", "A stale Library response replaced Archived results.");
    choose("unsorted");
    await waitFor(() => arrived("unsorted"));
    assert(location.hash === "#unsorted" && $("library-title").textContent === "Unsorted intake" && $("catalog-home").hash === "#unsorted", "Intake navigation or Home lost its area.");
    const checkbox = $("books").querySelector("[data-book-id]");
    assert(checkbox, "A readable Unsorted comicbook is required.");
    checkbox.click();
    assert(!document.querySelector(".selection-toolbar").hidden, "Intake selection is unavailable.");
    choose("library");
    await waitFor(() => arrived("library"));
    assert(document.querySelector(".selection-toolbar").hidden && $("group-navigation").hidden && $("library-page").textContent.startsWith("Page 1 "), "Changing areas retained selection, a group, or pagination.");
    choose("unsorted");
    await waitFor(() => arrived("unsorted"));
    $("books").querySelector(".cover-button").click();
    await waitFor(() => !$('reader-view').hidden && $("page-stage").querySelector(".reader-page"));
    assert(location.hash.endsWith("?location=unsorted"), "Reader link lost the return area.");
    $("close-reader").click();
    await waitFor(() => idle() && location.hash === "#unsorted");
    history.back();
    await waitFor(() => !$('reader-view').hidden && $("page-stage").querySelector(".reader-page"));
    $("catalog-home").click();
    await waitFor(() => idle() && location.hash === "#unsorted");
    $("catalog-arrangement").open = true;
    $("stack-by").value = "series";
    change("stack-by");
    await waitFor(idle);
    assert(requests.some(url => url.pathname === "/api/book-groups" && url.searchParams.get("location") === "unsorted"), "Grouped intake request lost its area.");
    for (const area of ["library", "archived", "unsorted"]) {
      assert(requests.some(url => ["/api/books", "/api/book-groups"].includes(url.pathname) && url.searchParams.get("location") === area), `Missing ${area} catalog request.`);
      assert(requests.some(url => url.pathname === "/api/book-filters" && url.searchParams.get("location") === area), `Missing ${area} publisher request.`);
    }
    console.log("PASS: Library/Archived/Unsorted requests, stale response isolation, selection reset, grouping, reader return, Home and browser Back.");
  } finally {
    release?.();
    window.fetch = originalFetch;
  }
})();
