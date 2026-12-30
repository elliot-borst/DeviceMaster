namespace DeviceMaster.Hub;

/// <summary>
/// The look every web page shares (#267): the colour roles, the font and light, dark or following the system, from
/// the shared design guide (DESIGN.md). Each page puts <see cref="Css"/> first in its style and <see cref="Script"/>
/// first in its one script. The pages keep their own sizes and layout.
/// </summary>
public static class WebTheme
{
    /// <summary>The colour roles as CSS variables, dark first, light when the system asks for it or it's picked.</summary>
    public const string Css = """
:root { color-scheme:dark;
  --bg:#0B0E16; --card:#141A2B; --raised:#171D33; --inset:#0F1322; --line:#232A45; --line2:#5667A1;
  --text:#E6ECFB; --dim:#94A0C2; --faint:#7985AA; --accent:#79B0FF;
  --grad:linear-gradient(90deg,#22D3EE,#A855F7); --ongrad:#0A1228;
  --hover:#24304E; --pressed:#1D263F; --tile:#1F2943;
  --gradh:linear-gradient(90deg,#41D9F0,#B46DF8); --gradp:linear-gradient(90deg,#60DFF3,#C085F9);
  --good:#21CC6B; --warn:#FFB83D; --bad:#FF5C5C; --badtext:#FF5C5C; --frozen:#a78bfa; --scrim:rgba(0,0,0,.6);
  --font:"Segoe UI Variable Text","Segoe UI",system-ui,sans-serif; }
/* touch screens: fields at 16, or iPhones zoom in (#275) */
@media (pointer: coarse) { input, select, textarea { font-size:16px !important; } }
@media (prefers-color-scheme: light) { :root:not([data-theme=dark]) { color-scheme:light;
  --bg:#E9EDF7; --card:#FFFFFF; --raised:#F1F4FC; --inset:#F4F6FC; --line:#D6DDEE; --line2:#7286B9;
  --text:#141A2B; --dim:#4A5573; --faint:#5F6A8A; --accent:#2F5FC4;
  --good:#0F6B38; --warn:#735400; --bad:#B01E2C; --badtext:#B01E2C; --frozen:#7c3aed; --scrim:rgba(20,26,43,.45);
  --hover:#D8E1F5; --pressed:#E5EBF9; --tile:#E1E8F8; } }
:root[data-theme=light] { color-scheme:light;
  --bg:#E9EDF7; --card:#FFFFFF; --raised:#F1F4FC; --inset:#F4F6FC; --line:#D6DDEE; --line2:#7286B9;
  --text:#141A2B; --dim:#4A5573; --faint:#5F6A8A; --accent:#2F5FC4;
  --good:#0F6B38; --warn:#735400; --bad:#B01E2C; --badtext:#B01E2C; --frozen:#7c3aed; --scrim:rgba(20,26,43,.45);
  --hover:#D8E1F5; --pressed:#E5EBF9; --tile:#E1E8F8; }
/* one rounded bar with equal parts for picking one of a few; the picked part has the gradient */
.segbar { display:inline-grid; grid-auto-flow:column; grid-auto-columns:1fr; background:var(--inset); border:1px solid var(--line2); border-radius:10px; overflow:hidden; }
.segbar > button { min-width:0; border:0; border-radius:9px; background:transparent; color:var(--dim); font:inherit; padding:0 14px; cursor:pointer; white-space:nowrap; }
.segbar > button:hover:not(.on):not(:disabled) { color:var(--text); background:var(--hover); }
.segbar > button:active:not(.on):not(:disabled) { background:var(--pressed); }
.segbar > button.on:hover { background:var(--gradh); } .segbar > button.on:active { background:var(--gradp); }
.segbar > button.on { background:var(--grad); color:var(--ongrad); font-weight:600; }
.segbar > button:disabled { opacity:.4; cursor:default; }
.segbar > button:focus-visible { outline:2px solid var(--accent); outline-offset:2px; }
/* Motion (design guide): what appears fades in over 167 ms; a panel or menu also slides into place over 200 ms. */
/* Keyboard focus (design guide): a 2 px ring in the accent, 2 outside, only for the keyboard. */
:focus-visible { outline:2px solid var(--accent); outline-offset:2px; }
@keyframes dm-appear { from { opacity:0; } }
@keyframes dm-slide { from { opacity:0; transform:translateY(-6px); } }
@media (prefers-reduced-motion: reduce) { *, ::before, ::after { animation:none !important; transition:none !important; } }
/* Messages (design guide): a dialog only when the person must decide, a toast when something is done, a banner for
   what stays true until it is solved. Solid red is the destroy button; its text is white. */
:root { --solidred:#C42B1C; --onsolidred:#FFFFFF; --shadow:0 4px 16px rgba(0,0,0,.22); }
.dm-scrim { position:fixed; inset:0; background:rgba(0,0,0,.5); display:flex; align-items:center; justify-content:center; padding:16px; z-index:30; }
.dm-dialog { background:var(--raised); border:1px solid var(--line2); border-radius:15px; padding:24px; width:min(420px,100%); box-sizing:border-box;
  box-shadow:var(--shadow); color:var(--text); font-family:var(--font); text-align:left; animation:dm-appear 167ms cubic-bezier(0,0,0,1); }
.dm-dialog h2 { font-size:20px; font-weight:600; margin:0 0 8px; overflow-wrap:anywhere; }
.dm-dialog p { font-size:14px; line-height:1.45; color:var(--dim); margin:0 0 20px; overflow-wrap:anywhere; }
.dm-dialog input { display:block; width:100%; box-sizing:border-box; min-height:44px; margin:-8px 0 20px; padding:0 12px; border-radius:10px;
  border:1px solid var(--line2); background:var(--inset); color:var(--text); font:inherit; font-size:14px; }
.dm-btns { display:grid; grid-auto-flow:column; grid-auto-columns:1fr; gap:10px; }
.dm-btns button, .dm-banner button, .dm-toast button { min-height:44px; padding:0 14px; border-radius:10px; border:1px solid var(--line2); background:var(--raised);
  color:var(--text); font:inherit; font-size:14px; font-weight:600; cursor:pointer; }
.dm-btns button:hover, .dm-banner button:hover, .dm-toast button:hover { background:var(--hover); }
.dm-btns button:active, .dm-banner button:active, .dm-toast button:active { background:var(--pressed); }
.dm-btns .dm-go { background:var(--grad); color:var(--ongrad); border-color:transparent; }
.dm-btns .dm-go:hover { background:var(--gradh); } .dm-btns .dm-go:active { background:var(--gradp); }
.dm-btns .dm-destroy, .dm-btns .dm-destroy:hover, .dm-btns .dm-destroy:active { background:var(--solidred); color:var(--onsolidred); border-color:var(--solidred); }
.dm-toast { position:fixed; right:22px; bottom:max(22px, env(safe-area-inset-bottom)); max-width:min(420px, calc(100vw - 44px)); box-sizing:border-box;
  display:flex; align-items:center; gap:14px; background:var(--raised); border:1px solid var(--line2); border-radius:12px; padding:10px 10px 10px 16px;
  box-shadow:var(--shadow); color:var(--text); font-family:var(--font); font-size:14px; z-index:29; animation:dm-appear 167ms cubic-bezier(0,0,0,1); }
.dm-toast:not(:has(button)) { padding:12px 16px; }
.dm-toast button { min-height:36px; border:0; background:transparent; color:var(--accent); }
@media (max-width:600px) { .dm-toast { left:12px; right:12px; max-width:none; } }
.dm-banner { display:flex; align-items:center; gap:14px; flex-wrap:wrap; border-radius:12px; padding:8px 8px 8px 16px; font-family:var(--font); font-size:14px;
  font-weight:600; background:color-mix(in srgb, var(--bad) 14%, var(--card)); border:1px solid color-mix(in srgb, var(--bad) 45%, var(--card)); color:var(--badtext); }
.dm-banner span { flex:1; min-width:12em; }
.dm-skel { background:var(--inset); border-radius:15px; }

""";

