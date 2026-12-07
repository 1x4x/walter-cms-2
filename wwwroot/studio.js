"use strict";

const $ = selector => document.querySelector(selector);
const nav = [...document.querySelectorAll("[data-section]")];
const sections = {
  pages: ["Pages", "page", "Write, preview, and publish your content."],
  templates: ["Templates", "template", "Choose a layout and color palette for your pages."],
  colors: ["Colors", "palette", "Manage the colors used by your templates."],
  users: ["Users", "user", "Manage access to Walter Studio."]
};
const zero = "00000000-0000-0000-0000-000000000000";
let session, data, selected, noticeTimer, linkRange;
let section = "pages";
let dirty = false;

async function api(path, method = "GET", value) {
  const headers = { "X-Walter-Request": "1" };
  if (value) headers["Content-Type"] = "application/json";
  const response = await fetch("/api/" + path, { method, headers, body: value && JSON.stringify(value) });
  if (!response.ok) {
    const body = await response.json().catch(() => ({}));
    throw new Error(body.error || (response.status === 429 ? "Too many attempts. Try again in a minute." :
      response.status === 401 ? "Your session ended. Reload to sign in again." : "The request could not be completed."));
  }
  return response.status === 204 ? undefined : response.json();
}

function show(message) {
  const notice = $("#notice");
  clearTimeout(noticeTimer);
  notice.textContent = message;
  notice.hidden = false;
  noticeTimer = setTimeout(() => { notice.hidden = true; }, 6500);
}

function run(action) {
  return (...args) => Promise.resolve().then(() => action(...args)).catch(error => show(error.message));
}

function canLeave() {
  return !dirty || window.confirm("Discard your unsaved changes?");
}

function text(value) {
  const element = document.createElement("span");
  element.textContent = value ?? "";
  return element.innerHTML.replaceAll('"', "&quot;").replaceAll("'", "&#39;");
}

function option(value, label, active) {
  return `<option value="${text(value)}"${value === active ? " selected" : ""}>${text(label)}</option>`;
}

function field(name, label, value, type = "text", attributes = "") {
  return `<label>${label}<input name="${name}" type="${type}" value="${text(value)}" ${attributes}></label>`;
}

function select(name, label, options) {
  return `<label>${label}<select name="${name}" required><option value="">Choose…</option>${options.join("")}</select></label>`;
}

async function boot() {
  session = await api("session");
  $("#auth").hidden = !!session.name;
  $("#studio").hidden = !session.name;
  if (!session.name) {
    const heading = session.setup ? "Create your administrator" : "Sign in";
    $("#auth-title").textContent = heading;
    $("#auth-submit").textContent = session.setup ? "Create account" : "Sign in";
    $("#key-field").hidden = !session.setup;
    $("#key-field input").required = session.setup;
    $("#auth-form").elements.password.autocomplete = session.setup ? "new-password" : "current-password";
    return;
  }
  $("#account").textContent = session.name;
  $("#role").textContent = session.admin ? "Administrator" : "Editor";
  $("#avatar").textContent = session.name.slice(0, 1).toUpperCase();
  for (const button of nav) button.hidden = !session.admin && button.dataset.section !== "pages";
  if (!session.admin) section = "pages";
  await load();
}

async function load(id) {
  data = await api("content");
  selected = id === null ? null : data[section].find(item => item.id === id) ?? data[section][0];
  render();
}

function render() {
  dirty = false;
  const [title, singular, description] = sections[section];
  $("#section-title").textContent = title;
  $("#section-description").textContent = description;
  $("#breadcrumb").textContent = "Studio / " + title;
  $("#new").textContent = "+ New " + singular;
  $("#list-title").textContent = "All " + (section === "colors" ? "palettes" : title.toLowerCase());
  for (const button of nav) {
    if (button.dataset.section === section) button.setAttribute("aria-current", "page");
    else button.removeAttribute("aria-current");
  }
  const list = $("#list");
  list.replaceChildren();
  for (const item of data[section]) {
    const button = document.createElement("button");
    button.className = "item";
    button.setAttribute("aria-pressed", String(item.id === selected?.id));
    const subtitle = item.slug ? "/p/" + item.slug : item.layout || item.role || "";
    button.innerHTML = `<span class="item-copy">${text(item.title || item.name)}<small>${text(subtitle)}</small></span>` +
      (section === "pages" ? `<span class="badge ${item.published ? "published" : ""}">${item.published ? "Published" : "Draft"}</span>` : "");
    button.onclick = () => { if (canLeave()) { selected = item; render(); } };
    list.append(button);
  }
  if (!list.children.length) list.innerHTML = '<p class="empty">No items yet.</p>';
  renderForm(singular);
}

