namespace DeviceMaster.Hub;

/// <summary>
/// The fleet Screens page (#202, #213): one card per machine with a Turzx screen, each showing a live
/// preview of exactly what that screen displays (refreshed about every 5 s while the page is visible,
/// from <c>GET /api/fleet/machines/{name}/turzx/frame</c>) and that screen's own controls, Dashboard / Off
/// and brightness. There is no fleet-wide screen setting here: every screen is set on its own. While the
/// fleet manages Screens a change is that machine's override (<c>PUT /api/fleet/machines/{name}/screens</c>);
/// otherwise it goes straight to the machine's own settings (<c>POST /m/{name}/config.json</c>).
/// Sized for a phone in portrait (up to about four screens without scrolling) and for a desktop.
/// </summary>
public static class HubScreensPage
{
    /// <summary>Where a machine's screen lives: <c>/screens#name</c> highlights that machine's card.</summary>
    public static string Link(string machine) => "/screens#" + Uri.EscapeDataString(machine);

    public const string Html = """
<!doctype html>
<html lang="en">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1, viewport-fit=cover">
"""+WebIcon.Head+"""
<meta name="theme-color" content="#0B0E16" media="(prefers-color-scheme: dark)">
<meta name="theme-color" content="#E9EDF7" media="(prefers-color-scheme: light)">
<title>Screens · DeviceMaster Fleet</title>
<link rel="icon" href="data:image/svg+xml,%3Csvg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 64 64'%3E%3Cdefs%3E%3ClinearGradient id='g' x1='0' y1='1' x2='1' y2='0'%3E%3Cstop offset='0' stop-color='%2322D3EE'/%3E%3Cstop offset='1' stop-color='%23A855F7'/%3E%3C/linearGradient%3E%3C/defs%3E%3Crect x='2' y='2' width='60' height='60' rx='14' fill='url(%23g)'/%3E%3C/svg%3E">
<style>
""" + WebTheme.Css + """
* { box-sizing:border-box; margin:0; }
html,body { min-height:100%; }
body { background:var(--bg); color:var(--text); font:14px/1.4 var(--font); -webkit-tap-highlight-color:transparent;
  padding:max(10px, env(safe-area-inset-top)) 12px max(10px, env(safe-area-inset-bottom)); }
header { display:flex; align-items:center; gap:10px; margin-bottom:10px; }
.back { display:inline-flex; align-items:center; min-height:44px; padding:0 14px 0 10px; border-radius:10px; border:1px solid var(--line2);
  background:var(--raised); color:var(--text); text-decoration:none; font-size:14px; }
.back:hover { background:var(--hover); } .back:active { background:var(--pressed); }
h1 { font-size:28px; font-weight:600; line-height:1.2; }
header .sub { margin-left:auto; font-size:13px; color:var(--dim); text-align:right; }
.list { display:grid; gap:8px; }
.scr { background:var(--card); border:1px solid var(--line); border-radius:15px; padding:8px 10px; min-width:0; scroll-margin:12px; }
.scr.hl { border-color:var(--accent); box-shadow:0 0 0 1px var(--accent) inset; }
.top { display:flex; align-items:baseline; gap:8px; min-width:0; height:20px; }
.top a { color:var(--text); text-decoration:none; font-weight:600; font-size:15.5px; white-space:nowrap; flex:none; }
.top small { font-size:13px; color:var(--faint); font-variant-numeric:tabular-nums; white-space:nowrap; overflow:hidden; text-overflow:ellipsis; min-width:0; }
.top small.warn { color:var(--warn); }
.dot { width:8px; height:8px; border-radius:50%; background:var(--faint); flex:none; align-self:center; }
.dot.ok { background:var(--good); } .dot.bad { background:var(--bad); }
/* the panel is 1920×480: the preview keeps that shape at the card's width */
.pv { position:relative; margin-top:6px; aspect-ratio:4/1; border-radius:10px; overflow:hidden; background:#000; border:1px solid var(--line); }
.pv img { position:absolute; inset:0; width:100%; height:100%; object-fit:contain; display:block; }
.pv img[hidden] { display:none; }
.pv .ph { position:absolute; inset:0; display:flex; align-items:center; justify-content:center; color:#94A0C2; font-size:13px; }
.pv .ph[hidden] { display:none; }
.pv.stale img { opacity:.45; }
.ctl { display:flex; align-items:center; gap:10px; margin-top:6px; }
.segbar { flex:none; }
.segbar > button { min-height:44px; min-width:44px; font-size:14px; }
.bri { display:flex; align-items:center; gap:8px; flex:1; min-width:0; min-height:44px; }
input[type=range] { flex:1; min-width:0; height:44px; accent-color:var(--accent); }
input[type=range]:disabled { opacity:.4; }
.val { font-size:13px; font-weight:600; color:var(--text); min-width:40px; text-align:right; font-variant-numeric:tabular-nums; }
.note { font-size:12px; color:var(--faint); margin-top:10px; text-align:center; }
.err { display:flex; align-items:center; gap:10px; margin-top:6px; padding:4px 4px 4px 12px; border-radius:10px; font-size:13px; font-weight:600;
  color:var(--badtext); background:color-mix(in srgb, var(--bad) 14%, var(--card)); border:1px solid color-mix(in srgb, var(--bad) 45%, var(--card)); }
.err[hidden] { display:none; } .err span { flex:1; min-width:0; }
.err button { min-height:44px; padding:0 14px; border-radius:10px; border:1px solid var(--line2); background:var(--raised); color:var(--text); font:inherit; font-weight:600; cursor:pointer; }
.err button:hover { background:var(--hover); } .err button:active { background:var(--pressed); }
#dm-banner { margin:0 0 10px; }
.skel { height:190px; }
.empty { color:var(--faint); font-size:14px; padding:14px; text-align:center; background:var(--card); border:1px solid var(--line); border-radius:15px; }
@media (min-width:760px) {
  body { padding:20px 24px; }
  .list { grid-template-columns:repeat(auto-fill,minmax(460px,1fr)); }
  .scr { padding:10px 12px; }
}
</style>
</head>
<body>
<header><a class="back" href="/">‹ Fleet</a><h1>Screens</h1><span class="sub" id="sub"></span></header>
<div class="list" id="list"></div>
<div class="note" id="note" hidden></div>
<script>
""" + WebTheme.Script + """
// opened from the wall display (?kiosk=1, #200): back goes to /display, and it drifts back there after two idle minutes
const kiosk = new URLSearchParams(location.search).has("kiosk"), home = kiosk ? "/display" : "/";
document.querySelector(".back").href = home;
if (kiosk) { let touched = Date.now();
  ["pointerdown","keydown"].forEach(e => document.addEventListener(e, () => touched = Date.now(), true));
  setInterval(() => { if (Date.now() - touched > 120000) location.href = home; }, 5000); }
let machines = [], settings = null, editing = false, scrolled = false, shownKey = null;
const KEYS = ["TurzxScreen","TurzxBrightness","TurzxMetric"];
const MODES = [["Metrics","Dashboard"],["Off","Off"]]; // what the Windows app and the Linux agents both draw
const MODE_NUM = { Unmanaged:0, Off:1, Black:2, White:3, Metrics:4 }; // a machine's own settings take the number
const PREVIEW_MS = 5000; // how often a visible screen's picture is fetched again
const esc = s => String(s ?? "").replace(/[&<>"']/g, c => ({"&":"&amp;","<":"&lt;",">":"&gt;",'"':"&quot;","'":"&#39;"})[c]);
const st = () => (settings && settings.state) || {};
const managed = () => (st().Managed || []).includes("Screens");
const byName = name => machines.find(m => m.Name === name);
const pending = {}; // name -> { v, until }: what was just set, shown until the machine reports it
// what a machine's screen is set to: while the fleet manages Screens, its override (or the fleet's);
// otherwise what the machine itself runs
function valuesFor(name){
  const p = pending[name];
  if (p && Date.now() < p.until) return Object.assign({}, p.v);
  const r = {};
  if (managed()) {
    const f = st().Profile || {}, o = (st().Overrides || {})[name] || {};
    KEYS.forEach(k => r[k] = o[k] ?? f[k]);
  } else {
    const m = byName(name) || {};
    r.TurzxScreen = m.TurzxScreen; r.TurzxBrightness = m.TurzxBrightness;
  }
  return r;
}
// no fleet state file: the override path can't be written, a machine's own settings still can
const canWrite = name => { const m = byName(name); return hubUp() && !!m && m.Online && (!managed() || !!(settings && settings.writable)); };
const describe = v => v.TurzxScreen === "Off" ? "Off" : v.TurzxScreen === "Metrics" ? `Dashboard · ${v.TurzxBrightness ?? 100}%`
  : v.TurzxScreen === "Unmanaged" || v.TurzxScreen == null ? "left alone" : `${v.TurzxScreen} · ${v.TurzxBrightness ?? 100}%`;
const hashName = () => { try { return location.hash.length > 1 ? decodeURIComponent(location.hash.slice(1)) : null; } catch { return null; } };
// a screen it reports, or, while its capabilities aren't known yet (offline since the hub started), a screen setting it has
const hasOverride = name => { const o = (st().Overrides || {})[name]; return !!o && KEYS.some(k => o[k] != null); };
const hasScreen = m => m.Capabilities ? !!m.Capabilities.Turzx
  : hasOverride(m.Name) || (m.TurzxScreen != null && m.TurzxScreen !== "Unmanaged");
// operator token for writes (#145): asked for once when the hub says it's needed, then a sign-in cookie (#244)
async function opWrite(url, opts){
  opts = opts || {};
  const send = () => fetch(url, Object.assign({}, opts, { credentials: "same-origin" }));
  let r = await send();
  if (r.status === 403) { const j = await r.clone().json().catch(() => null);
    // #244: the token goes to the server once, for an HttpOnly session cookie; the page never keeps it
    if (j && j.needToken && await dmSignIn()) r = await send(); } // refused: the caller shows the 403's error
  return r;
}
try { sessionStorage.removeItem("dm-op-token"); } catch (e) {} // a token kept there before #244
// one screen's setting, always with a JSON body so the request carries a Content-Length (#49)
const failed = {}; // a screen whose last change didn't go through: { text, v } for its card's Try again
async function send(name, v){
  pending[name] = { v, until: Date.now() + 8000 };
  update();
  const enc = encodeURIComponent(name);
  const r = managed()
    ? await opWrite(`/api/fleet/machines/${enc}/screens`, { method:"PUT", headers:{"Content-Type":"application/json"}, body: JSON.stringify(v) })
    : await opWrite(`/m/${enc}/config.json`, { method:"POST", headers:{"Content-Type":"application/json"},
        body: JSON.stringify({ turzxScreen: MODE_NUM[v.TurzxScreen] ?? 4, turzxBrightness: v.TurzxBrightness ?? 100 }) });
  // design guide: only the card that failed shows the error, with Try again; the other cards keep working
  if (!r.ok) { delete pending[name]; const e = await r.json().catch(() => ({})); failed[name] = { text: `Not changed: ${e.error || "the hub answered " + r.status}`, v }; }
  else delete failed[name];
  await refresh();
  setTimeout(() => loadPreview(name, true), 2500); // show the change once the screen has drawn it, past the hub's cache
}
// ---- cards: built once per set of machines, then updated in place so the pictures never flicker ----
const cards = new Map();
function card(m){
  const N = esc(m.Name);
  const modes = MODES.map(([k, label]) => `<button data-act="mode" data-v="${k}">${label}</button>`).join("");
  return `<section class="scr" data-m="${N}">
    <div class="top"><span class="dot"></span><a href="${home}#m/${encodeURIComponent(m.Name)}">${N}</a><small></small></div>
    <div class="pv"><img alt="What ${N}'s screen shows" hidden><span class="ph">loading…</span></div>
    <div class="ctl"><div class="segbar" role="group" aria-label="Screen">${modes}</div>
      <span class="bri"><input type="range" min="0" max="100" data-act="bri" aria-label="Brightness"><span class="val"></span></span></div>
    <div class="err" role="alert" hidden><span></span><button data-act="retry">Try again</button></div>
  </section>`;
}
function update(){
  if (editing) return; // never redraw under a slider being dragged
  for (const [name, el] of cards) {
    const m = byName(name); if (!m) continue;
    const v = valuesFor(name), ok = canWrite(name);
    el.querySelector(".dot").className = "dot " + (m.Online ? "ok" : "bad");
    const line = el.querySelector(".top small");
    line.className = m.PushError ? "warn" : "";
    line.textContent = m.PushError ? `Last push failed: ${m.PushError}` : !m.Online ? "offline"
      : !m.Capabilities ? "screen not reported yet" : describe(v);
    line.title = line.textContent;
    el.querySelectorAll("button[data-act=mode]").forEach(b => { b.className = v.TurzxScreen === b.dataset.v ? "on" : ""; b.disabled = !ok; });
    const range = el.querySelector("input[type=range]"), b = v.TurzxBrightness ?? 100;
    range.value = b; range.disabled = !ok || v.TurzxScreen === "Off";
    el.querySelector(".val").textContent = b + "%";
    el.classList.toggle("hl", hashName() === name);
    const err = el.querySelector(".err"), f = failed[name];
    if (f) { if (err.firstChild.textContent !== f.text) err.firstChild.textContent = f.text; } err.hidden = !f;
  }
}
let renderLater = false;
function render(){
  if (editing) { renderLater = true; return; } // a slider is being dragged: rebuild once it's let go
  renderLater = false;
  const list = machines.filter(hasScreen), key = list.map(m => m.Name).join("\n");
  document.getElementById("sub").textContent = `${list.length} screen${list.length === 1 ? "" : "s"}`;
  if (key !== shownKey) {
    shownKey = key;
    cards.forEach(el => watcher.unobserve(el)); cards.clear();
    const host = document.getElementById("list");
    host.innerHTML = list.length ? list.map(card).join("")
      : `<div class="empty">Each server with a Turzx screen shows up here once DeviceMaster on it reports to this hub.</div>`;
    host.querySelectorAll(".scr").forEach(el => { cards.set(el.dataset.m, el); watcher.observe(el); });
  }
  update();
  const note = document.getElementById("note");
  const msg = !settings ? "" : managed() && !settings.writable ? "This hub is read-only (no fleet state file)." : "";
  note.textContent = msg; note.hidden = !msg;
  if (!scrolled && hashName() != null && cards.get(hashName())) { cards.get(hashName()).scrollIntoView({ block:"nearest" }); scrolled = true; }
}
// ---- live previews: only for cards on screen, only while the page is visible ----
const visible = new Set(), loading = new Set();
const watcher = new IntersectionObserver(entries => entries.forEach(e => {
  const name = e.target.dataset.m;
  if (e.isIntersecting) { visible.add(name); if (!e.target._loaded) loadPreview(name); } else visible.delete(name);
}));
function placeholder(el, text){
  const img = el.querySelector("img"), ph = el.querySelector(".ph");
  img.hidden = true; ph.hidden = false; ph.textContent = text;
}
async function loadPreview(name, fresh){
  const el = cards.get(name);
  if (!el || loading.has(name) || document.hidden) return;
  loading.add(name);
  try {
    const r = await fetch(`/api/fleet/machines/${encodeURIComponent(name)}/turzx/frame${fresh ? "?fresh=1" : ""}`, { cache:"no-store" });
    el._loaded = true;
    if (r.ok && (r.headers.get("Content-Type") || "").startsWith("image/")) {
      const url = URL.createObjectURL(await r.blob()), img = el.querySelector("img");
      await new Promise(done => { img.onload = img.onerror = done; img.src = url; });
      if (img._url) URL.revokeObjectURL(img._url);
      img._url = url; img.hidden = false; el.querySelector(".ph").hidden = true;
    } else {
      const j = await r.json().catch(() => ({}));
      placeholder(el, j.state === "off" ? "screen off" : j.state === "offline" ? "offline" : "no preview");
    }
    el.querySelector(".pv").classList.remove("stale");
  } catch { el.querySelector(".pv").classList.add("stale"); }
  finally { loading.delete(name); }
}
setInterval(() => { if (!document.hidden) visible.forEach(loadPreview); }, PREVIEW_MS);
document.addEventListener("visibilitychange", () => { if (!document.hidden) visible.forEach(loadPreview); });
// ---- controls ----
const nameOf = el => { const c = el.closest(".scr"); return c ? c.dataset.m : null; };
document.addEventListener("click", e => {
  const t = e.target.closest && e.target.closest("button[data-act=retry]");
  if (t) { const name = nameOf(t); if (name != null && failed[name]) send(name, failed[name].v); return; }
  const b = e.target.closest && e.target.closest("button[data-act=mode]");
  if (!b || b.disabled) return;
  const name = nameOf(b);
  if (name != null) send(name, Object.assign(valuesFor(name), { TurzxScreen: b.dataset.v }));
});
document.addEventListener("input", e => { if (e.target.dataset && e.target.dataset.act === "bri") { editing = true; e.target.nextElementSibling.textContent = e.target.value + "%"; } });
document.addEventListener("change", e => {
  if (!e.target.dataset || e.target.dataset.act !== "bri") return;
  editing = false;
  if (renderLater) render();
  const name = nameOf(e.target);
  if (name != null) send(name, Object.assign(valuesFor(name), { TurzxBrightness: +e.target.value }));
});
document.addEventListener("pointerdown", e => { if (e.target.type === "range") editing = true; });
document.addEventListener("pointerup", () => setTimeout(() => { editing = false; if (renderLater) render(); }, 400));
window.addEventListener("hashchange", () => { scrolled = false; render(); });
let lastSeen = 0, loadedOnce = false;
function hubUp(){ return Date.now() - lastSeen < 6000; } // a missed poll or two is fine; then the controls wait for the hub
async function refresh(){
  try {
    const [m, s] = await Promise.all([fetch("/api/fleet/machines"), fetch("/api/fleet/settings")]);
    if (!m.ok || !s.ok) throw new Error();
    machines = await m.json(); settings = await s.json();
    lastSeen = Date.now(); loadedOnce = true; dmBanner("offline", null);
    render();
    return true;
  } catch {
    // design guide, offline: the last data stays, with the time it is from; the controls need the hub, so they wait
    dmBanner("offline", { rank: 2, fix: refresh, text: lastSeen
      ? `The hub isn't answering. Showing what it reported at ${new Date(lastSeen).toLocaleTimeString([], {hour:"numeric", minute:"2-digit"})}.`
      : "The hub isn't answering yet." });
    if (loadedOnce) update(); // its controls need the hub: disabled until it answers again
    return false;
  }
}
// design guide, loading: nothing for 300 ms, then blocks in the shape of the cards; after 10 s, say what it waits for
setTimeout(() => { if (!loadedOnce) document.getElementById("list").innerHTML = `<div class="dm-skel skel"></div><div class="dm-skel skel"></div>`; }, 300);
setTimeout(() => { if (!loadedOnce) document.getElementById("sub").textContent = "waiting for the hub to list its servers…"; }, 10000);
refresh(); setInterval(refresh, 2000);
</script>
</body>
</html>
""";
}