    /// <summary>
    /// Light, dark or following the system, kept in this browser (localStorage holds only this choice, never a
    /// token, #244). <c>themeBar()</c> draws the picker: Follow · Light · Dark.
    /// </summary>
    public const string Script = """
const THEME_KEY = "dm-theme", THEMES = [["", "Follow"], ["light", "Light"], ["dark", "Dark"]];
function themeChoice(){ try { const t = localStorage.getItem(THEME_KEY); return t === "light" || t === "dark" ? t : ""; } catch { return ""; } }
function applyTheme(){
  const t = themeChoice(), root = document.documentElement;
  if (t) root.dataset.theme = t; else delete root.dataset.theme;
  document.querySelectorAll("meta[name=theme-color]").forEach(m => m.content = (t || (m.media.includes("light") ? "light" : "dark")) === "light" ? "#E9EDF7" : "#0B0E16");
  document.querySelectorAll(".themebar button").forEach(b => b.className = b.dataset.theme === t ? "on" : "");
}
function setTheme(t){ try { if (t) localStorage.setItem(THEME_KEY, t); else localStorage.removeItem(THEME_KEY); } catch {} applyTheme(); }
const themeBar = () => `<div class="segbar themebar" role="group" aria-label="Theme">${THEMES.map(([t, label]) =>
  `<button data-theme="${t}" class="${themeChoice() === t ? "on" : ""}" title="${t ? label : "Follow the device's light or dark setting"}">${label}</button>`).join("")}</div>`;
document.addEventListener("click", e => { const b = e.target.closest && e.target.closest(".themebar button"); if (b) setTheme(b.dataset.theme); });
window.addEventListener("storage", e => { if (e.key === THEME_KEY) applyTheme(); });
applyTheme();
/* ---- messages (design guide), never the browser's alert, confirm or prompt ---- */
const dmLive = (() => { const mk = p => { const d = document.createElement("div"); d.setAttribute("aria-live", p);
  d.style.cssText = "position:absolute;width:1px;height:1px;overflow:hidden;clip-path:inset(50%)"; document.body.appendChild(d); return d; };
  let a, b; return (text, now) => { if (!a) { a = mk("assertive"); b = mk("polite"); } const d = now ? a : b; d.textContent = ""; setTimeout(() => d.textContent = text, 50); }; })();
/* A dialog: title asks the question, text says what will happen, actions are [{label, value, destroy, go}] and say
   what they do; Cancel is always last. input: {type, value, label} asks for one line of text. Resolves to the action's
   value (the typed text for an input) or null for Cancel, Esc or a click outside. */
function dmDialog(o){
  return new Promise(done => {
    const back = document.activeElement, scrim = document.createElement("div"), box = document.createElement("div");
    scrim.className = "dm-scrim"; box.className = "dm-dialog"; box.setAttribute("role", "dialog"); box.setAttribute("aria-modal", "true");
    const h = document.createElement("h2"); h.id = "dm-dlg-t"; h.textContent = o.title; box.setAttribute("aria-labelledby", h.id); box.appendChild(h);
    if (o.text) { const p = document.createElement("p"); p.textContent = o.text; box.appendChild(p); }
    let field = null;
    if (o.input) { field = document.createElement("input"); field.type = o.input.type || "text"; field.value = o.input.value || "";
      field.setAttribute("aria-label", o.input.label || o.title); field.autocomplete = "off"; box.appendChild(field); }
    const btns = document.createElement("div"); btns.className = "dm-btns"; box.appendChild(btns);
    const finish = v => { scrim.remove(); document.removeEventListener("keydown", keys, true); if (back && back.focus) back.focus(); done(v); };
    const all = [];
    (o.actions || []).concat([{ label: "Cancel", value: null, cancel: true }]).forEach(a => {
      const b = document.createElement("button"); b.type = "button"; b.textContent = a.label;
      b.className = a.destroy ? "dm-destroy" : a.go ? "dm-go" : "";
      b.onclick = () => finish(a.cancel ? null : field ? field.value.trim() : a.value); btns.appendChild(b); all.push(b); });
    function keys(e){
      if (e.key === "Escape") { e.preventDefault(); finish(null); }
      else if (e.key === "Enter" && field && document.activeElement === field) { e.preventDefault(); all[0].click(); }
      else if (e.key === "Tab") { const f = [field, ...all].filter(Boolean), i = f.indexOf(document.activeElement);
        e.preventDefault(); f[(i + (e.shiftKey ? f.length - 1 : 1)) % f.length].focus(); }
    }
    scrim.addEventListener("click", e => { if (e.target === scrim) finish(null); });
    document.addEventListener("keydown", keys, true);
    scrim.appendChild(box); document.body.appendChild(scrim);
    (field || ((o.actions || []).some(a => a.destroy) ? all[all.length - 1] : all[0])).focus(); // destroying: focus starts on Cancel
  });
}
/* A toast: something is done, at most one action (such as Undo). One at a time; 5 s, or 10 s with an action, and it
   waits while the pointer or focus is on it. Never for an error: those go where the problem is, or in a banner. */
let dmToastEl = null;
function dmToast(text, action){
  if (dmToastEl) dmToastEl.remove();
  const t = dmToastEl = document.createElement("div"); t.className = "dm-toast"; t.setAttribute("role", "status");
  const s = document.createElement("span"); s.textContent = text; t.appendChild(s);
  if (action) { const b = document.createElement("button"); b.type = "button"; b.textContent = action.label; b.onclick = () => { close(); action.run(); }; t.appendChild(b); }
  let left = action ? 10000 : 5000, at = Date.now(), timer = 0, held = 0;
  function close(){ clearTimeout(timer); t.remove(); if (dmToastEl === t) dmToastEl = null; }
  const run = () => { at = Date.now(); timer = setTimeout(close, left); };
  const hold = on => { held += on ? 1 : -1; if (on && held === 1) { clearTimeout(timer); left = Math.max(1500, left - (Date.now() - at)); } else if (!held) run(); };
  t.addEventListener("pointerenter", () => hold(true)); t.addEventListener("pointerleave", () => hold(false));
  t.addEventListener("focusin", () => hold(true)); t.addEventListener("focusout", () => hold(false));
  document.body.appendChild(t); run(); dmLive(text, false);
}
/* A banner: what stays true until it is solved, under the page's header, with the button that solves it. One at a
   time, the worst (highest rank) first; dmBanner(key, null) takes one away. fix() returns true once it is solved. */
const dmBanners = new Map();
function dmBanner(key, b){
  if (b) dmBanners.set(key, b); else dmBanners.delete(key);
  let el = document.getElementById("dm-banner");
  const top = [...dmBanners.entries()].sort((x, y) => (y[1].rank || 0) - (x[1].rank || 0))[0];
  if (!top) { if (el) el.remove(); return; }
  if (!el) { el = document.createElement("div"); el.id = "dm-banner"; el.className = "dm-banner"; el.setAttribute("role", "alert");
    const host = document.querySelector("[data-banner-after]") || document.querySelector("header");
    if (host) host.insertAdjacentElement("afterend", el); else document.body.prepend(el); }
  const [k, v] = top, same = el.dataset.key === k && el.dataset.text === v.text && el.dataset.label === (v.label || "");
  el._key = k;
  if (same) return; // the same message again (a poll that failed again): keep it, and the focus on its button
  el.textContent = ""; const s = document.createElement("span"); s.textContent = v.text; el.appendChild(s);
  if (v.fix) { const btn = document.createElement("button"); btn.type = "button"; btn.textContent = v.label || "Try again";
    btn.onclick = async () => { const key = el._key, now = dmBanners.get(key); if (!now || !now.fix) return; btn.disabled = true; let ok = false;
      try { ok = await now.fix(); } catch {} if (ok && dmBanners.has(key)) dmBanner(key, null); else btn.disabled = false; };
    el.appendChild(btn); }
  el.dataset.key = k; el.dataset.text = v.text; el.dataset.label = v.label || "";
  dmLive(v.text, true);
}
/* The hub's operator token (#145, #244), asked in a dialog; the page never keeps it. Resolves true once signed in. */
async function dmSignIn(){
  const t = await dmDialog({ title: "Sign in to change settings", text: "Enter this hub's operator token. It is in the hub's operator-token file and its startup log.",
    input: { type: "password", label: "Operator token" }, actions: [{ label: "Sign in", go: true }] });
  if (!t) return false;
  const s = await fetch("/api/session", { method:"POST", credentials:"same-origin",
    headers:{ "Authorization": "Bearer " + t, "Content-Type":"application/json" }, body:"{}" }).catch(() => null);
  return !!(s && s.ok);
}

""";
}