function renderForm(singular) {
  const detail = $("#detail");
  if (selected === undefined) {
    detail.innerHTML = `<p class="empty">Create a ${singular} to get started.</p>`;
    return;
  }
  const item = selected ?? {};
  const isPage = section === "pages";
  const preview = isPage && item.id ? `<a href="/preview/${encodeURIComponent(item.slug)}" target="_blank" rel="noopener">Preview saved page ↗</a>` : "";
  const live = isPage && item.published ? `<a href="/p/${encodeURIComponent(item.slug)}" target="_blank" rel="noopener">View live page ↗</a>` : "";
  detail.innerHTML = `<div class="detail-header"><h2>${selected ? "Edit" : "New"} ${singular}</h2><div class="actions">${live}${preview}</div></div>
    <form><div class="fields">${fields(item)}</div>${isPage ? editor() : ""}
    <div class="actions"><span>${item.id ? '<button class="danger" type="button" id="delete">Delete</button>' : ""}</span>
    <button class="primary">Save ${singular}</button></div></form>`;
  const form = detail.querySelector("form");
  if (isPage) {
    const surface = $(".editor");
    surface.innerHTML = item.content || "";
    surface.onpaste = event => {
      event.preventDefault();
      document.execCommand("insertText", false, event.clipboardData.getData("text/plain"));
    };
    surface.ondrop = event => event.preventDefault();
    surface.onclick = event => { if (event.target.closest("a")) event.preventDefault(); };
    for (const button of detail.querySelectorAll("[data-command]")) {
      button.onmousedown = event => event.preventDefault();
      button.onclick = () => format(button, surface);
    }
    if (!item.id) form.elements.title.oninput = () => {
      if (form.elements.slug.dataset.edited) return;
      form.elements.slug.value = form.elements.title.value.toLowerCase().normalize("NFKD")
        .replace(/[\u0300-\u036f]/g, "").replace(/[^a-z0-9]+/g, "-").replace(/^-|-$/g, "");
    };
    form.elements.slug.oninput = () => { form.elements.slug.dataset.edited = "yes"; };
  }
  form.oninput = () => { dirty = true; };
  form.onsubmit = event => {
    event.preventDefault();
    submit(form, item, singular).catch(error => show(error.message));
  };
  if (item.id) $("#delete").onclick = run(async () => {
    if (!window.confirm(`Delete this ${singular}?`)) return;
    await api(section + "/" + item.id, "DELETE");
    if (section === "users") await boot();
    else await load();
    show("Deleted.");
  });
}

function fields(item) {
  const required = 'required maxlength="100"';
  switch (section) {
    case "pages":
      return field("title", "Title", item.title, "text", required) +
        field("slug", "URL slug", item.slug, "text", 'required maxlength="120" pattern="[a-z0-9]+(?:-[a-z0-9]+)*"') +
        select("templateId", "Template", data.templates.map(t => option(t.id, t.name, item.templateId ?? data.templates[0]?.id))) +
        `<label class="checkbox"><input type="checkbox" name="published"${item.published ? " checked" : ""}>Published</label>`;
    case "templates":
      return field("name", "Name", item.name, "text", required) +
        select("layout", "Layout", [["article","Article"],["wide","Wide"],["centered","Centered"]]
          .map(([key, label]) => option(key, label, item.layout ?? "article"))) +
        select("colorId", "Color palette", data.colors.map(c => option(c.id, c.name, item.colorId ?? data.colors[0]?.id)));
    case "colors":
      return field("name", "Name", item.name, "text", required) +
        field("background", "Background", item.background ?? "#14151f", "color") +
        field("surface", "Surface", item.surface ?? "#1e2030", "color") +
        field("text", "Text", item.text ?? "#eeedf9", "color") +
        field("accent", "Accent", item.accent ?? "#b8a5ff", "color");
    case "users":
      return field("name", "Username", item.name, "text", required) +
        select("role", "Role", ["Admin","Editor"].map(role => option(role, role, item.role ?? "Editor"))) +
        field("password", item.id ? "New password (optional)" : "Password", "", "password",
          `${item.id ? "" : "required"} minlength="12" maxlength="128" autocomplete="new-password"`);
  }
}

