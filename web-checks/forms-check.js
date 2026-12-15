// Run in the browser console on an idle library page, signed in as an administrator.
// Requires at least one book and one other account. Metadata submissions are intercepted; no saved data changes.
(async () => {
  const $ = id => document.getElementById(id);
  const assert = (condition, message) => { if (!condition) throw new Error(message); };
  const waitFor = async condition => {
    const deadline = Date.now() + 10000;
    while (!condition()) {
      if (Date.now() > deadline) throw new Error("Forms check timed out.");
      await new Promise(resolve => setTimeout(resolve, 25));
    }
  };
  const change = control => control.dispatchEvent(new Event("change", { bubbles: true }));
  const originalConfirm = window.confirm;
  const originalFetch = window.fetch;
  assert(!$('library-view').hidden && !document.querySelector('dialog[open]'), "Start on the idle library page.");
  try {
    $("group-by").value = "none";
    $("stack-by").value = "none";
    change($("stack-by"));
    await waitFor(() => $("books").getAttribute("aria-busy") !== "true" && $("books").querySelector(".book-card:not(.group-card)"));
    $("clear-selection").click();
    $("books").querySelector(".book-selection input").click();
    if ($("books").querySelector(".book-selection input:not(:checked)")) $("select-page").click();
    assert(!$("bulk-metadata").disabled, "At least one available book is required.");
    $("bulk-metadata").click();
    await waitFor(() => !$("metadata-view").hidden && !$("metadata-controls").disabled);
    assert($("save-metadata").disabled, "An empty metadata draft must not offer Save or Preview.");
    assert(location.hash.startsWith("#metadata/") && $("library-view").hidden && !document.querySelector("dialog[open]"),
      "Metadata editing did not open as a separate page.");
    const schema = await fetch("/api/metadata-fields").then(response => response.json());
    const rows = [...$("metadata-fields").querySelectorAll(".metadata-change")];
    assert(rows.length === schema.length && schema.every(field => rows.some(row => row.dataset.field === field.name)), "Grouping lost a metadata field.");
    assert(rows.every(row => row.tagName === "FIELDSET" && row.querySelector("legend")), "Metadata fields lack contextual groups.");
    const title = rows.find(row => row.dataset.field === "Title");
    const month = rows.find(row => row.dataset.field === "Month");
    assert(title.checkVisibility() && !month.checkVisibility() && $("add-custom-value").checkVisibility()
      && !title.querySelector(".change-action").checkVisibility(), "Initial field disclosure or action visibility is incorrect.");
    const search = value => {
      $("metadata-field-search").value = value;
      $("metadata-field-search").dispatchEvent(new Event("input", { bubbles: true }));
    };
    search("Month");
    assert(month.checkVisibility(), "Searching did not reveal a collapsed field.");
    month.querySelector(".apply-change").click();
    const monthValue = month.querySelector(".metadata-value");
    monthValue.value = "13";
    change(monthValue);
    search("Title");
    assert(!month.checkVisibility() && !$("metadata-form").reportValidity()
      && monthValue.checkVisibility() && monthValue.value === "13" && document.activeElement === monthValue,
      "Validation failed to reveal and focus the filtered invalid draft.");
    month.querySelector(".apply-change").click();
    const selected = title.querySelector(".apply-change");
    selected.checked = true;
    change(selected);
    assert(title.querySelector(".change-action").checkVisibility(), "Checking a field did not reveal its action.");
    $("metadata-changed-only").checked = true;
    change($("metadata-changed-only"));
    assert(!title.hidden && rows.filter(row => !row.hidden).length === 1, "Checked-only filter lost the selected field.");
    assert($("metadata-change-summary").textContent.includes("Title"), "Checked-field summary lacks field context.");
    search("no matching field");
    assert(rows.every(row => row.hidden) && selected.checked && rows.length === $("metadata-fields").querySelectorAll(".metadata-change").length, "Searching changed the metadata draft.");
    $("add-custom-value").click();
    const custom = $("custom-values").lastElementChild;
    const unnamed = custom.querySelector("legend").textContent;
    $("add-custom-value").click();
    const otherCustom = $("custom-values").lastElementChild;
    const otherUnnamed = otherCustom.querySelector("legend").textContent;
    assert(unnamed !== otherUnnamed, "Unnamed custom rows need distinguishable legends.");
    const key = custom.querySelector(".custom-name");
    key.value = "Audit custom key";
    key.dispatchEvent(new Event("input", { bubbles: true }));
    assert(custom.querySelector("legend").textContent === key.value, "Custom legend did not track its entered key.");
    for (const control of custom.querySelectorAll("input, textarea, select"))
      assert(control.labels.length === 1 && control.labels[0].textContent.includes(key.value), "Custom native label lost its current key.");
    custom.querySelector(".metadata-value").value = "Retain this draft";
    key.value = "";
    change(key);
    assert(custom.querySelector("legend").textContent === unnamed && custom.querySelector(".metadata-value").value === "Retain this draft", "Clearing the key lost its stable fallback or draft value.");
    otherCustom.querySelector("button").focus();
    otherCustom.querySelector("button").click();
    assert(document.activeElement === $("add-custom-value"), "Discarding a custom row lost focus.");
    $("add-custom-value").click();
    assert($("custom-values").lastElementChild.querySelector("legend").textContent !== unnamed, "Adding after discard reused another unnamed row's label.");
    search(unnamed);
    custom.querySelector("button").focus();
    custom.querySelector("button").click();
    assert(document.activeElement === $("add-custom-value") && document.activeElement.checkVisibility(), "Discarding a filtered row lost visible focus.");
    window.confirm = () => false;
    const metadataHash = location.hash;
    $("metadata-back").click();
    await waitFor(() => location.hash === metadataHash);
    assert(!$("metadata-view").hidden && selected.checked, "Metadata navigation discarded the draft without approval.");
    const back = new Promise(resolve => window.addEventListener("popstate", resolve, { once: true }));
    history.back();
    await back;
    await waitFor(() => location.hash === metadataHash);
    assert(selected.checked, "Browser Back discarded an unapproved metadata draft.");
    window.confirm = () => true;
    $("metadata-back").click();
    await waitFor(() => !$("library-view").hidden && $("books").getAttribute("aria-busy") !== "true");
    const reopen = new Promise(resolve => window.addEventListener("popstate", resolve, { once: true }));
    history.back();
    await reopen;
    await waitFor(() => !$("metadata-view").hidden && !$("metadata-controls").disabled);
    assert(!$("metadata-controls").querySelector(".apply-change:checked"),
      "Browser history resurrected a discarded metadata draft.");
    const draftTitle = $("metadata-fields").querySelector('[data-field="Title"]');
    draftTitle.querySelector(".apply-change").checked = true;
    change(draftTitle.querySelector(".apply-change"));
    assert(!$("save-metadata").disabled, "A checked field must enable Save or Preview.");
    const titleValue = draftTitle.querySelector(".metadata-value");
    titleValue.value = "Check-only retained title";
    change(titleValue);
    let outcome = "rejected", writes = 0, previews = 0;
    window.fetch = async (input, options = {}) => {
      const path = new URL(input instanceof Request ? input.url : input, location.href).pathname;
      if (options.method && options.method !== "GET") {
        if (path === "/api/books/metadata/preview") {
          previews++;
          if (outcome === "preview-failed") throw new TypeError("Check-only preview failure");
          const payload = JSON.parse(options.body);
          return new Response(JSON.stringify({ revision: "check-only", books: payload.bookIds.map(id => ({
            id, title: "Check-only comicbook", changes: [{ field: "Title", before: "Before", after: titleValue.value }]
          })) }), { headers: { "Content-Type": "application/json" } });
        }
        if (/^\/api\/books\/(?:metadata|[^/]+\/metadata)$/.test(path)) {
          writes++;
          if (outcome === "network") throw new TypeError("Check-only response lost");
          if (outcome === "saved") return new Response(null, { status: 204 });
          return new Response(JSON.stringify({ error: "Check-only metadata error" }), {
            status: outcome === "server" ? 503 : 400, headers: { "Content-Type": "application/json" }
          });
        }
        throw new Error("Check-only blocked write");
      }
      return originalFetch(input, options);
    };
    const bulk = !$("apply-metadata").hidden;
    if (bulk) {
      outcome = "preview-failed";
      $("metadata-form").requestSubmit($("save-metadata"));
      await waitFor(() => previews === 1 && !$("metadata-controls").disabled);
      assert(writes === 0 && document.activeElement === $("metadata-status")
        && $("metadata-status").textContent.includes("Metadata not saved") && !$("metadata-status").textContent.includes("outcome unknown")
        && titleValue.value === "Check-only retained title", "A failed preview must not imply an uncertain write or discard its draft.");
    }
    for (const result of ["rejected", "network", "server", "saved"]) {
      outcome = result;
      if (bulk && $("apply-metadata").disabled) {
        const count = previews;
        $("save-metadata").focus();
        $("metadata-form").requestSubmit($("save-metadata"));
        await waitFor(() => previews > count && !$("metadata-controls").disabled);
        assert(document.activeElement === $("metadata-preview"), "Completed metadata preview must receive focus after controls unlock.");
      }
      const count = writes;
      const submit = $(bulk ? "apply-metadata" : "save-metadata");
      submit.focus();
      $("metadata-form").requestSubmit(submit);
      await waitFor(() => writes > count && !$("metadata-controls").disabled);
      const status = $("metadata-status");
      if (result === "saved") {
        assert(status.textContent.includes("Metadata saved") && !draftTitle.querySelector(".apply-change").checked,
          "Successful metadata save did not clear the applied draft.");
        assert($("save-metadata").disabled && document.activeElement === status, "Completion must disable the empty draft and focus the save result.");
      } else {
        assert(document.activeElement === status && titleValue.value === "Check-only retained title" && draftTitle.querySelector(".apply-change").checked,
          "Metadata failure must focus its summary and preserve the draft.");
        assert(status.textContent.includes(result === "rejected" ? "save rejected" : "outcome unknown"),
          "Metadata response loss/server failure was confused with definite rejection.");
        if (result !== "rejected") assert(status.textContent.includes("inspect the saved values") && (!bulk || $("apply-metadata").disabled),
          "Uncertain metadata saves must direct saved-state review and invalidate bulk approval.");
      }
      assert(writes === count + 1, "Metadata save was retried automatically.");
    }
    window.fetch = originalFetch;
    const forward = new Promise(resolve => window.addEventListener("popstate", resolve, { once: true }));
    history.forward();
    await forward;
    await waitFor(() => !$("library-view").hidden && $("books").getAttribute("aria-busy") !== "true");
    $("clear-selection").click();
    const browse = $("browse-menu");
    browse.open = true;
    browse.querySelector(".reading-list-management").open = true;
    $("manage-list-folders").focus();
    $("manage-list-folders").click();
    document.querySelector('[data-close="folder-dialog"]').click();
    const mobileBrowse = browse.querySelector("summary").checkVisibility();
    assert(document.activeElement === (mobileBrowse ? browse.querySelector("summary") : $("manage-list-folders")), "Folder dialog lost Browse focus.");
    browse.open = true;
    $("create-list").focus();
    $("create-list").click();
    assert($("list-kind").value === "manual" && !$("list-controls").disabled && !$("save-list").disabled, "Manual list depends on smart-rule loading.");
    $("list-kind").value = "smart";
    change($("list-kind"));
    await waitFor(() => !$("smart-list-controls").disabled);
    const removeRule = $("list-rules").querySelector(".list-rule > button");
    removeRule.focus();
    removeRule.click();
    assert(document.activeElement === $("add-list-rule"), "Removing the last root rule lost focus.");
    $("add-list-group").click();
    const group = $("list-rules").lastElementChild;
    const groupRule = group.querySelector(".list-rule > button");
    groupRule.focus();
    groupRule.click();
    assert(document.activeElement === group.querySelector(":scope > [data-add-rule]"), "Removing a nested rule lost its parent add control.");
    group.querySelector(":scope > [data-add-group]").click();
    const nestedGroup = group.querySelector(".rule-group");
    nestedGroup.querySelector(":scope > button:last-child").focus();
    nestedGroup.querySelector(":scope > button:last-child").click();
    assert(document.activeElement === group.querySelector(":scope > [data-add-group]"), "Removing a nested group lost its parent add control.");
    group.querySelector(":scope > button:last-child").focus();
    group.querySelector(":scope > button:last-child").click();
    assert(document.activeElement === $("add-list-group"), "Removing the last root group lost focus.");
    $("add-list-group").click();
    const emptyGroup = $("list-rules").lastElementChild;
    emptyGroup.querySelector(".list-rule > button").click();
    for (let index = 0; index < 20; index++) $("add-list-rule").click();
    assert($("add-list-group").disabled, "Rule-limit fixture did not disable Add group.");
    emptyGroup.querySelector(":scope > button:last-child").focus();
    emptyGroup.querySelector(":scope > button:last-child").click();
    assert(document.activeElement === $("list-match") && !document.activeElement.disabled, "Removing an empty group at the rule limit focused a disabled control.");
    document.querySelector('[data-close="list-dialog"]').click();
    assert(document.activeElement === (mobileBrowse ? browse.querySelector("summary") : $("create-list")), "List dialog lost Browse focus.");
    $("manage-users").click();
    await waitFor(() => !$("user-controls").disabled);
    for (const row of $("user-list").children) {
      const heading = row.querySelector("h3");
      const username = heading.textContent.replace(/ \(you\)$/, "");
      assert($(row.getAttribute("aria-labelledby")) === heading, "Account section lacks its visible heading association.");
      for (const action of row.querySelectorAll("button, summary"))
        assert(action.getAttribute("aria-label")?.includes(username), "Account action lacks username context.");
      for (const control of row.querySelectorAll("input, select"))
        assert(control.labels.length === 1 && control.labels[0].textContent.includes(username), "Account field lacks contextual native labeling.");
    }
    let prompts = 0;
    window.confirm = () => { prompts++; return false; };
    const accountsClosed = new Promise(resolve => $("user-dialog").addEventListener("close", resolve, { once: true }));
    document.querySelector('[data-close="user-dialog"]').click();
    assert(!$("user-dialog").open && prompts === 0, "Untouched account roles were treated as a draft.");
    await accountsClosed;
    $("manage-users").click();
    await waitFor(() => !$("user-controls").disabled);
    const reset = $("user-list").querySelector("details");
    assert(reset, "Another account is required for the reset-draft check.");
    reset.open = true;
    const password = reset.querySelector('input[name="password"]');
    password.value = "unsaved-check-password";
    password.dispatchEvent(new Event("input", { bubbles: true }));
    reset.open = false;
    await new Promise(resolve => setTimeout(resolve, 25));
    assert(password.value === "unsaved-check-password", "Collapsing reset discarded its draft.");
    document.querySelector('[data-close="user-dialog"]').click();
    assert($("user-dialog").open && prompts === 1, "Account close discarded a genuine draft.");
    window.confirm = () => true;
    document.querySelector('[data-close="user-dialog"]').click();
    console.log("PASS: metadata grouping, preview/save focus, rejection and unknown-outcome recovery, live custom labels, contextual accounts, draft-safe filtering, manual-list readiness and draft guards.");
  } finally { window.confirm = originalConfirm; window.fetch = originalFetch; }
})();
