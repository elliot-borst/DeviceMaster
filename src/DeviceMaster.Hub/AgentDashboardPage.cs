namespace DeviceMaster.Hub;

/// <summary>
/// The full DeviceMaster page each agent serves (and the hub serves per server at /m/{name}/).
/// Shared by the Linux agent and every hub (#68).
/// </summary>
public static class AgentDashboardPage
{
    public const string Html = """
<!doctype html>
<html lang="en">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<meta name="theme-color" content="#0B0E16" media="(prefers-color-scheme: dark)">
<meta name="theme-color" content="#E9EDF7" media="(prefers-color-scheme: light)">
<title>DeviceMaster</title>
<link rel="icon" href="data:image/svg+xml,%3Csvg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 64 64'%3E%3Cdefs%3E%3ClinearGradient id='g' x1='0' y1='1' x2='1' y2='0'%3E%3Cstop offset='0' stop-color='%2322D3EE'/%3E%3Cstop offset='1' stop-color='%23A855F7'/%3E%3C/linearGradient%3E%3CclipPath id='d'%3E%3Cpath d='M11.5 12H32.50A20.0 20.0 0 0 1 32.50 52H11.5Z'/%3E%3C/clipPath%3E%3C/defs%3E%3Crect x='2' y='2' width='60' height='60' rx='14' fill='url(%23g)'/%3E%3Cg clip-path='url(%23d)' fill='%230A1228'%3E%3Crect x='11.50' y='12' width='8.00' height='40' rx='2.40'/%3E%3Crect x='22.50' y='12' width='8.00' height='40' rx='2.40'/%3E%3Crect x='33.50' y='12' width='8.00' height='40' rx='2.40'/%3E%3Crect x='44.50' y='12' width='8.00' height='40' rx='2.40'/%3E%3C/g%3E%3C/svg%3E">
<style>
""" + WebTheme.Css + """
:root { --bad-edge:color-mix(in srgb,var(--bad) 45%,var(--card)); --bad-fill:color-mix(in srgb,var(--bad) 12%,var(--card));
  --warn-edge:color-mix(in srgb,var(--warn) 45%,var(--card)); --warn-fill:color-mix(in srgb,var(--warn) 10%,var(--card)); }
* { box-sizing:border-box; margin:0; }
html,body { min-height:100%; }
body { background:var(--bg); color:var(--text); font:14px/1.45 var(--font); }
.mono { font-family:Consolas,monospace; }
/* ---- header: the way back to the fleet, the logo and name with this machine under it, the menu, then the state and Blackout ---- */
.apphead { display:flex; align-items:center; flex-wrap:wrap; gap:12px 18px; padding:16px 24px 18px; }
.fleetback { display:none; align-items:center; min-height:36px; padding:0 14px; border-radius:10px; background:var(--raised); border:1px solid var(--line2);
  color:var(--text); text-decoration:none; font-size:14px; white-space:nowrap; }
.fleetback:hover { background:var(--hover); } .fleetback:active { background:var(--pressed); }
.brandrow { display:flex; align-items:center; gap:11px; min-width:0; }
.brandrow svg { width:38px; height:38px; flex:none; }
.brand { font-size:18px; font-weight:700; line-height:1.2; color:var(--accent); }
.brandsub { font-size:12px; color:var(--faint); white-space:nowrap; overflow:hidden; text-overflow:ellipsis; }
.menu { display:flex; gap:2px; padding:3px; background:var(--card); border:1px solid var(--line); border-radius:12px; }
.navbtn { display:flex; align-items:center; justify-content:center; background:transparent; border:0; color:var(--dim);
  font:13px var(--font); padding:7px 16px; border-radius:9px; cursor:pointer; white-space:nowrap; }
.navbtn:hover { background:var(--hover); color:var(--text); } .navbtn:active { background:var(--pressed); }
.navbtn.active { background:var(--grad); color:var(--ongrad); font-weight:600; }
.navbtn:focus-visible { outline:2px solid var(--accent); outline-offset:2px; }
.headright { margin-left:auto; display:flex; align-items:center; gap:18px; }
.state { display:flex; align-items:center; gap:8px; font-size:13px; color:var(--dim); white-space:nowrap; }
.dot { width:8px; height:8px; border-radius:50%; background:var(--faint); flex:none; }
.dot.ok { background:var(--good); } .dot.bad { background:var(--bad); }
/* ---- main ---- */
main { padding:0 6px 24px 24px; min-width:0; } /* the cards' own 18 px right margin makes the right edge 24 */
.page { display:none; } .page.active { display:block; }
.dashstatus { font-size:14px; font-weight:600; margin:0 0 14px 2px; }
.dashstatus.warn { color:var(--warn); }
.card { background:var(--card); border:1px solid var(--line); border-radius:15px; padding:18px 20px; margin:0 18px 18px 0; }
.cardhead { display:flex; align-items:center; gap:12px; margin-bottom:16px; }
.tile { width:34px; height:34px; border-radius:10px; background:var(--inset); border:1px solid var(--line);
  display:flex; align-items:center; justify-content:center; color:var(--accent); font-size:16px; flex:none; }
.cardtitle { font-size:15.5px; font-weight:600; }
.cardsub { font-size:13px; color:var(--faint); }
.grid { display:grid; grid-template-columns:repeat(auto-fill,minmax(168px,1fr)); gap:12px; }
.tiles { display:grid; grid-template-columns:repeat(2,minmax(0,1fr)); margin-bottom:0; }
@media (max-width:1100px){ .tiles { grid-template-columns:repeat(2,minmax(0,1fr)); } }
/* CPU | GPU sections, each with four inset stats (MiniStat on the desktop) */
.procs { display:grid; grid-template-columns:repeat(2,minmax(0,1fr)); margin-top:4px; }
@media (max-width:1100px){ .procs { grid-template-columns:minmax(0,1fr); } }
.minis { display:grid; grid-template-columns:repeat(4,minmax(0,1fr)); gap:10px; }
.mini { background:var(--inset); border:1px solid var(--line); border-radius:11px; padding:13px 16px; min-width:0; }
.mini .k { font-size:13px; color:var(--faint); }
.mini .v { font-size:30px; font-weight:700; margin:4px 0 2px; line-height:1.15; white-space:nowrap; font-variant-numeric:tabular-nums; }
.mini .sub { font-size:12px; color:var(--faint); min-height:15px; }
.stat { background:var(--card); border:1px solid var(--line); border-radius:15px; padding:18px 20px; margin:0 18px 18px 0; min-width:0; }
.stat .k { font-size:13px; color:var(--faint); }
.stat .v { font-size:36px; font-weight:700; margin:4px 0 2px; line-height:1.15; white-space:nowrap; font-variant-numeric:tabular-nums; }
.stat .sub { font-size:12px; color:var(--faint); min-height:15px; }
/* Cooling page: same cards as the desktop (Fan control, then Fan curve) */
.cardhead .badge { margin-left:auto; align-self:flex-start; font-size:13px; font-weight:600; display:flex; align-items:center; gap:7px; color:var(--faint); }
.cardhead .badge i { width:9px; height:9px; border-radius:50%; background:currentColor; }
.cardhead .badge.ok { color:var(--good); } .cardhead .badge.bad { color:var(--bad); }
.ctl { display:flex; align-items:center; gap:10px; margin:0 0 12px; flex-wrap:wrap; }
.ctl > label { font-size:13px; color:var(--dim); min-width:58px; }
.segbar > button { min-height:32px; font-size:14px; }
/* the effect dropdown (#214): a native <select>, a rounded rectangle like the fields */
select.effsel { appearance:none; -webkit-appearance:none; border-radius:10px; min-height:32px; min-width:150px; padding:5px 2.2em 5px 12px; font:14px var(--font); cursor:pointer;
  background:url("data:image/svg+xml,%3Csvg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 12 8'%3E%3Cpath d='M1 1.5l5 5 5-5' fill='none' stroke='%237985AA' stroke-width='1.8' stroke-linecap='round' stroke-linejoin='round'/%3E%3C/svg%3E") no-repeat right .8em center/.75em, var(--inset); }
select.effsel:focus-visible { outline:2px solid var(--accent); outline-offset:2px; }
select.effsel option { background:var(--raised); color:var(--text); }
.readout { font-size:13px; font-weight:600; color:var(--text); margin-left:6px; font-variant-numeric:tabular-nums; }
/* slider: the accent fills it up to the thumb */
input.gslider { -webkit-appearance:none; appearance:none; flex:1; max-width:460px; height:10px; border-radius:5px; border:1px solid var(--line);
  background:linear-gradient(var(--accent),var(--accent)) 0/var(--pct,0%) 100% no-repeat, var(--inset); cursor:pointer; }
input.gslider::-webkit-slider-thumb { -webkit-appearance:none; width:22px; height:22px; border-radius:50%; background:#fff; border:1px solid var(--line2); box-shadow:0 1px 3px rgba(0,0,0,.3); }
input.gslider::-moz-range-thumb { width:22px; height:22px; border-radius:50%; background:#fff; border:1px solid var(--line2); }
.pct { font-size:13px; font-weight:600; color:var(--text); min-width:40px; }
.coolline { font-size:14px; font-weight:600; margin:14px 0 10px; font-variant-numeric:tabular-nums; }
.coolline.warn { color:var(--warn); }
.fanline { font-size:13px; color:var(--warn); font-weight:600; }
.fanline.ok { color:var(--dim); font-weight:400; }
.devrow { display:flex; justify-content:space-between; gap:10px; background:var(--inset); border:1px solid var(--line); border-radius:10px; padding:8px 12px; font-size:13px; }
.devrow .id { font-family:Consolas,monospace; color:var(--faint); font-size:12px; margin-left:auto; margin-right:12px; }
.devrow .r { color:var(--text); font-weight:600; white-space:nowrap; }
#curveSvg { width:100%; height:340px; display:block; touch-action:none; user-select:none; }
#curveSvg .h { cursor:move; }
#curveCard.idle #curveSvg { opacity:.6; }
/* "Fans right now": same pills as the desktop dashboard */
.fangrid { display:grid; grid-template-columns:repeat(4,minmax(0,1fr)); gap:0 8px; }
@media (max-width:1100px){ .fangrid { grid-template-columns:repeat(2,minmax(0,1fr)); } }
.fanpill { display:flex; justify-content:space-between; gap:10px; background:var(--inset); border:1px solid var(--line); border-radius:10px;
  padding:10px 14px; margin-bottom:8px; font-size:13px; min-width:0; }
.fanpill .n { overflow:hidden; text-overflow:ellipsis; white-space:nowrap; }
.fanpill .r { color:var(--text); font-weight:600; white-space:nowrap; font-variant-numeric:tabular-nums; }
.fanpill .r.none { color:var(--faint); font-weight:400; }
.dashwarn { color:var(--warn); font-size:13px; margin:2px 0 2px 2px; }
.v.good { color:var(--good); } .v.warn { color:var(--warn); } .v.bad { color:var(--bad); }
/* banner */
.banner { display:none; border-radius:12px; padding:13px 16px; margin-bottom:16px; font-size:14px; border:1px solid; }
.banner.bad { display:block; background:var(--bad-fill); border-color:var(--bad-edge); color:var(--bad); }
.banner.warn { display:block; background:var(--warn-fill); border-color:var(--warn-edge); color:var(--warn); }
/* controls */
.row { display:flex; align-items:center; gap:14px; margin:11px 0; flex-wrap:wrap; }
.row label { min-width:118px; font-size:14px; color:var(--dim); }
.row .val { min-width:64px; text-align:right; font-size:13px; font-weight:600; font-variant-numeric:tabular-nums; }
select, input[type=color] { background:var(--inset); border:1px solid var(--line2); color:var(--text); border-radius:10px; padding:7px 10px; font-size:14px; }
select:focus, input:focus-visible { border-color:var(--accent); outline:none; }
input[type=range] { flex:1; max-width:340px; accent-color:var(--accent); height:22px; }
input[type=color] { padding:3px 5px; width:52px; height:36px; cursor:pointer; }
/* switch: 40 × 22, the gradient when on */
.toggle { position:relative; width:40px; height:22px; flex:none; }
.toggle input { opacity:0; width:0; height:0; position:absolute; }
.toggle .tk { position:absolute; inset:0; background:var(--line2); border-radius:11px; cursor:pointer; transition:.15s; }
.toggle .tk:before { content:""; position:absolute; width:16px; height:16px; border-radius:50%; background:#fff; left:3px; top:3px; transition:.15s; }
.toggle input:checked + .tk { background:var(--grad); }
.toggle input:checked + .tk:before { transform:translateX(18px); }
.toggle input:focus-visible + .tk { outline:2px solid var(--accent); outline-offset:2px; }
.togglerow { display:flex; align-items:center; gap:10px; font-size:14px; cursor:pointer; white-space:nowrap; }
.btn { background:var(--raised); border:1px solid var(--line2); color:var(--text); border-radius:10px; min-height:28px; padding:4px 12px; font:14px var(--font); cursor:pointer; }
.btn:hover { background:var(--hover); } .btn:active { background:var(--pressed); }
.note { font-size:12px; color:var(--faint); margin-top:8px; line-height:1.5; }
/* swatches: the real LED colours, not theme colours */
.swatches { display:flex; gap:8px; flex-wrap:wrap; }
.swatch { width:30px; height:30px; border-radius:8px; border:1px solid var(--line2); cursor:pointer; display:inline-flex; align-items:center; justify-content:center; font-weight:900; font-size:18px; line-height:1; }
.swatch.sel { box-shadow:0 0 0 3px var(--bg), 0 0 0 5px var(--text); transform:scale(1.12); } /* selected: a tick + a ring, visible on every colour */
.preview { width:52px; height:34px; border-radius:10px; background:#8000ff; border:1px solid var(--line2); }
.preview.rainbow { background:linear-gradient(90deg,#f00,#ff0,#0f0,#0ff,#00f,#f0f,#f00) 0/200% 100%; animation:rb var(--rbs,7s) linear infinite; }
.preview.christmas { background:linear-gradient(90deg,#d40000 0 9%,#00c80c 16% 34%,#0a28e6 41% 59%,#ff4000 66% 84%,#d40000 91%) 0/200% 100%; animation:rb var(--rbs,7s) linear infinite; }
.preview.gta6 { background:linear-gradient(90deg,#ff2800,#ff0046,#ff0078,#ff00be,#7800ff,#2800ff,#0019ff,#2800ff,#7800ff,#ff00be,#ff0078,#ff0046,#ff2800) 0/200% 100%; animation:rb var(--rbs,7s) linear infinite; }
@keyframes rb { to { background-position:200% 0; } }
@media (prefers-reduced-motion: reduce){ .preview.rainbow, .preview.gta6, .preview.christmas { animation:none; } }
/* table */
/* tables (design guide): words left, numbers right in tabular figures, headings at 12 that stay in view and sort */
table { width:100%; border-collapse:collapse; font-size:13px; }
th { text-align:left; color:var(--dim); font-weight:600; font-size:12px; padding:0; border-bottom:1px solid var(--line);
  position:sticky; top:0; background:var(--card); }
th button { all:unset; display:flex; align-items:center; gap:4px; width:100%; box-sizing:border-box; padding:7px 10px; cursor:pointer; }
th.num button { justify-content:flex-end; }
th .hd { display:block; padding:7px 10px; }
th button:focus-visible { outline:2px solid var(--accent); outline-offset:-2px; border-radius:4px; }
th .arrow { font-size:10px; }
td { height:32px; padding:0 10px; border-bottom:1px solid var(--line); color:var(--text); font-variant-numeric:tabular-nums; }
th.num, td.num { text-align:right; }
tr:last-child td { border-bottom:0; }
td.dim { color:var(--dim); }
.unit-sm { display:none; }
@media (pointer:coarse){ td { height:44px; } th button { min-height:44px; } }
/* on a phone each row is a block: the device and its speed, then the rest in secondary text */
@media (max-width:600px){
  table.blocks thead { display:none; }
  table.blocks tr { display:flex; flex-wrap:wrap; align-items:center; column-gap:12px; row-gap:2px; padding:8px 0; border-bottom:1px solid var(--line); }
  table.blocks tr:last-child { border-bottom:0; }
  table.blocks td { height:auto; padding:0; border:0; }
  table.blocks td.lead { order:0; flex:1 0 55%; font-weight:600; }
  table.blocks td.main { order:1; text-align:right; font-weight:600; }
  table.blocks td.rest { order:2; text-align:left; color:var(--dim); font-size:12px; }
  table.blocks td.rest .pill { font-size:11px; padding:0 6px; }
  table.blocks td.rest::before { content:attr(data-k) " "; }
  table.blocks .unit-sm { display:inline; }
}
.pill { display:inline-block; padding:2px 9px; border-radius:10px; font-size:12px; border:1px solid var(--line2); color:var(--dim); }
.pill.fan { color:var(--accent); border-color:color-mix(in srgb,var(--accent) 45%,var(--card)); }
#dm-banner { margin:0 22px 16px; }
@media (max-width:760px){ #dm-banner { margin:0 14px 14px; } }
/* a phone: the menu takes its own row, its tabs share the width */
@media (max-width:760px){ .apphead{padding:12px 14px 14px} main{padding:0 0 18px 14px} .card,.stat{margin:0 14px 14px 0} .menu{order:3;width:100%} .navbtn{flex:1 1 0;padding:9px 4px}
  .minis{grid-template-columns:repeat(2,minmax(0,1fr))} .tiles{grid-template-columns:repeat(2,minmax(0,1fr))} .fangrid{grid-template-columns:minmax(0,1fr)} }
</style>
</head>
<body>
<header class="apphead">
  <a class="fleetback" id="fleetBack" href="../../">← All servers</a>
  <div class="brandrow"><svg viewBox="0 0 64 64" aria-hidden="true"><defs><linearGradient id="lg" x1="0" y1="1" x2="1" y2="0"><stop offset="0" stop-color="#22D3EE"/><stop offset="1" stop-color="#A855F7"/></linearGradient><clipPath id="ld"><path d="M11.5 12H32.5A20 20 0 0 1 32.5 52H11.5Z"/></clipPath></defs><rect x="2" y="2" width="60" height="60" rx="14" fill="url(#lg)"/><g clip-path="url(#ld)" fill="#0A1228"><rect x="11.5" y="12" width="8.25" height="40" rx="2.48"/><rect x="22.75" y="12" width="8.25" height="40" rx="2.48"/><rect x="34" y="12" width="8.25" height="40" rx="2.48"/><rect x="45.25" y="12" width="8.25" height="40" rx="2.48"/></g></svg><div><div class="brand">DeviceMaster</div><div class="brandsub" id="asideBuild"></div></div></div>
  <nav class="menu">
    <button class="navbtn active" data-page="dashboard">Dashboard</button>
    <button class="navbtn" data-page="cooling">Cooling</button>
    <button class="navbtn" data-page="lighting">Lighting</button>
    <button class="navbtn" data-page="devices">Devices</button>
  </nav>
  <div class="headright">
    <div class="state"><div class="dot" id="dot"></div><span id="foot">connecting…</span></div>
    <label class="togglerow" for="blackout"><span>Blackout</span>
      <span class="toggle"><input type="checkbox" id="blackout"><span class="tk"></span></span></label>
  </div>
</header>
<main>

  <!-- ============ DASHBOARD ============ -->
  <section class="page active" id="page-dashboard">
    <div class="dashstatus" id="dashStatus">Connecting…</div>
    <div class="tiles">

      <div class="stat"><div class="k">Fans</div><div class="v" id="fans">—</div><div class="sub" id="fansSub"></div></div>
      <div class="stat"><div class="k">Duty</div><div class="v" id="duty">—</div><div class="sub" id="dutySub"></div></div>
    </div>
    <div class="procs">
      <div class="card">
        <div class="cardhead"><div class="tile">▦</div><div><div class="cardtitle">CPU</div><div class="cardsub" id="cpuName">—</div></div></div>
        <div class="minis"><div class="mini"><div class="k">Temperature</div><div class="v" id="cpuTemp">—</div><div class="sub" id="cpuTempSub"></div></div><div class="mini"><div class="k">Load</div><div class="v" id="cpuLoad">—</div><div class="sub" id="cpuLoadSub"></div></div><div class="mini"><div class="k">Power</div><div class="v" id="cpuPower">—</div><div class="sub" id="cpuPowerSub"></div></div><div class="mini"><div class="k">RAM</div><div class="v" id="cpuRam">—</div><div class="sub" id="cpuRamSub"></div></div></div>
      </div>
      <div class="card">
        <div class="cardhead"><div class="tile">▤</div><div><div class="cardtitle">GPU</div><div class="cardsub" id="gpuName">—</div></div></div>
        <div class="minis"><div class="mini"><div class="k">Temperature</div><div class="v" id="gpuTemp">—</div><div class="sub" id="gpuTempSub"></div></div><div class="mini"><div class="k">Load</div><div class="v" id="gpuLoad">—</div><div class="sub" id="gpuLoadSub"></div></div><div class="mini"><div class="k">Power</div><div class="v" id="gpuPower">—</div><div class="sub" id="gpuPowerSub"></div></div><div class="mini"><div class="k">VRAM</div><div class="v" id="gpuVram">—</div><div class="sub" id="gpuVramSub"></div></div></div>
      </div>
    </div>
    <div class="card">
      <div class="cardhead"><div class="tile">✻</div><div><div class="cardtitle">Fans right now</div><div class="cardsub">every fan with its live speed</div></div></div>
      <div class="fangrid" id="fanGrid"></div>
    </div>
    <div id="dashWarnings"></div>
  </section>

  <!-- ============ COOLING ============ -->
  <section class="page" id="page-cooling">
      <div class="card">
        <div class="cardhead"><div class="tile">✻</div><div><div class="cardtitle">Fan control</div><div class="cardsub" id="fanSub">every fan in the system</div></div>
          <div class="badge" id="fanBadge"><i></i><span>…</span></div></div>
        <div class="ctl" id="sourceRow"><label>Follows</label><div class="segbar" id="sourceChips" role="group" aria-label="Follows"></div><span class="readout" id="curveReadout"></span></div>
        <div class="coolline" id="coolTemps">—</div>
        <div class="fanline" id="fanLine"></div>
      </div>
    <div class="card" id="curveCard">
      <div class="cardhead"><div class="tile">〜</div><div><div class="cardtitle">Fan curve</div><div class="cardsub" id="curveSub"></div></div>
        <button class="btn" id="curveReset" style="margin-left:auto;align-self:flex-start">↺ Reset</button></div>
      <svg id="curveSvg" aria-label="Fan curve: temperature to fan duty"></svg>
      <div class="note">Below the first point the fans hold its duty, above the second they hold that one; both points at one duty keep the fans at that speed. If the temperature can't be read, every fan goes to 100%.</div>
    </div>
  </section>

  <!-- ============ LIGHTING ============ -->
  <section class="page" id="page-lighting">
    <div class="card">
      <div class="cardhead"><div class="tile">◈</div><div><div class="cardtitle">Lighting</div><div class="cardsub">applies to every LED this machine drives</div></div></div>
      <div class="row"><label>Enabled</label>
        <span class="toggle"><input type="checkbox" id="rgbOn"><span class="tk"></span></span>
        <span class="val" id="rgbOnEcho"></span></div>
      <div class="row"><label for="effectSel">Effect</label><select class="effsel" id="effectSel" aria-label="Effect"></select></div>
      <div class="row" id="colourRow"><label>Colour</label>
        <input type="hidden" id="rgbColor" value="#000000"><!-- palette only: no free colour picker (ColorPalette) -->
        <div class="swatches" id="swatches"></div></div>
      <div class="row" id="speedRow"><label for="rgbSpeed">Speed</label>
        <input type="range" class="gslider" id="rgbSpeed" min="1" max="5" step="1" style="max-width:300px"><span class="pct" id="rgbSpeedVal">—</span></div>
      <div class="row"><label for="rgbBright">Brightness</label>
        <input type="range" id="rgbBright" min="0" max="100" step="5"><span class="val" id="rgbBrightVal">—</span></div>
      <div class="row"><label>Preview</label><div class="preview" id="rgbPreview"></div><span class="val mono" id="rgbHex"></span></div>
      <div class="note">Every effect runs on every lighting device this machine drives (the same effects and speeds as the Windows app).</div>
    </div>
    <div class="card">
      <div class="cardhead"><div class="tile">▣</div><div><div class="cardtitle">GPU RGB (ENE)</div><div class="cardsub">Graphics card lighting</div></div></div>
      <div class="note">On Linux, some graphics drivers don't give access to the card's lighting controller. The card then keeps the
      last effect saved in its own memory, and DeviceMaster can't change it from here.</div>
    </div>
  </section>

  <!-- ============ DEVICES ============ -->
  <section class="page" id="page-devices">
    <div class="dashstatus"><span id="devCount2">…</span>, every fan this machine reports</div>
    <div class="card">
      <table class="blocks" id="devTable"><thead><tr><th data-k="hub"><button>Hub</button></th><th data-k="channel"><button>Channel</button></th><th data-k="name"><button>Device</button></th><th class="num" data-k="rpm"><button>RPM</button></th><th class="num"><span class="hd">Duty (%)</span></th><th><span class="hd">Type</span></th></tr></thead>
      <tbody id="devices2"></tbody></table>
    </div>
  </section>

</main>
<script>
""" + WebTheme.Script + """
const $ = id => document.getElementById(id);
/* escape device/agent-reported strings before they go into innerHTML: a tampered agent status or a
   malicious device name would otherwise inject script into the hub's authenticated origin (#144). */
const esc = s => String(s ?? "").replace(/[&<>"]/g, c => ({"&":"&amp;","<":"&lt;",">":"&gt;",'"':"&quot;"})[c]);
const f = (n,d=1) => n == null ? "—" : (Math.round(n*Math.pow(10,d))/Math.pow(10,d)).toString();
let cfg = null;

/* ---- nav ---- */
document.querySelectorAll(".navbtn").forEach(b => b.onclick = () => {
  document.querySelectorAll(".navbtn").forEach(x => x.classList.remove("active"));
  document.querySelectorAll(".page").forEach(x => x.classList.remove("active"));
  b.classList.add("active");
  $("page-" + b.dataset.page).classList.add("active");
  if (b.dataset.page === "cooling") drawCurve();
});


/* ---- config load / apply ---- */
/* config.json stores enums by name ("Curve"); the controls work in numbers */
/* CurveSource numbers start at 1 (0 was the removed coolant source) */
const EFFECTS = /*EFFECTS*/[]; // [name, label] for every RgbEffect in enum order, filled from Core when served (#214)
const ENUMS = { RgbEffect:EFFECTS.map(e => e[0]), Mode:["Off",null,"Curve"], Source:[null,"Cpu","Gpu","Hottest"] };
function normalize(c){
  for (const [k, names] of Object.entries(ENUMS)) if (typeof c.Control[k] === "string") c.Control[k] = Math.max(0, names.indexOf(c.Control[k]));
  return c;
}
const SOURCES = [["CPU",1],["GPU",2],["CPU/GPU",3]];
const sourceLabel = n => ({Cpu:"CPU",Gpu:"GPU",Hottest:"CPU/GPU"})[n] || n;
const hx = h => ("0"+h.toString(16)).slice(-2);
function initControls(){
  syncControls();
}
/* Re-sync every control from the authoritative config (fetched on a timer), without
   stomping anything the user is focused on / dragging. */
function syncControls(){
  if (!cfg) return;
  const c = cfg.Control;
  const busy = id => document.activeElement === $(id) || $(id)._drag;

  renderFanMode();
  if (!busy("rgbOn")) $("rgbOn").checked = c.RgbEnabled;
  if (!busy("blackout")) $("blackout").checked = !!c.BlackoutActive;
  if (!busy("rgbColor")) $("rgbColor").value = "#"+hx(c.RgbR)+hx(c.RgbG)+hx(c.RgbB);
  if (!busy("rgbSpeed")) { $("rgbSpeed").value = c.RgbSpeed || 3; paintSlider($("rgbSpeed")); }
  renderEffect();
  markSwatch();
  if (!busy("rgbBright")) { $("rgbBright").value = c.RgbBrightness; $("rgbBrightVal").textContent = c.RgbBrightness + " %"; }

  updateRgbPreview();

}
["rgbBright"].forEach(id => {
  const el = $(id);
  el.addEventListener("pointerdown", () => el._drag = true);
  window.addEventListener("pointerup", () => el._drag = false);
});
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
function apply(patch){
  if (!cfg) return Promise.resolve(false);
  // one POST per user action (sliders fire on release, colours are a single batched patch) —
  // no debounce: a dropped POST would leave the UI showing a value the server never got
  return opWrite("config.json", { method:"POST", headers:{"Content-Type":"application/json"}, body: JSON.stringify(patch) })
    .then(r => r.json().catch(() => ({ error: `the machine answered ${r.status}` }))).then(j => {
      if (!j.ok) throw new Error(j.error || "rejected");
      // re-sync the local copy from the server's CLAMPED values (rgbBrightness=150 -> 100 etc.),
      // so the controls reflect what the machine actually runs
      const c = cfg.Control;
      (j.applied||[]).forEach(a => {
        const i = a.indexOf("="), k = a.slice(0, i), v = a.slice(i + 1);
        switch (k) {
          case "mode": c.Mode = +v; break;
          case "curvePoints": pullConfig(); break;
          case "source": pullConfig(); break; // switching source swaps the curve too
          case "rgbEnabled": c.RgbEnabled = v === "True"; break;
          case "blackout": pullConfig(); break; // blackout rewrites several fields — take them all from the server
          case "rgbR": c.RgbR = +v; break;
          case "rgbG": c.RgbG = +v; break;
          case "rgbB": c.RgbB = +v; break;
          case "rgbBrightness": c.RgbBrightness = +v; break;
          case "rgbEffect": c.RgbEffect = +v; if (+v >= 1) c.RgbOff = false; break;
          case "rgbSpeed": c.RgbSpeed = +v; break;
        }
      });
      syncControls();
      const parts = (j.applied||[]).map(a => a.replace("="," = "));
      dmBanner("save", null);
      dmToast(parts.length ? "Applied: " + parts.join(", ") : "No change");
      return true;
    })
    .catch(e => { // design guide: an error isn't a toast; it stays, says what to do and offers Try again
      dmBanner("save", { rank: 1, text: `Not changed: ${e.message === "Failed to fetch" ? "this machine isn't answering" : e.message}. The controls show what it runs now.`,
        fix: () => apply(patch) });
      pullConfig();
      return false;
    });
}

/* ---- controls wiring (fires on release / selection, not on every drag tick) ---- */
$("curveReset").onclick = () => apply({curvePoints: DEFAULT_CURVE});
$("rgbOn").onchange = e => apply({rgbEnabled: e.target.checked});
$("blackout").onchange = e => apply({blackout: e.target.checked});
$("rgbColor").onchange = e => { const v = e.target.value;
  apply({rgbEffect: 0, rgbR: parseInt(v.slice(1,3),16), rgbG: parseInt(v.slice(3,5),16), rgbB: parseInt(v.slice(5,7),16)}); };
$("rgbSpeed").onchange = e => apply({rgbSpeed: +e.target.value});
$("rgbSpeed").oninput  = e => { $("rgbSpeedVal").textContent = SPEED_NAMES[+e.target.value]; paintSlider(e.target); };
$("rgbBright").onchange = e => apply({rgbBrightness: +e.target.value});
$("rgbBright").oninput  = e => $("rgbBrightVal").textContent = e.target.value + " %";

/* ---- swatches ---- */
const SWATCHES = /*PALETTE*/[]; // filled from Core ColorPalette when served: one colour list everywhere
function markSwatch(){ // tick + ring on the colour that's running (static colour only)
  if (!cfg) return;
  const c = cfg.Control, cur = !c.RgbOff && c.RgbEffect === 0 ? hx(c.RgbR)+hx(c.RgbG)+hx(c.RgbB) : "";
  [...$("swatches").children].forEach(d => { const on = d.dataset.hex === cur; d.classList.toggle("sel", on); d.textContent = on ? "✓" : ""; });
}
SWATCHES.forEach(([hex,name,ink]) => {
  const d = document.createElement("div");
  d.className = "swatch"; d.style.background = "#"+hex; d.style.color = "#"+ink; d.title = name; d.dataset.hex = hex;
  d.onclick = () => { $("rgbColor").value = "#"+hex;
    apply({rgbEffect: 0, rgbR: parseInt(hex.slice(0,2),16), rgbG: parseInt(hex.slice(2,4),16), rgbB: parseInt(hex.slice(4,6),16)}); };
  $("swatches").appendChild(d);
});
/* ---- effect: Static (colour + swatches) or a moving effect (speed), picked from a dropdown — same as the Windows Lighting card ---- */
const SPEED_NAMES = ["", "Slowest", "Slow", "Medium", "Fast", "Fastest"];
const CYCLE_SECONDS = [0, 20, 12, 7, 4, 2]; // RainbowEffect.CycleSeconds
function renderEffect(){
  if (!cfg) return;
  const c = cfg.Control, rainbow = (c.RgbEffect || 0) > 0, sel = $("effectSel"); // any moving effect
  if (!sel.options.length) {
    EFFECTS.forEach(([, label], i) => sel.add(new Option(label, i)));
    // a pick from the opened list or Enter applies at once; arrow keys on the closed list wait until they stop (#214)
    let pointer = false, timer = 0;
    const go = () => { clearTimeout(timer); pointer = false; apply({rgbEffect: +sel.value}); };
    sel.onpointerdown = () => pointer = true;
    sel.onblur = () => pointer = false;
    sel.onkeydown = e => { if (e.key === "Enter") go(); else pointer = false; };
    sel.onchange = () => { clearTimeout(timer); if (pointer) go(); else timer = setTimeout(go, 600); };
  }
  if (document.activeElement !== sel) sel.value = c.RgbEffect || 0; // never under an open list
  $("speedRow").style.display = rainbow ? "" : "none";
  $("colourRow").style.opacity = rainbow ? .45 : 1;
  $("rgbSpeedVal").textContent = SPEED_NAMES[c.RgbSpeed || 3];
  EFFECTS.forEach(([name], i) => i && $("rgbPreview").classList.toggle(name.toLowerCase(), c.RgbEffect === i && !c.RgbOff));
  $("rgbPreview").style.setProperty("--rbs", CYCLE_SECONDS[c.RgbSpeed || 3] + "s");
}
function updateRgbPreview(){
  if (cfg && cfg.Control.RgbEffect >= 1 && !cfg.Control.RgbOff) { $("rgbPreview").style.background = ""; $("rgbHex").textContent = (EFFECTS[cfg.Control.RgbEffect] || ["", "Effect"])[1]; return; }
  const v = $("rgbColor").value, b = $("rgbBright").value/100;
  const r = Math.round(parseInt(v.slice(1,3),16)*b), g = Math.round(parseInt(v.slice(3,5),16)*b), bl = Math.round(parseInt(v.slice(5,7),16)*b);
  $("rgbPreview").style.background = `rgb(${r},${g},${bl})`;
  $("rgbHex").textContent = v.toUpperCase();
}
$("rgbColor").oninput = updateRgbPreview; $("rgbBright").oninput = updateRgbPreview;

/* ---- live refresh ---- */
/* the fan table sorts by a click on a heading, fastest fans first until then (design guide: largest first) */
let devSort = { k: "rpm", desc: true }, lastStatus = null;
const devKeys = { hub: d => d.HubSerial || "", channel: d => d.Channel, name: d => d.Name || "", rpm: d => d.Rpm }; // duty and type are the same on every row: not sortable
function sortedDevices(ds){
  const key = devKeys[devSort.k] || devKeys.rpm, dir = devSort.desc ? -1 : 1;
  return [...ds].sort((a, b) => {
    const x = key(a), y = key(b);
    if (x == null || y == null) return x == null ? (y == null ? 0 : 1) : -1; // unknown last either way
    return (typeof x === "number" ? x - y : String(x).localeCompare(String(y), undefined, { numeric:true })) * dir;
  });
}
function paintDevSort(){
  document.querySelectorAll("#devTable th[data-k]").forEach(th => {
    const on = th.dataset.k === devSort.k, b = th.querySelector("button");
    th.setAttribute("aria-sort", on ? (devSort.desc ? "descending" : "ascending") : "none");
    b.querySelector(".arrow")?.remove();
    if (on) b.insertAdjacentHTML(th.classList.contains("num") ? "afterbegin" : "beforeend", `<span class="arrow" aria-hidden="true">${devSort.desc ? "▼" : "▲"}</span>`);
  });
}
document.querySelectorAll("#devTable th button").forEach(b => b.onclick = () => {
  const k = b.parentElement.dataset.k;
  devSort = devSort.k === k ? { k, desc: !devSort.desc } : { k, desc: k === "rpm" };
  paintDevSort();
  if (lastStatus) $("devices2").innerHTML = deviceRows(lastStatus, true);
});
paintDevSort();
function deviceRows(s, withDuty){
  return sortedDevices(s.Devices||[]).map(d => {
    const type = "fan";
    const duty = withDuty && s.Mode !== 0 ? String(s.TargetDutyPercent) : "";
    return `<tr><td class="dim rest" data-k="Hub">${esc((d.HubSerial||"").slice(0,8))}…</td><td class="rest" data-k="Channel">${esc(d.Channel)}</td><td class="lead">${esc(d.Name||"—")}</td>
      <td class="num main">${d.Rpm == null ? "—" : `${d.Rpm}<span class="unit-sm"> RPM</span>`}</td>
      ${withDuty ? `<td class="dim num rest" data-k="Duty (%)">${duty}</td>` : ""}
      <td class="rest" data-k="Type"><span class="pill ${type}">${type}</span></td></tr>`;
  }).join("");
}
function deviceCounts(s){
  const ds = s.Devices||[];
  const fans = ds.length;
  return `${fans} fan${fans===1?"":"s"}`;
}
function paintSlider(el){ const min=+el.min, max=+el.max; el.style.setProperty("--pct", ((el.value-min)/(max-min)*100) + "%"); }
function chips(host, labels, selected, onPick){
  host.innerHTML = "";
  labels.forEach((l, i) => { const b = document.createElement("button"); b.className = i === selected ? "on" : "";
    b.textContent = l; b.onclick = () => onPick(i); host.appendChild(b); });
}
function renderFanMode(){
  const c = cfg.Control, curve = c.Mode === 2, src = SOURCES.find(x => x[1] === c.Source) || SOURCES[2];
  chips($("sourceChips"), SOURCES.map(x => x[0]), SOURCES.indexOf(src), i => apply({source: SOURCES[i][1]}));
  $("fanSub").textContent = curve ? `curve on ${src[0]} · every fan in the system` : "control off · devices follow their own curves";
  $("curveSub").textContent = `${c.Source === 3 ? "Hotter of CPU and GPU" : src[0]} temperature → fan duty · drag a point to change it`;
  $("curveCard").className = "card" + (curve ? "" : " idle");
  $("rgbOnEcho").textContent = c.RgbEnabled ? "on" : "off";
  if (!curveDrag) drawCurve();
}

/* ---- fan curve editor: same graph and rules as the desktop CurveEditor ---- */
/* two points on one 20–100 °C axis for every source — same as Core CurveRules */
const DEFAULT_CURVE = [[40,30],[85,100]];
const CURVE_MIN = 20, CURVE_MAX = 100;
/* an older config may still hold 4–5 points: like CurveRules, keep the first and last */
/* Number(): the points go into the SVG markup, so only numbers may reach it, whatever config.json holds (#241) */
const twoPoints = c => { const p = (c.CurvePoints||[]).map(x => [Number(x.TemperatureC), Number(x.DutyPercent)]); return p.length > 2 ? [p[0], p[p.length-1]] : p; };
function curveDuty(pts, t){ // FanCurve.EvaluateDuty: flat outside the points, straight line between
  if (!pts.length) return null;
  if (t <= pts[0][0]) return pts[0][1];
  for (let i = 1; i < pts.length; i++) if (t <= pts[i][0]) {
    const [t0, d0] = pts[i-1], [t1, d1] = pts[i];
    return t1 <= t0 ? d1 : Math.round(d0 + (t - t0) / (t1 - t0) * (d1 - d0));
  }
  return pts[pts.length-1][1];
}
let curveDrag = null, curvePts = null, liveCurve = null;
function drawCurve(){
  if (!cfg) return;
  const svg = $("curveSvg"), W = svg.clientWidth || 900, H = 340, L = 44, R = 24, T = 14, B = 28;
  const lo = CURVE_MIN, hi = CURVE_MAX;
  if (!curveDrag) curvePts = twoPoints(cfg.Control);
  const pw = W - L - R, ph = H - T - B, X = t => L + (t - lo) / (hi - lo) * pw, Y = d => T + (1 - d / 100) * ph;
  svg.setAttribute("viewBox", `0 0 ${W} ${H}`);
  let g = `<defs><linearGradient id="cg" x1="0" x2="1"><stop offset="0" stop-color="#22D3EE"/><stop offset="1" stop-color="#A855F7"/></linearGradient></defs>`;
  // grid (design guide): five duty lines, every 25%, and temperature labels without lines; as the Windows app draws it
  for (let d = 0; d <= 100; d += 25) g += `<line x1="${L}" x2="${L+pw}" y1="${Y(d)}" y2="${Y(d)}" stroke="var(--line)"/><text x="${L-6}" y="${Y(d)+4}" fill="var(--dim)" font-size="12" text-anchor="end">${d}%</text>`;
  const step = 10;
  for (let t = Math.ceil(lo/step)*step; t <= hi; t += step) g += `<text x="${X(t)}" y="${T+ph+18}" fill="var(--dim)" font-size="12" text-anchor="middle">${t}°</text>`;
  if (curvePts.length) {
    const line = [[L, Y(curvePts[0][1])], ...curvePts.map(p => [X(p[0]), Y(p[1])]), [L+pw, Y(curvePts[curvePts.length-1][1])]];
    const pts = line.map(p => p.join(",")).join(" ");
    g += `<polygon points="${pts} ${L+pw},${Y(0)} ${L},${Y(0)}" fill="url(#cg)" opacity=".12"/><polyline points="${pts}" fill="none" stroke="url(#cg)" stroke-width="2.5" stroke-linejoin="round"/>`;
  }
  if (liveCurve && !curveDrag) {
    const x = X(Math.min(hi, Math.max(lo, liveCurve[0])));
    g += `<line x1="${x}" x2="${x}" y1="${T}" y2="${T+ph}" stroke="var(--accent)" stroke-dasharray="3 3"/><circle cx="${x}" cy="${Y(liveCurve[1])}" r="5" fill="var(--accent)"/>`
       + `<text x="${Math.min(x+8, L+pw-120)}" y="${T+12}" fill="var(--accent)" font-size="12">now ${liveCurve[0].toFixed(1)}° → ${liveCurve[1]}%</text>`;
  }
  curvePts.forEach((p, i) => {
    g += `<circle class="h" data-i="${i}" cx="${X(p[0])}" cy="${Y(p[1])}" r="8" fill="var(--card)" stroke="var(--accent)" stroke-width="3"><title>${esc(p[0])} °C → ${esc(p[1])}%</title></circle>`;
    if (curveDrag && curveDrag.i === i) g += `<text x="${X(p[0])}" y="${Y(p[1])-16}" fill="var(--text)" font-size="11" text-anchor="middle">${esc(p[0])}° → ${esc(p[1])}%</text>`;
  });
  svg.innerHTML = g;
  svg._map = { X, Y, lo, hi, L, T, pw, ph };
}
$("curveSvg").addEventListener("pointerdown", e => {
  const h = e.target.closest(".h"); if (!h) return;
  curveDrag = { i: +h.dataset.i }; $("curveSvg").setPointerCapture(e.pointerId); e.preventDefault();
});
$("curveSvg").addEventListener("pointermove", e => {
  if (!curveDrag) return;
  const svg = $("curveSvg"), m = svg._map, r = svg.getBoundingClientRect(), sx = (svg.viewBox.baseVal.width || r.width) / r.width;
  const x = (e.clientX - r.left) * sx, y = (e.clientY - r.top) * sx, i = curveDrag.i;
  const minT = i > 0 ? curvePts[i-1][0] + 1 : m.lo, maxT = i < curvePts.length - 1 ? curvePts[i+1][0] - 1 : m.hi;
  const t = Math.min(Math.max(minT, maxT), Math.max(minT, Math.round(m.lo + (x - m.L) / m.pw * (m.hi - m.lo))));
  const d = Math.min(100, Math.max(0, Math.round((1 - (y - m.T) / m.ph) * 20) * 5));
  curvePts[i] = [t, d]; drawCurve();
});
const endCurveDrag = () => { if (!curveDrag) return; curveDrag = null; apply({curvePoints: curvePts}); };
$("curveSvg").addEventListener("pointerup", endCurveDrag);
$("curveSvg").addEventListener("pointercancel", endCurveDrag);
window.addEventListener("resize", () => { if (!curveDrag) drawCurve(); });
let lastSeen = 0;
function tick(){
  return fetch("status.json").then(r => r.json()).then(s => {
    lastSeen = Date.now(); dmBanner("offline", null);
    if (s.Capabilities) $("asideBuild").textContent = [s.Capabilities.MachineName, s.Capabilities.Platform, s.Version ? "v" + s.Version.split("+")[0].split(".")[0] : ""].filter(Boolean).join(" · ").toLowerCase();
    $("dot").className = "dot " + (s.Running ? "ok" : "bad");
    $("foot").textContent = s.Running ? "loop running" : "loop down";
    const devs = s.Devices||[];
    const fans = devs;
    const deg = (v, d) => v == null ? "—" : v.toFixed(d) + "°";
    if (!s.Running) { $("dashStatus").textContent = "Control off — devices follow their own hardware/firmware curves."; }
    else $("dashStatus").textContent = s.FailsafeActive ? `${s.SourceName} unavailable: failsafe, all fans at 100%`
      : s.Mode === 2 ? `Curve on ${sourceLabel(s.SourceName)} → fans ${s.TargetDutyPercent}%`
      : "Control off — devices follow their own hardware/firmware curves.";
    $("dashStatus").className = "dashstatus" + (s.FailsafeActive ? " warn" : "");

    $("fans").textContent = `${fans.filter(x => x.Rpm != null).length}/${fans.length}`;
    const silent = fans.filter(x => x.Rpm == null).length;
    $("fansSub").textContent = silent ? `${silent} without rpm` : "all reporting";
    $("duty").textContent = s.TargetDutyPercent + "%";
    $("dutySub").textContent = s.Mode === 2 ? "from curve" : "";
    const family = f => ({"corsair-link":"Corsair","motherboard":"Motherboard","lian-li":"Lian Li"})[f] || f;
    $("fanGrid").innerHTML = fans.map(x => `<div class="fanpill"><span class="n">${esc(family(x.Family))} · ${esc(x.Name||"fan")}</span>`
      + `<span class="r${x.Rpm == null ? " none" : ""}">${x.Rpm == null ? "no rpm" : x.Rpm + " rpm"}</span></div>`).join("");
    $("dashWarnings").innerHTML = (s.Warnings||[]).filter(w => !String(w).includes("LED registry"))
      .map(w => `<div class="dashwarn">⚠&nbsp; ${String(w).replace(/</g,"&lt;")}</div>`).join("")
      + (s.Notes||[]).map(n => `<div style="color:var(--dim);font-size:12.5px;margin-top:6px">ℹ&nbsp; ${String(n).replace(/</g,"&lt;")}</div>`).join(""); // settled facts, not warnings
    // CPU and GPU sections: same figures and formatting as UpdateProcessorSections() on the desktop
    const pct = v => v == null ? "—" : Math.round(v) + "%", watts = v => v == null ? "—" : Math.round(v) + " W",
          gb = v => v == null ? "—" : v.toFixed(1) + " GB";
    $("cpuName").textContent = s.CpuName || "processor";
    $("cpuTemp").textContent = deg(s.CpuTemperatureC, 0); $("cpuTempSub").textContent = "package";
    $("cpuLoad").textContent = pct(s.CpuLoadPercent);     $("cpuLoadSub").textContent = "all cores";
    $("cpuPower").textContent = watts(s.CpuPowerW);       $("cpuPowerSub").textContent = "package";
    $("cpuRam").textContent = gb(s.RamUsedGb);            $("cpuRamSub").textContent = s.RamTotalGb != null ? `of ${Math.round(s.RamTotalGb)} GB` : "in use";
    $("gpuName").textContent = s.GpuName || "graphics card";
    $("gpuTemp").textContent = deg(s.GpuTemperatureC, 0); $("gpuTempSub").textContent = "core";
    $("gpuLoad").textContent = pct(s.GpuLoadPercent);     $("gpuLoadSub").textContent = "utilization";
    $("gpuPower").textContent = watts(s.GpuPowerW);       $("gpuPowerSub").textContent = "board";
    $("gpuVram").textContent = gb(s.VramUsedGb);          $("gpuVramSub").textContent = s.VramTotalGb != null ? `of ${Math.round(s.VramTotalGb)} GB` : "in use";
    // Cooling page: same lines as the desktop Fan Control card
    const badge = (id, text, cls) => { $(id).className = "badge " + cls; $(id).lastChild.textContent = text; };
    const state = !s.Running ? ["Off",""] : s.FailsafeActive ? ["Failsafe","bad"] : ["Running","ok"];
    badge("fanBadge", state[0], state[1]);
    $("coolTemps").textContent = s.FailsafeActive ? `${sourceLabel(s.SourceName)} unavailable — all fans at 100%`
      : `CPU ${deg(s.CpuTemperatureC,0).replace("°"," °C")}   ·   GPU ${deg(s.GpuTemperatureC,0).replace("°"," °C")}`;
    $("coolTemps").className = "coolline" + (s.FailsafeActive ? " warn" : "");
    const reporting = fans.filter(x => x.Rpm != null).length;
    $("fanLine").textContent = `${reporting}/${fans.length} fan devices reporting`;
    $("fanLine").className = "fanline" + (reporting === fans.length ? " ok" : "");
    $("curveReadout").textContent = s.Mode === 2 && s.SourceTemperatureC != null ? `${s.SourceTemperatureC.toFixed(1)} °C → ${s.TargetDutyPercent}%` : "";
    // the "now" marker: where the curve puts (or, with control off, would put) the fans right now
    const srcTemp = cfg ? (cfg.Control.Source === 3 ? (s.SourceTemperatureC ?? ((s.CpuTemperatureC ?? s.GpuTemperatureC) == null ? null : Math.max(s.CpuTemperatureC ?? 0, s.GpuTemperatureC ?? 0))) : [null, s.CpuTemperatureC, s.GpuTemperatureC][cfg.Control.Source]) : null;
    const srcDuty = s.Mode === 2 ? s.TargetDutyPercent
      : srcTemp != null && cfg ? curveDuty(twoPoints(cfg.Control), srcTemp) : null;
    liveCurve = !s.FailsafeActive && srcTemp != null && srcDuty != null ? [srcTemp, srcDuty] : null;
    if (!curveDrag && $("page-cooling").classList.contains("active")) drawCurve();

    $("devCount2").textContent = deviceCounts(s);
    lastStatus = s;
    $("devices2").innerHTML = deviceRows(s, true);
    return true;
  }).catch(() => { $("dot").className = "dot bad"; $("foot").textContent = "dashboard offline";
    // design guide, offline: the last data stays, with the time it is from
    dmBanner("offline", { rank: 2, text: lastSeen ? `This machine isn't answering. Showing what it reported at ${new Date(lastSeen).toLocaleTimeString([], {hour:"numeric", minute:"2-digit"})}.`
      : "This machine isn't answering yet.", fix: tick });
    return false; });
}
tick(); setInterval(tick, 2000);
const pullConfig = () => fetch("config.json").then(r => r.json()).then(c => { cfg = normalize(c); syncControls(); }).catch(() => {});
pullConfig(); setInterval(pullConfig, 5000);
fetch("config.json").then(r => r.json()).then(c => { cfg = normalize(c); initControls(); }).catch(() => {});
/* served by the fleet hub at /m/<server>/: link back to the Servers overview, name the tab */
if (location.pathname.startsWith("/m/")) { document.getElementById("fleetBack").style.display = "flex"; document.title = decodeURIComponent(location.pathname.split("/")[2]) + " · DeviceMaster";
  // opened from the wall display (?kiosk=1, #200): back goes to /display, and it drifts back there after two idle minutes
  if (new URLSearchParams(location.search).has("kiosk")) { document.getElementById("fleetBack").href = "/display"; let touched = Date.now();
    ["pointerdown","keydown"].forEach(e => document.addEventListener(e, () => touched = Date.now(), true));
    setInterval(() => { if (Date.now() - touched > 120000) location.href = "/display"; }, 5000); } }
</script>
</body>
</html>
""";
}