function editor() {
  const commands = [
    ["bold", "Bold", "<strong>B</strong>"], ["italic", "Italic", "<em>I</em>"],
    ["underline", "Underline", "<u>U</u>"], ["formatBlock", "Paragraph", "¶", "p"],
    ["formatBlock", "Heading 2", "H2", "h2"], ["formatBlock", "Heading 3", "H3", "h3"],
    ["insertUnorderedList", "Bullet list", "• List"], ["insertOrderedList", "Numbered list", "1. List"],
    ["formatBlock", "Quote", "❝", "blockquote"], ["createLink", "Add link", "Link"], ["unlink", "Remove link", "Unlink"],
    ["undo", "Undo", "↶"], ["redo", "Redo", "↷"]
  ];
  return `<div><div class="field-label" id="content-label">Content</div><div class="editor-wrap">
    <div class="toolbar" role="group" aria-label="Text formatting">${commands.map(([command, label, icon, value]) =>
      `<button type="button" data-command="${command}" data-value="${value ?? ""}" aria-label="${label}" title="${label}">${icon}</button>`).join("")}</div>
    <div class="editor" role="textbox" aria-labelledby="content-label" aria-multiline="true" contenteditable="true"></div></div></div>`;
}

function format(button, surface) {
  surface.focus();
  const selection = window.getSelection();
  if (!selection.rangeCount || !surface.contains(selection.getRangeAt(0).commonAncestorContainer)) {
    selection.selectAllChildren(surface);
    selection.collapseToEnd();
  }
  const command = button.dataset.command;
  if (command === "createLink") {
    if (selection.isCollapsed) return show("Select the text to link first.");
    linkRange = selection.getRangeAt(0).cloneRange();
    $("#link-form").reset();
    $("#link-dialog").showModal();
    return;
  }
  document.execCommand(command, false, button.dataset.value);
  dirty = true;
}

async function submit(form, item, singular) {
  const save = form.querySelector('button.primary');
  save.disabled = true;
  try {
    const value = Object.fromEntries(new FormData(form));
    value.id = item.id ?? zero;
    if (section === "pages") {
      const serializer = new XMLSerializer();
      value.content = [...$(".editor").childNodes].map(node => serializer.serializeToString(node)).join("");
      value.published = form.elements.published.checked;
    }
    const result = await api(section, "POST", value);
    if (section === "users" && item.name === session.name) await boot();
    else await load(result.id);
    show("Saved " + singular + ".");
  } finally {
    save.disabled = false;
  }
}

$("#link-form").onsubmit = event => {
  event.preventDefault();
  const href = event.currentTarget.elements.href.value.trim();
  if (!/^(https?:\/\/|mailto:|\/(?!\/)|#)/i.test(href) || /[\\\u0000-\u001f]/.test(href)) {
    show("Enter an HTTP, HTTPS, email, or site-relative link.");
    return;
  }
  $("#link-dialog").close();
  $(".editor").focus();
  const selection = window.getSelection();
  selection.removeAllRanges();
  selection.addRange(linkRange);
  document.execCommand("createLink", false, href);
  dirty = true;
};
$("#cancel-link").onclick = () => $("#link-dialog").close();
$("#auth-form").onsubmit = event => {
  event.preventDefault();
  const form = event.currentTarget;
  run(async () => {
    await api(session.setup ? "setup" : "login", "POST", Object.fromEntries(new FormData(form)));
    form.reset();
    await boot();
  })();
};
$("#logout").onclick = run(async () => {
  if (!canLeave()) return;
  await api("logout", "POST");
  dirty = false;
  await boot();
});
$("#new").onclick = () => { if (canLeave()) { selected = null; render(); } };
for (const button of nav) button.onclick = run(async () => {
  if (section === button.dataset.section || !canLeave()) return;
  section = button.dataset.section;
  await load();
});
window.addEventListener("beforeunload", event => { if (dirty) event.preventDefault(); });
run(boot)();
