namespace DeviceMaster.Hub;

/// <summary>
/// Fleet Screens (#202), beside fleet Cooling and Lighting: one Turzx screen setting that every machine
/// follows, and per machine either "follow the fleet" or its own setting (a <c>FleetOverride</c> of the
/// Screens section). A single page sized for a phone in portrait and for a desktop without scrolling.
/// Writes go through the existing <c>PUT /api/fleet/settings/screens</c> and
/// <c>PUT /api/fleet/machines/{name}/screens</c>; this page adds no API of its own.
/// </summary>
public static class HubScreensPage
{
    /// <summary>Where a machine's screen setting lives: <c>/screens#name</c> highlights that machine's row.</summary>
    public static string Link(string machine) => "/screens#" + Uri.EscapeDataString(machine);

    public const string Html = """
<!doctype html>
<html lang="en">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1, viewport-fit=cover">
<title>Screens · DeviceMaster Fleet</title>
<link rel="icon" href="data:image/svg+xml,%3Csvg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 64 64'%3E%3Cdefs%3E%3ClinearGradient id='g' x1='0' y1='1' x2='1' y2='0'%3E%3Cstop offset='0' stop-color='%234f8cff'/%3E%3Cstop offset='.5' stop-color='%23d06cd8'/%3E%3Cstop offset='1' stop-color='%23ff7a45'/%3E%3C/linearGradient%3E%3C/defs%3E%3Crect x='2' y='2' width='60' height='60' rx='14' fill='url(%23g)'/%3E%3C/svg%3E">
<style>
:root {
  --bg:#0f1115; --card:#171a20; --card2:#1d2129; --line:#2a2f39; --line2:#3c4351;
  --text:#eceef2; --dim:#a0a6b3; --faint:#6b7180; --accent:#ff7a45; --accent2:#ffb08f;
  --good:#34d399; --warn:#fbbf24; --danger:#ef4444; --inset:#0c0e12;
  --grad:linear-gradient(90deg,#4f8cff,#d06cd8,#ff7a45);
}
* { box-sizing:border-box; margin:0; }
html,body { min-height:100%; }
body { background:var(--bg); color:var(--text); font:14px/1.4 "Segoe UI",system-ui,sans-serif; -webkit-tap-highlight-color:transparent;
  padding:max(12px, env(safe-area-inset-top)) 16px max(12px, env(safe-area-inset-bottom)); }
header { display:flex; align-items:center; gap:10px; margin-bottom:12px; }
.back { display:inline-flex; align-items:center; min-height:44px; padding:0 14px 0 10px; border-radius:10px; border:1px solid var(--line2);
  background:var(--inset); color:var(--dim); text-decoration:none; font-size:13.5px; }
.back:hover { color:var(--text); }
h1 { font-size:21px; font-weight:700; }
header .sub { margin-left:auto; font-size:12px; color:var(--faint); text-align:right; }
.layout { display:grid; gap:12px; }
.card { background:var(--card); border:1px solid var(--line); border-radius:15px; padding:12px 14px; min-width:0; }
.cname { font-size:15px; font-weight:600; }
.row { display:flex; align-items:center; gap:10px; }
.seg { display:flex; gap:6px; flex:none; }
.seg button { min-height:44px; min-width:44px; padding:0 14px; background:var(--inset); border:1px solid var(--line2); color:var(--dim);
  font:13px "Segoe UI",sans-serif; border-radius:10px; cursor:pointer; }
.seg button.on { background:var(--grad); border-color:transparent; color:#fff; font-weight:600; }
.seg button:disabled { opacity:.5; cursor:default; }
.ctl { display:flex; align-items:center; gap:10px; margin-top:10px; flex-wrap:wrap; }
.ctl > label { font-size:12px; color:var(--faint); width:72px; }
.bri { display:flex; align-items:center; gap:8px; flex:1; min-width:150px; min-height:44px; }
input[type=range] { flex:1; min-width:0; height:44px; accent-color:var(--accent); }
.val { font-size:13px; font-weight:600; color:var(--accent2); min-width:40px; text-align:right; font-variant-numeric:tabular-nums; }
.note { font-size:12px; color:var(--faint); margin-top:8px; }
.note.warn { color:var(--warn); }
h2 { font-size:11px; font-weight:600; text-transform:uppercase; letter-spacing:.06em; color:var(--faint); margin:2px 2px 8px; }
.list { display:grid; gap:6px; }
.mrow { background:var(--card); border:1px solid var(--line); border-radius:13px; padding:4px 6px 4px 12px; min-width:0; scroll-margin:12px; }
.mrow.hl { border-color:var(--accent); box-shadow:0 0 0 1px var(--accent) inset; }
.mrow .ctl { margin:2px 0 4px; }
.who { min-width:0; flex:1; }
.who a { color:var(--text); text-decoration:none; font-weight:600; font-size:14.5px; display:block; white-space:nowrap; overflow:hidden; text-overflow:ellipsis; }
.who small { display:block; font-size:11.5px; color:var(--faint); white-space:nowrap; overflow:hidden; text-overflow:ellipsis; }
.who small b { font-weight:600; color:var(--dim); }
.who small.warn { color:var(--warn); }
.dot { width:8px; height:8px; border-radius:50%; background:var(--faint); flex:none; }
.dot.ok { background:var(--good); } .dot.bad { background:var(--danger); }
.empty { color:var(--faint); font-size:13px; padding:14px; text-align:center; }
@media (min-width:900px) {
  body { padding:22px 26px; }
  .layout { grid-template-columns:360px 1fr; align-items:start; }
  .list { grid-template-columns:repeat(auto-fill,minmax(330px,1fr)); align-items:start; }
}
</style>
</head>
<body>
<header><a class="back" href="/">‹ Fleet</a><h1>Screens</h1><span class="sub" id="sub">loading…</span></header>
<div class="layout">
  <section class="card" id="fleet"></section>
  <section><h2>Servers with a Turzx screen</h2><div class="list" id="list"></div></section>
</div>
<script>
// opened from the wall display (?kiosk=1, #200): back goes to /display, and it drifts back there after two idle minutes
const kiosk = new URLSearchParams(location.search).has("kiosk"), home = kiosk ? "/display" : "/";
document.querySelector(".back").href = home;
if (kiosk) { let touched = Date.now();
  ["pointerdown","keydown"].forEach(e => document.addEventListener(e, () => touched = Date.now(), true));
  setInterval(() => { if (Date.now() - touched > 120000) location.href = home; }, 5000); }
let machines = [], settings = null, editing = false, scrolled = false;
const KEYS = ["TurzxScreen","TurzxBrightness","TurzxMetric"];
const MODES = [["Metrics","Dashboard"],["Off","Off"]]; // what the Windows app and the Linux agents both draw
const esc = s => String(s ?? "").replace(/[&<>"']/g, c => ({"&":"&amp;","<":"&lt;",">":"&gt;",'"':"&quot;","'":"&#39;"})[c]);
const st = () => (settings && settings.state) || {};
const managed = () => (st().Managed || []).includes("Screens");
const canWrite = () => !!(settings && settings.writable);
function own(name){ const o = (st().Overrides || {})[name]; return o && KEYS.some(k => o[k] != null) ? o : null; }
function valuesFor(name){
  const f = st().Profile || {}, o = (name != null && own(name)) || {}, r = {};
  KEYS.forEach(k => r[k] = o[k] ?? f[k]);
  return r;
}
const describe = v => v.TurzxScreen === "Off" ? "Off" : v.TurzxScreen === "Metrics" ? `Dashboard · ${v.TurzxBrightness ?? 100}%`
  : v.TurzxScreen === "Unmanaged" || v.TurzxScreen == null ? "left alone" : `${v.TurzxScreen} · ${v.TurzxBrightness ?? 100}%`;
const hashName = () => location.hash.length > 1 ? decodeURIComponent(location.hash.slice(1)) : null;
const hasScreen = m => !!(m.Capabilities && m.Capabilities.Turzx) || !!own(m.Name);
// operator token for writes (#145): kept per browser session; asked for once when the hub says it's needed
async function opWrite(url, opts){
  opts = opts || {};
  const send = () => { const h = Object.assign({}, opts.headers); const t = sessionStorage.getItem("dm-op-token");
    if (t) h["Authorization"] = "Bearer " + t; return fetch(url, Object.assign({}, opts, { headers: h })); };
  let r = await send();
  if (r.status === 403) { const j = await r.clone().json().catch(() => null);
    if (j && j.needToken) { const t = prompt("Hub operator token (in the hub's operator-token file / startup log):", "");
      if (t) { sessionStorage.setItem("dm-op-token", t.trim()); r = await send(); } } }
  return r;
}
// always a JSON body, so the request carries a Content-Length (#49)
async function put(url, body){
  const r = await opWrite(url, { method:"PUT", headers:{"Content-Type":"application/json"}, body: JSON.stringify(body) });
  if (!r.ok) { const e = await r.json().catch(() => ({})); alert(e.error || `Not saved (${r.status})`); }
  await refresh();
}
function send(name, v){
  return name == null ? put("/api/fleet/settings/screens", Object.assign({}, v, { managed:true }))
                      : put(`/api/fleet/machines/${encodeURIComponent(name)}/screens`, v);
}
// the mode buttons and brightness slider, for the fleet (no data-m) or one machine (data-m = its name)
function controls(name, v){
  const m = name == null ? "" : ` data-m="${esc(name)}"`, dis = canWrite() ? "" : " disabled";
  const modes = MODES.map(([k, label]) => `<button class="${v.TurzxScreen === k ? "on" : ""}" data-act="mode" data-v="${k}"${m}${dis}>${label}</button>`).join("");
  const b = v.TurzxBrightness ?? 100;
  const bri = v.TurzxScreen === "Off" ? "" :
    `<span class="bri"><input type="range" min="0" max="100" value="${b}" data-act="bri"${m}${dis} aria-label="Brightness"><span class="val">${b}%</span></span>`;
  return `<div class="seg">${modes}</div>${bri}`;
}
function fleetCard(){
  const on = managed(), v = valuesFor(null), dis = canWrite() ? "" : " disabled";
  const list = machines.filter(hasScreen), owners = list.filter(m => own(m.Name)).length;
  let html = `<div class="row"><span class="cname">Fleet default</span><span style="flex:1"></span>
    <div class="seg"><button class="${on ? "on" : ""}" data-act="manage" data-v="1"${dis}>Fleet</button>
    <button class="${on ? "" : "on"}" data-act="manage" data-v="0"${dis}>Each server</button></div></div>`;
  html += on
    ? `<div class="ctl">${controls(null, v)}</div>
       <div class="note">${list.length - owners} follow the fleet${owners ? ` · ${owners} with their own setting` : ""}.</div>`
    : `<div class="note">Each server keeps its own screen setting. Pick Fleet to set every Turzx screen at once.</div>`;
  if (!settings) html += `<div class="note">loading…</div>`;
  else if (!settings.writable) html += `<div class="note">This hub is read-only (no fleet state file).</div>`;
  else if (!settings.user) html += `<div class="note">Open this page through its tailnet address to change settings.</div>`;
  return html;
}
function machineRow(m){
  const mine = own(m.Name), v = valuesFor(m.Name), N = esc(m.Name), dis = canWrite() ? "" : " disabled", on = managed();
  const state = !on ? "Its own setting (the fleet doesn't manage screens)"
    : `${mine ? "<b>Own setting</b>" : "Follows fleet"} · ${esc(describe(v))}`;
  const line = m.PushError ? `<small class="warn" title="${esc(m.PushError)}">Last push failed: ${esc(m.PushError)}</small>`
    : `<small>${m.Online ? "" : "offline · "}${state}</small>`;
  return `<div class="mrow${hashName() === m.Name ? " hl" : ""}" data-m="${N}">
    <div class="row"><span class="dot ${m.Online ? "ok" : "bad"}"></span>
      <div class="who"><a href="${home}#m/${encodeURIComponent(m.Name)}">${N}</a>${line}</div>
      ${on ? `<div class="seg"><button class="${mine ? "" : "on"}" data-act="follow" data-m="${N}"${dis}>Fleet</button>
        <button class="${mine ? "on" : ""}" data-act="own" data-m="${N}"${dis}>Own</button></div>` : ""}</div>
    ${on && mine ? `<div class="ctl">${controls(m.Name, v)}</div>` : ""}</div>`;
}
function render(){
  if (editing) return; // never redraw under a slider being dragged
  const list = machines.filter(hasScreen);
  document.getElementById("sub").textContent = `${list.length} of ${machines.length} servers have a screen`;
  document.getElementById("fleet").innerHTML = fleetCard();
  document.getElementById("list").innerHTML = list.length ? list.map(machineRow).join("")
    : `<div class="card empty">No server reports a Turzx screen yet.</div>`;
  if (!scrolled && hashName() != null) {
    const row = [...document.querySelectorAll(".mrow")].find(r => r.dataset.m === hashName());
    if (row) { row.scrollIntoView({ block:"nearest" }); scrolled = true; }
  }
}
const scopeOf = el => "m" in el.dataset ? el.dataset.m : null;
document.addEventListener("click", e => {
  const b = e.target.closest && e.target.closest("button[data-act]");
  if (!b || b.disabled) return;
  const name = scopeOf(b), act = b.dataset.act;
  if (act === "manage") {
    const v = valuesFor(null);
    if (b.dataset.v === "1" && v.TurzxScreen !== "Off" && v.TurzxScreen !== "Metrics") v.TurzxScreen = "Metrics"; // a new fleet starts on the dashboard
    put("/api/fleet/settings/screens", Object.assign(v, { managed: b.dataset.v === "1" }));
  }
  else if (act === "mode") send(name, Object.assign(valuesFor(name), { TurzxScreen: b.dataset.v }));
  else if (act === "follow" && own(name)) put(`/api/fleet/machines/${encodeURIComponent(name)}/screens`, { follow:true });
  else if (act === "own" && !own(name)) send(name, valuesFor(name));
});
document.addEventListener("input", e => { if (e.target.dataset && e.target.dataset.act === "bri") { editing = true; e.target.nextElementSibling.textContent = e.target.value + "%"; } });
document.addEventListener("change", e => {
  if (!e.target.dataset || e.target.dataset.act !== "bri") return;
  editing = false;
  const name = scopeOf(e.target);
  send(name, Object.assign(valuesFor(name), { TurzxBrightness: +e.target.value }));
});
document.addEventListener("pointerdown", e => { if (e.target.type === "range") editing = true; });
document.addEventListener("pointerup", () => setTimeout(() => editing = false, 400));
window.addEventListener("hashchange", () => { scrolled = false; render(); });
async function refresh(){
  try {
    const [m, s] = await Promise.all([fetch("/api/fleet/machines"), fetch("/api/fleet/settings")]);
    machines = await m.json(); settings = await s.json();
    render();
  } catch { document.getElementById("sub").textContent = "hub not answering"; }
}
refresh(); setInterval(refresh, 2000);
</script>
</body>
</html>
""";
}
