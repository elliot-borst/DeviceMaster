namespace DeviceMaster.Hub;

/// <summary>
/// The fleet dashboard (#200): ONE single-page view of every server for the phone, the wall display
/// (<c>/display</c>, kiosk look) and the Windows app. The main view never scrolls: one top row (a fleet status
/// dot, the fleet lighting dropdown with Blackout in it, Cooling / Lighting / Screens buttons) and one tile per
/// machine (its name line with uptime and OS, update buttons beside the power button; CPU, RAM, GPU, VRAM and fans
/// across it; its own disks, #227, #231), laid out from the viewport and the number of machines. Everything else is a click away on hash routes of the same page:
/// <c>#m/{name}</c> (a machine's drill-down), <c>#cooling</c>, <c>#lighting</c> and <c>#status</c> (self-heal,
/// OS updates, wall displays, audit); the Screens button opens the fleet Screens page (<c>/screens</c>, #202).
/// Every value from machine data goes through <c>esc</c> (#153).
/// </summary>
public static class HubDashboardPage
{
    public const string Html = """
<!doctype html>
<html lang="en">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1, viewport-fit=cover">
"""+WebIcon.Head+"""
<meta name="theme-color" content="#0B0E16" media="(prefers-color-scheme: dark)">
<meta name="theme-color" content="#E9EDF7" media="(prefers-color-scheme: light)">
<title>DeviceMaster</title>
<link rel="icon" href="data:image/svg+xml,%3Csvg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 64 64'%3E%3Cdefs%3E%3ClinearGradient id='g' x1='0' y1='1' x2='1' y2='0'%3E%3Cstop offset='0' stop-color='%2322D3EE'/%3E%3Cstop offset='1' stop-color='%23A855F7'/%3E%3C/linearGradient%3E%3CclipPath id='d'%3E%3Cpath d='M11.5 12H32.50A20.0 20.0 0 0 1 32.50 52H11.5Z'/%3E%3C/clipPath%3E%3C/defs%3E%3Crect x='2' y='2' width='60' height='60' rx='14' fill='url(%23g)'/%3E%3Cg clip-path='url(%23d)' fill='%230A1228'%3E%3Crect x='11.50' y='12' width='8.00' height='40' rx='2.40'/%3E%3Crect x='22.50' y='12' width='8.00' height='40' rx='2.40'/%3E%3Crect x='33.50' y='12' width='8.00' height='40' rx='2.40'/%3E%3Crect x='44.50' y='12' width='8.00' height='40' rx='2.40'/%3E%3C/g%3E%3C/svg%3E">
<style>
""" + WebTheme.Css + """
:root { --gap:clamp(6px,1.2vmin,16px); --pad:clamp(8px,1.6vmin,22px); --ui:clamp(13px,calc(1.2vmin + 6px),19px);
  --bad-edge:color-mix(in srgb,var(--bad) 45%,var(--card)); --bad-fill:color-mix(in srgb,var(--bad) 14%,var(--card));
  --warn-edge:color-mix(in srgb,var(--warn) 45%,var(--card)); --good-edge:color-mix(in srgb,var(--good) 45%,var(--card));
  --frozen-edge:color-mix(in srgb,var(--frozen) 50%,var(--card)); }
* { box-sizing:border-box; margin:0; }
html { background:var(--bg); }
body { color:var(--text); font:var(--ui)/1.35 var(--font); -webkit-tap-highlight-color:transparent; }
button { font:inherit; color:inherit; cursor:pointer; }
button:active { transform:scale(.97); }
#page { display:none; }
body.v-page #dash { display:none; } body.v-page #page { display:block; }
/* ---- the dashboard: fills the viewport, never scrolls ---- */
body.v-dash { height:100vh; height:100dvh; overflow:hidden; user-select:none; -webkit-user-select:none; }
#dash { height:100%; display:flex; flex-direction:column; gap:var(--gap); padding:var(--pad);
  padding-top:max(var(--pad), env(safe-area-inset-top)); padding-bottom:max(var(--pad), env(safe-area-inset-bottom));
  padding-left:max(var(--pad), env(safe-area-inset-left)); padding-right:max(var(--pad), env(safe-area-inset-right)); }
/* the top bar (#227): one row on a phone — fleet status dot, the effect dropdown (Blackout is one of its
   options), the current colour while the lights are on Colour, then Cooling / Lighting / Screens */
.top { display:flex; flex-wrap:wrap; align-items:center; gap:6px clamp(6px,1vw,16px); flex:none; }
.title { font-size:1.35em; font-weight:700; color:var(--accent); white-space:nowrap; }
.status { display:inline-flex; align-items:center; justify-content:center; gap:.45em; min-height:44px; min-width:44px; padding:0 .8em; border-radius:10px; background:var(--raised); border:1px solid var(--line2); font-weight:600; white-space:nowrap; }
.status.warn { border-color:var(--warn-edge); } .status.bad { border-color:var(--bad-edge); }
.status .warn { color:var(--warn); } .status .bad { color:var(--badtext); }
#fleetText:empty { display:none; }
.lights { display:flex; align-items:center; gap:6px; min-width:0; }
.nav { display:flex; gap:6px; margin-left:auto; }
.navb, .chip { min-height:44px; min-width:44px; padding:0 .9em; border-radius:10px; background:var(--raised); border:1px solid var(--line2); color:var(--dim);
  font-weight:600; white-space:nowrap; display:inline-flex; align-items:center; justify-content:center; gap:.4em; }
.navb { color:var(--text); }
.chip.on { background:var(--grad); color:var(--ongrad); border-color:transparent; }
/* the effect dropdown (#214): a native <select> (the iPhone's own picker), shaped like the chips */
select.effsel { appearance:none; -webkit-appearance:none; font:inherit; font-weight:600; cursor:pointer; padding-right:2.1em;
  background:url("data:image/svg+xml,%3Csvg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 12 8'%3E%3Cpath d='M1 1.5l5 5 5-5' fill='none' stroke='%237985AA' stroke-width='1.8' stroke-linecap='round' stroke-linejoin='round'/%3E%3C/svg%3E") no-repeat right .75em center/.75em, var(--raised); }
select.effsel.on { background:url("data:image/svg+xml,%3Csvg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 12 8'%3E%3Cpath d='M1 1.5l5 5 5-5' fill='none' stroke='%230A1228' stroke-width='1.8' stroke-linecap='round' stroke-linejoin='round'/%3E%3C/svg%3E") no-repeat right .75em center/.75em, var(--grad); color:var(--ongrad); }
select.effsel:focus-visible { outline:2px solid var(--accent); outline-offset:2px; }
select.effsel:focus { border-color:var(--accent); }
select.effsel option { background:var(--raised); color:var(--text); }
.seg select.effsel { min-height:44px; border-radius:10px; border:1px solid var(--line2); color:var(--text); padding-left:16px; font-size:14px;
  background:url("data:image/svg+xml,%3Csvg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 12 8'%3E%3Cpath d='M1 1.5l5 5 5-5' fill='none' stroke='%237985AA' stroke-width='1.8' stroke-linecap='round' stroke-linejoin='round'/%3E%3C/svg%3E") no-repeat right .75em center/.75em, var(--inset); }
.seg select.effsel.on { background:url("data:image/svg+xml,%3Csvg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 12 8'%3E%3Cpath d='M1 1.5l5 5 5-5' fill='none' stroke='%230A1228' stroke-width='1.8' stroke-linecap='round' stroke-linejoin='round'/%3E%3C/svg%3E") no-repeat right .75em center/.75em, var(--grad); border-color:transparent; color:var(--ongrad); }
.when { display:none; align-items:baseline; gap:.6em; white-space:nowrap; }
body.kiosk .when { display:flex; }
.clock { font-size:1.9em; font-weight:700; font-variant-numeric:tabular-nums; } .clock small { font-size:.5em; color:var(--dim); margin-left:.2em; }
.date { color:var(--dim); }
.sw { width:40px; height:40px; margin:2px; border-radius:10px; border:0; padding:0; display:inline-flex; align-items:center; justify-content:center; font-weight:900; font-size:20px; line-height:1; }
.sw.on { box-shadow:0 0 0 3px var(--bg), 0 0 0 5px var(--text); } /* selected: a tick + a white ring, visible on every colour */
/* the colour swatches only show when asked for (#227): a popover under the current-colour chip */
.swwrap { position:relative; flex:none; }
.colourbtn { padding:0; width:44px; }
.colourbtn i { width:22px; height:22px; border-radius:6px; display:inline-block; box-shadow:0 0 0 1px var(--line2) inset; }
.swpop { position:absolute; top:calc(100% + 6px); left:0; z-index:7; background:var(--raised); border:1px solid var(--line2); border-radius:8px; padding:8px;
  display:grid; grid-template-columns:repeat(3,44px); gap:6px; box-shadow:0 4px 16px rgba(0,0,0,.22); animation:dm-slide 200ms cubic-bezier(0,0,0,1); }
.swpop .sw { margin:0; width:44px; height:44px; }
.bri { display:none; align-items:center; gap:.4em; color:var(--dim); }
.bri input { width:9vw; accent-color:var(--accent); height:32px; } .bri b { min-width:3em; color:var(--text); font-weight:600; font-variant-numeric:tabular-nums; }
@media (max-width:699px) { /* a phone: the whole bar fits one row, even while the colour chip shows */
  .title, #fleetText { display:none; } .top, .nav, .lights { column-gap:5px; } .navb, .chip { padding:0 .5em; }
  .status { padding:0; min-width:36px; } .colourbtn { width:38px; min-width:38px; }
  .top select.effsel { padding-left:.55em; padding-right:1.5em; background-position:right .45em center, 0 0; min-width:0; } }
@media (min-width:2100px) { .bri { display:inline-flex; } }
.grid { flex:1; min-height:0; display:grid; gap:var(--gap); grid-template-columns:repeat(var(--cols,1),minmax(0,1fr)); grid-template-rows:repeat(var(--rows,1),minmax(0,1fr)); }
.empty { color:var(--faint); align-self:center; justify-self:center; }
/* ---- a machine tile: sized by the grid, its type sized by the tile (container units) ---- */
.tile { container:tile / size; background:var(--card); border:1px solid var(--line); border-radius:15px; min-width:0; min-height:0; overflow:hidden; cursor:pointer; }
/* hover and press (design guide): at once; faint text on the hovered tile turns secondary */
@media (hover:hover) { .tile:hover { background:var(--hover); --faint:var(--dim); } }
.tile:active { background:var(--pressed); --faint:var(--dim); }
.tile.bad { border-color:var(--bad-edge); box-shadow:0 0 0 1px var(--bad-edge) inset; } .tile.frozen { border-color:var(--frozen-edge); }
.tile.off .mx, .tile.frozen .mx, .tile.off .st, .tile.frozen .st { opacity:.4; }
/* #231: the name line on top, the numbers filling the middle, the disks a thin row at the bottom */
.in { height:100%; display:grid; grid-template-columns:minmax(0,1fr); grid-template-rows:auto minmax(0,1fr) auto; grid-template-areas:"hd" "mx" "st";
  row-gap:clamp(4px,2.5cqh,16px); padding:clamp(8px,min(3cqw,6cqh),24px); }
/* the name line: status dot, name, uptime and OS in small print, then the update buttons beside the power button (#227) */
.hd { grid-area:hd; display:flex; align-items:center; gap:clamp(6px,1.8cqw,14px); min-width:0; }
.nm { font-size:clamp(16px,min(5.6cqw,15cqh),38px); font-weight:700; white-space:nowrap; overflow:hidden; text-overflow:ellipsis; min-width:0; flex:0 1 auto; }
.meta { display:flex; flex-direction:column; justify-content:center; min-width:0; flex:0 20 auto; font-size:clamp(10px,min(2.9cqw,8cqh),17px); line-height:1.2; color:var(--faint); }
.meta > span { white-space:nowrap; overflow:hidden; text-overflow:ellipsis; }
.meta .bad { color:var(--badtext); font-weight:600; }
@container tile (min-width:600px) { .meta { flex-direction:row; gap:.45em; } .meta > span + span::before { content:"·"; margin-right:.45em; } }
.tl { margin-left:auto; display:flex; align-items:center; gap:6px; flex:none; }
.tl .chip { font-size:clamp(12px,3.4cqmin,18px); padding:0 .75em; flex:none; }
.chip.ok { color:var(--good); border-color:var(--good-edge); font-weight:700; }
/* the numbers (#231): one row of CPU, RAM, GPU, VRAM, fans across the tile; each a label, a big number, then
   a percentage beside its bar (load, memory in use, fan duty). A machine without a GPU has one wide GPU cell. */
.mx { grid-area:mx; align-self:center; align-self:safe center; display:grid; grid-template-columns:repeat(5,minmax(0,1fr)); grid-template-areas:"cpu ram gpu vram fan";
  gap:clamp(6px,2.5cqh,24px) clamp(6px,2.4cqw,32px); --mv:clamp(18px,min(8cqw,19cqh),120px); --mp:clamp(13px,min(4cqw,11cqh),56px); --mk:clamp(10px,min(2.6cqw,7.5cqh),20px); }
.mx.nogpu { grid-template-areas:"cpu ram gpu gpu fan"; }
.c-cpu { grid-area:cpu; } .c-ram { grid-area:ram; } .c-gpu { grid-area:gpu; } .c-vram { grid-area:vram; } .c-fan { grid-area:fan; }
.mc { min-width:0; }
.mk { font-size:var(--mk); font-weight:600; color:var(--faint); line-height:1.2; white-space:nowrap; overflow:hidden; text-overflow:ellipsis; }
.mv { font-size:var(--mv); font-weight:700; line-height:1.08; white-space:nowrap; font-variant-numeric:tabular-nums; }
.mv small { font-size:.42em; font-weight:600; color:var(--dim); margin-left:.1em; }
.mv .warn { color:var(--warn); } .mv .bad { color:var(--bad); } .mv .faint { color:var(--faint); }
.mp { display:flex; align-items:center; gap:.35em; min-height:1.2em; font-size:var(--mp); font-weight:700; line-height:1.2; white-space:nowrap; font-variant-numeric:tabular-nums; }
.mp b { flex:none; } .mp b small { font-size:.7em; margin-left:.05em; } .mp b.warn { color:var(--warn); } .mp b.bad { color:var(--badtext); }
.mp .bar { flex:1 1 auto; min-width:10px; height:clamp(4px,.32em,12px); margin:0; border:0; background:var(--line); }
.mp .none { font-size:.8em; font-weight:600; color:var(--faint); }
/* a taller tile (a 2 × 2 grid on a wide screen): CPU, GPU and fans on one row, RAM and VRAM under them */
@container tile (max-aspect-ratio: 11/5) and (min-height:240px) {
  .mx { grid-template-columns:repeat(6,minmax(0,1fr)); grid-template-areas:"cpu cpu gpu gpu fan fan" "ram ram ram vram vram vram";
    --mv:clamp(18px,min(9cqw,15cqh),150px); --mp:clamp(13px,min(4.4cqw,7cqh),64px); --mk:clamp(10px,min(2.3cqw,4.2cqh),22px); }
  .mx.nogpu { grid-template-areas:"cpu cpu gpu gpu fan fan" "ram ram ram ram ram ram"; }
}
/* a short tile (a small phone): smaller buttons and numbers so everything still fits */
@container tile (max-height:140px) {
  .in { padding:6px clamp(8px,3cqw,12px); row-gap:3px; }
  .pwr { width:38px; height:38px; } .tl .chip { min-height:38px; min-width:38px; }
  .mx { row-gap:3px; --mv:clamp(16px,min(8cqw,17cqh),40px); --mp:clamp(12px,min(4cqw,10cqh),20px); }
  .mp { line-height:1.1; }
}
/* a narrow tile (many machines on a phone): CPU, GPU and fans only */
@container tile (max-width:330px) {
  .mx, .mx.nogpu { grid-template-columns:repeat(3,minmax(0,1fr)); grid-template-areas:"cpu gpu fan"; --mv:clamp(16px,min(12cqw,19cqh),60px); --mp:clamp(12px,min(6cqw,11cqh),30px); }
  .c-ram, .c-vram, .meta, .badge { display:none; } /* the dot still shows a warning */
}
/* each machine's own disks (#227): a thin row at the bottom, used / total over a thin bar */
.st { grid-area:st; display:flex; gap:clamp(8px,3cqw,28px); min-width:0; }
.dk { flex:1 1 0; min-width:0; }
.dl { display:flex; gap:.5em; font-size:clamp(10px,min(2.4cqw,6.5cqh),16px); line-height:1.25; color:var(--dim); white-space:nowrap; font-variant-numeric:tabular-nums; }
.dl .dn { color:var(--faint); overflow:hidden; text-overflow:ellipsis; min-width:0; }
.dl .ds { margin-left:auto; flex:none; } .dl .ds.warn { color:var(--warn); } .dl .ds.bad { color:var(--badtext); }
.st .bar { height:clamp(3px,1cqmin,6px); margin-top:2px; border:0; background:var(--line); }
@container tile (max-height:100px) { .st { display:none; } } /* a sliver of a tile keeps the numbers */
.dot { width:clamp(10px,3cqmin,18px); height:clamp(10px,3cqmin,18px); border-radius:50%; background:var(--faint); flex:none; }
.dot.ok { background:var(--good); } .dot.warn { background:var(--warn); } .dot.bad { background:var(--bad); }
.dot.frozen { background:var(--frozen); }
.badge { font-size:clamp(11px,3.4cqmin,18px); font-weight:700; padding:.15em .6em; border-radius:10px; border:1px solid var(--line); white-space:nowrap; flex:none; }
.badge.warn { color:var(--warn); border-color:var(--warn-edge); } .badge.bad { color:var(--badtext); border-color:var(--bad-edge); background:var(--bad-fill); }
.pwr { flex:none; width:44px; height:44px; border-radius:10px; background:var(--raised); border:1px solid var(--line2); color:var(--dim);
  font-size:20px; display:inline-flex; align-items:center; justify-content:center; padding:0; }
.pwr.go { color:var(--good); border-color:var(--good-edge); } .pwr.dim { opacity:.4; cursor:default; }
.pwr.busy { width:auto; padding:0 .8em; border-radius:10px; font-size:13px; cursor:default; }
.sub { font-size:clamp(11px,3.8cqmin,20px); color:var(--faint); white-space:nowrap; overflow:hidden; text-overflow:ellipsis; }
.sub .bad { color:var(--badtext); font-weight:600; }
.k { font-size:clamp(10px,3.6cqmin,20px); font-weight:600; color:var(--faint); }
.v { font-size:clamp(20px,min(20cqmin,15cqw),120px); font-weight:700; line-height:1.05; white-space:nowrap; font-variant-numeric:tabular-nums; }
.v small { font-size:.45em; color:var(--dim); } .v.warn { color:var(--warn); } .v.bad { color:var(--bad); }
.l { font-size:clamp(10px,3.8cqmin,22px); color:var(--dim); white-space:nowrap; font-variant-numeric:tabular-nums; overflow:hidden; text-overflow:ellipsis; }
.chip.warn { color:var(--warn); border-color:var(--warn-edge); } .chip.dim { color:var(--faint); cursor:default; }
@container tile (max-width:640px) { .tl .t { display:none; } .tl .chip { padding:0 .6em; } }
/* ---- the pages behind the buttons: these may scroll ---- */
#page { padding:max(var(--pad), env(safe-area-inset-top)) max(var(--pad), env(safe-area-inset-right)) 40px max(var(--pad), env(safe-area-inset-left)); max-width:1400px; margin:0 auto; font-size:14px; }
.phead { display:flex; align-items:center; gap:14px; margin-bottom:14px; flex-wrap:wrap; }
.back { min-height:44px; padding:0 1.1em; border-radius:10px; background:var(--raised); border:1px solid var(--line2); color:var(--text); font-weight:600; }
.phead h1 { font-size:28px; font-weight:600; line-height:1.2; }
.phead .sub { font-size:13px; color:var(--dim); white-space:normal; }
.cards { display:grid; grid-template-columns:repeat(auto-fill,minmax(320px,1fr)); gap:14px; margin-bottom:14px; }
.card { background:var(--card); border:1px solid var(--line); border-radius:15px; padding:18px 20px; min-width:0; overflow-wrap:anywhere; margin-bottom:14px; }
.cards .card { margin-bottom:0; }
.row { display:flex; align-items:center; gap:10px; flex-wrap:wrap; }
.cname { font-size:15.5px; font-weight:600; }
.cmeta { font-size:13px; color:var(--faint); margin-left:auto; }
.stats { display:grid; grid-template-columns:repeat(3,1fr); gap:8px; }
.stat { background:var(--inset); border:1px solid var(--line); border-radius:11px; padding:10px 12px; }
.stat .k { font-size:13px; } .stat .v { font-size:32px; } .stat .l { font-size:12px; margin-top:2px; }
.banner { border-radius:11px; padding:10px 14px; margin:12px 0 0; font-weight:600; font-size:13px; }
.banner.bad { background:var(--bad-fill); color:var(--badtext); border:1px solid var(--bad-edge); }
.banner.off { background:var(--inset); color:var(--dim); border:1px solid var(--line); }
.osup { font-size:13px; color:var(--faint); margin:10px 0 0 2px; } .osup.behind { color:var(--warn); font-weight:600; }
.chips { display:flex; flex-wrap:wrap; gap:6px; margin-top:12px; }
.cap { font-size:12px; padding:3px 10px; border-radius:10px; background:var(--inset); border:1px solid var(--line); color:var(--dim); }
ul.warn { margin:12px 0 0 18px; color:var(--warn); font-size:13px; }
table { width:100%; border-collapse:collapse; margin-top:12px; font-size:13px; }
td,th { text-align:left; padding:6px 8px; border-bottom:1px solid var(--line); }
th { color:var(--faint); font-weight:600; font-size:12px; }
td { font-variant-numeric:tabular-nums; }
.ctl { display:flex; align-items:center; gap:10px; flex-wrap:wrap; margin-top:12px; }
.ctl > label { font-size:13px; color:var(--dim); min-width:76px; }
.seg { display:flex; gap:6px; flex-wrap:wrap; align-items:center; }
.seg button, .seg a { min-height:44px; background:var(--raised); border:1px solid var(--line2); color:var(--text); font:14px var(--font); padding:0 16px; border-radius:10px; display:inline-flex; align-items:center; text-decoration:none; }
.seg a:not(.openfull) { color:var(--accent); }
.seg button.on, .seg a.openfull { background:var(--grad); border-color:transparent; color:var(--ongrad); font-weight:600; }
.segbar > button { min-height:44px; font-size:14px; }
.seg button.danger { color:var(--badtext); border-color:var(--bad-edge); background:var(--bad-fill); } .seg button.go { color:var(--good); border-color:var(--good-edge); }
.acts { margin:0 0 14px; }
.card .sw { width:36px; height:36px; }
input[type=range] { width:min(220px, 52vw); accent-color:var(--accent); height:32px; }
input[type=number] { background:var(--inset); color:var(--text); border:1px solid var(--line2); border-radius:10px; padding:9px 8px; font:14px var(--font); font-variant-numeric:tabular-nums; }
input[type=number]:focus { border-color:var(--accent); outline:none; }
.val { font-size:13px; font-weight:600; color:var(--text); min-width:44px; font-variant-numeric:tabular-nums; }
.sbadge { font-size:12px; padding:2px 9px; border-radius:10px; border:1px solid var(--line); color:var(--dim); margin-left:8px; font-weight:400; vertical-align:middle; }
.sbadge.sync { color:var(--good); border-color:var(--good-edge); } .sbadge.differs { color:var(--warn); border-color:var(--warn-edge); }
.audit { font-size:12px; color:var(--faint); margin-top:10px; }
.note { font-size:12px; color:var(--faint); margin-top:10px; }
h2 { font-size:15.5px; font-weight:600; color:var(--dim); margin:22px 0 10px 2px; }
.bar { height:8px; border-radius:8px; background:var(--inset); border:1px solid var(--line); overflow:hidden; margin-top:4px; }
.bar i { display:block; height:100%; background:var(--accent); } .bar i.warn { background:var(--warn); } .bar i.bad { background:var(--bad); }
.disk { margin-top:10px; } .disk .lbl { display:flex; gap:8px; font-size:13px; color:var(--dim); font-variant-numeric:tabular-nums; } .disk .lbl span { margin-left:auto; white-space:nowrap; }
@media (max-width:760px) { .stats { grid-template-columns:repeat(2,1fr); } .ctl > label { min-width:0; width:100%; } .cmeta { margin-left:0; } .cards { grid-template-columns:1fr; } }
@media (hover:hover) { .pwr:not(.dim):not(.busy):hover, .back:hover { background:var(--hover); } }
.pwr:not(.dim):not(.busy):active, .back:active { background:var(--pressed); }
/* ---- messages: dialogs, toasts and banners come from WebTheme (design guide) ---- */
/* the banner floats over the top: the wall display fits without scrolling, and it must show on every view (DESIGN.md) */
#dm-banner { position:fixed; left:50%; transform:translateX(-50%); top:max(6px, env(safe-area-inset-top)); z-index:28; width:max-content;
  max-width:calc(100vw - 24px); box-shadow:var(--shadow); } /* never over the footer (#210) */
.skel { width:100%; height:100%; min-height:120px; }
</style>
</head>
<body class="v-dash">
<section id="dash">
  <header class="top">
    <span class="title">DeviceMaster</span>
    <button class="status" id="fleetStatus" title="Fleet status: self-heal, OS updates, wall displays, recent changes" aria-label="Fleet status"><span class="dot" id="fleetDot"></span><span id="fleetText"></span></button>
    <div class="lights" id="lights"></div>
    <nav class="nav">
      <button class="navb" id="navCooling">Cooling</button>
      <button class="navb" id="navLighting">Lighting</button>
      <button class="navb" id="navScreens">Screens</button>
    </nav>
    <span class="when"><span class="date" id="date"></span><span class="clock" id="clock"></span></span>
  </header>
  <main class="grid" id="grid"></main>
</section>
<section id="page"></section>
<script>
""" + WebTheme.Script + """
const $ = id => document.getElementById(id);
// #153: everything from machine data is escaped
const esc = s => String(s ?? "").replace(/[&<>"']/g, c => ({"&":"&amp;","<":"&lt;",">":"&gt;",'"':"&quot;","'":"&#39;"})[c]);
/* #243: no inline handlers; the page's Content-Security-Policy runs only this script. Markup names its action with
   data-on-<event>="<key>", the key maps to a function here, and one listener per event type runs it the way an inline
   handler ran: `this` is the element, and stopPropagation() stops the walk to outer elements (and keeps the click
   from the document's own listeners below). Values are copied when the markup is built, as the JSON in the old
   handlers was, so a later click never sees a value that changed since. */
const ACTS = new Map(); let actSeq = 0;
const EVENTS = ["click", "change", "input", "keydown", "pointerdown", "pointerup", "pointercancel", "focusin", "focusout"];
const onEv = (ev, fn) => { const k = (++actSeq).toString(36); ACTS.set(k, fn); return `data-on-${ev}="${k}"`; };
const on = fn => onEv("click", fn);
const copy = v => v === undefined ? undefined : JSON.parse(JSON.stringify(v));
EVENTS.forEach(ev => document.documentElement.addEventListener(ev, e => {
  const sel = `[data-on-${ev}]`;
  for (let el = e.target.closest ? e.target.closest(sel) : null; el; el = el.parentElement ? el.parentElement.closest(sel) : null) {
    const fn = ACTS.get(el.getAttribute(`data-on-${ev}`));
    if (fn) fn.call(el, e);
    if (e.cancelBubble) break;
  }
}));
// re-rendered markup leaves its actions behind: keep only those still on the page
setInterval(() => {
  const live = new Set();
  EVENTS.forEach(ev => document.querySelectorAll(`[data-on-${ev}]`).forEach(el => live.add(el.getAttribute(`data-on-${ev}`))));
  for (const k of ACTS.keys()) if (!live.has(k)) ACTS.delete(k);
}, 30000);
const deg = v => v == null ? "—" : Math.round(v) + "°";
const pctLoad = v => v == null ? "load —" : Math.round(v) + "% load";
const ago = s => s < 90 ? `${s} s ago` : s < 5400 ? `${Math.round(s/60)} min ago` : `${Math.round(s/3600)} h ago`;
const kiosk = location.pathname.startsWith("/display") || new URLSearchParams(location.search).has("kiosk");
const kioskQ = kiosk ? "?kiosk=1" : ""; // pages the wall display opens keep its kiosk look and come back to /display
function up(s){ if (s == null) return "—"; const d = Math.floor(s/86400), h = Math.floor(s%86400/3600), m = Math.floor(s%3600/60); return d ? `${d}d ${h}h` : h ? `${h}h ${m}m` : `${m}m`; }
function bytes(b){ const u = ["B","KB","MB","GB","TB","PB"]; let i = 0; while (b >= 1024 && i < u.length-1) { b /= 1024; i++; } return (b >= 100 ? b.toFixed(0) : b.toFixed(1)) + " " + u[i]; }
let machines = [], settings = null, selfheal = {}, displays = [], fleetBlackout = null, detail = null, loaded = false;
const busy = {}, busyTimers = {};

/* ---------------- routing: the dashboard, or a page behind it ---------------- */
function parse(h){
  h = (h || "").replace(/^#\/?/, "");
  try {
    if (h.startsWith("m/")) return { kind:"m", name: decodeURIComponent(h.slice(2)) };
    if (["cooling","lighting","status"].includes(h)) return { kind:h };
    if (h === "screens") { location.replace("/screens" + kioskQ); return { kind:"dash" }; }
    return h ? { kind:"m", name: decodeURIComponent(h) } : { kind:"dash" }; // "/#name": old bookmarks of the fleet page
  } catch { return { kind:"dash" }; } // a malformed hash shows the dashboard, never a blank page
}
let view = parse(location.hash);
function go(kind, name){ location.hash = kind === "dash" ? "" : kind === "m" ? "m/" + encodeURIComponent(name) : kind; }
function show(){ document.body.className = (view.kind === "dash" ? "v-dash" : "v-page") + (kiosk ? " kiosk" : ""); window.scrollTo(0, 0); render(); }
window.addEventListener("hashchange", () => { view = parse(location.hash); detail = null; editing = false; fxEnd(); show(); refresh(); });
// the wall display drifts back to the dashboard when nobody has touched it for two minutes
let lastTouch = Date.now();
["pointerdown","keydown"].forEach(e => document.addEventListener(e, () => lastTouch = Date.now(), true));
if (kiosk) setInterval(() => { if (view.kind !== "dash" && Date.now() - lastTouch > 120000) go("dash"); }, 5000);

/* ---------------- shared: modal, toast, writes ---------------- */
// the page's fixed buttons (#243: wired here, not inline)
$("fleetStatus").addEventListener("click", () => go("status"));
$("navCooling").addEventListener("click", () => go("cooling"));
$("navLighting").addEventListener("click", () => go("lighting"));
$("navScreens").addEventListener("click", () => location.href = "/screens" + kioskQ);
// a dialog (WebTheme.dmDialog): buttons are [label, class, fn], class "danger" destroys (solid red, focus on Cancel),
// "go" is the main action; Cancel is added last. Built as DOM, so no machine text is ever parsed as HTML.
async function modal(title, text, buttons){
  const actions = buttons.map(([label, cls, fn], i) => ({ label, value: i, destroy: cls === "danger", go: cls === "go" }));
  const v = await dmDialog({ title, text, actions });
  if (v != null) buttons[v][2]();
}
const toast = text => dmToast(text); // something is done; errors go in the banner (fail)
// an action that didn't go through: it stays in the banner with Try again until it works (design guide: never a toast)
function fail(key, text, retry){ dmBanner(key, { rank: 1, text, fix: retry }); }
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
async function put(url, body){
  const r = await opWrite(url, { method:"PUT", headers:{"Content-Type":"application/json"}, body: JSON.stringify(body) }).catch(() => null);
  if (!r || !r.ok) { const e = r ? await r.json().catch(() => ({})) : {};
    fail("put:" + url, `Not saved: ${e.error || (r ? "the hub answered " + r.status : "the hub isn't answering")}.`, () => put(url, body)); }
  else dmBanner("put:" + url, null);
  editing = false;
  await refresh();
  return !!(r && r.ok);
}

/* ---------------- power, DeviceMaster update, OS update ---------------- */
const ACTIONS = {
  off:    { title: n => `Shut down ${n}?`, text: "A clean shutdown, the same as from its own menu. Fans hand back to the BIOS first.", go: "⏻ Shut down", cls: "danger", busy: "shutting down…", done: "shutting down" },
  reboot: { title: n => `Restart ${n}?`, text: "A clean restart, the same as from its own menu. It comes back on its own.", go: "↻ Restart", cls: "danger", busy: "restarting…", done: "restarting" },
  on:     { title: n => `Power on ${n}?`, text: "Sends a Wake-on-LAN packet across the network.", go: "⏻ Power on", cls: "go", busy: "waking…", done: "wake packet sent" },
};
function powerMenu(name){
  const m = machines.find(x => x.Name === name) || {};
  if (!m.Online) return m.CanWake ? askPower(name, "on") : toast(`${name} can't be woken from here`);
  modal(`Power · ${name}`, "Restart or shut it down cleanly. You confirm on the next step.",
    [["↻ Restart", "", () => askPower(name, "reboot")], ["⏻ Shut down", "", () => askPower(name, "off")]]);
}
function askPower(name, action){ const a = ACTIONS[action]; modal(a.title(name), a.text, [[a.go, a.cls, () => power(name, action)]]); }
async function power(name, action){
  const a = ACTIONS[action];
  busy[name] = a.busy; render();
  try {
    const r = await opWrite(`/api/fleet/machines/${encodeURIComponent(name)}/power`, { method:"POST", headers:{"Content-Type":"application/json"}, body: JSON.stringify({ action }) });
    const b = await r.json().catch(() => ({}));
    if (r.ok) { dmBanner("power:" + name, null); toast(`${name}: ${b.how || a.done}`); }
    else { delete busy[name]; fail("power:" + name, `${name} didn't ${action === "on" ? "power on" : action === "off" ? "shut down" : "restart"}: ${b.error || "the hub answered " + r.status}.`, () => power(name, action)); }
  } catch { delete busy[name]; fail("power:" + name, `${name} didn't ${action === "on" ? "power on" : action === "off" ? "shut down" : "restart"}: the hub isn't answering.`, () => power(name, action)); }
  clearTimeout(busyTimers[name]);
  busyTimers[name] = setTimeout(() => delete busy[name], 120000); // the tile shows the real state again within 2 min
  refresh();
}
function updateNow(name){
  modal(`Update DeviceMaster on ${name}?`, "It installs the newest release if there is one, then restarts DeviceMaster (fans and lighting blip).",
    [["⇪ Update", "go", () => sendUpdate(name)]]);
}
async function sendUpdate(name){
  busy[name + ":dm"] = true; render();
  let ok = false;
  try {
    const r = await opWrite(`/api/fleet/machines/${encodeURIComponent(name)}/update`, { method:"POST" });
    const b = await r.json().catch(() => ({}));
    ok = r.ok;
    if (ok) { dmBanner("update:" + name, null); toast(`${name}: checking for updates — a newer release installs right away`); }
    else fail("update:" + name, `${name} didn't start its update: ${b.error || "the hub answered " + r.status}.`, () => sendUpdate(name));
  } catch { fail("update:" + name, `${name} didn't start its update: the hub isn't answering.`, () => sendUpdate(name)); }
  delete busy[name + ":dm"]; refresh();
  return ok;
}
function osUpdate(name){
  modal(`Install ${name}'s OS updates?`, "It installs the waiting OS updates now. It does not restart by itself; restart it afterwards if it says a restart is pending.",
    [["Install OS updates", "go", () => sendOsUpdate(name)]]);
}
async function sendOsUpdate(name){
  busy[name + ":os"] = true; render();
  let ok = false;
  try {
    const r = await opWrite(`/api/fleet/machines/${encodeURIComponent(name)}/os-update`, { method:"POST" });
    const b = await r.json().catch(() => ({}));
    ok = r.ok;
    if (ok) { dmBanner("os:" + name, null); toast(`${name}: installing OS updates (${b.how || "started"})`); }
    else fail("os:" + name, `${name} didn't start its OS updates: ${b.error || "the hub answered " + r.status}.`, () => sendOsUpdate(name));
  } catch { fail("os:" + name, `${name} didn't start its OS updates: the hub isn't answering.`, () => sendOsUpdate(name)); }
  delete busy[name + ":os"]; refresh();
  return ok;
}

/* ---------------- quick fleet lighting (top bar) ---------------- */
const SWATCHES = /*PALETTE*/[]; // filled from Core ColorPalette when served: one colour list everywhere
const EFFECTS = /*EFFECTS*/[]; // [name, label] for every RgbEffect, filled from Core when served (#214)
/* the effect dropdown: every effect, with a placeholder while the lights are out (or not the fleet's).
   apply is JS run with v = the effect's name. A pick from the opened list (tap, click) or Enter applies at
   once; arrow keys on the closed list change it one effect at a time, so those wait until they stop (#214). */
const FX_IDLE_MS = 8000, FX_KEY_MS = 600;
let fxSel = null, fxAt = 0, fxPointer = false, fxTimer = 0;
function fxOpen(){ return !!fxSel && Date.now() - fxAt < FX_IDLE_MS; } // the list may be open: redraws wait, never for long
function fxStart(sel, pointer){ fxSel = sel; fxAt = Date.now(); if (pointer) fxPointer = true; }
function fxEnd(){ fxSel = null; fxPointer = false; }
function fxPick(sel, apply, now){
  clearTimeout(fxTimer);
  const v = sel.value;
  if (!v) return;
  const go = () => { fxEnd(); apply(v); };
  if (now || fxPointer) go(); else { fxAt = Date.now(); fxTimer = setTimeout(go, FX_KEY_MS); }
}
document.addEventListener("keyup", e => { if (e.key === "Escape") { fxEnd(); if (swOpen) { swOpen = false; lightsBar(); } } });
document.addEventListener("pointerdown", e => { if (fxSel && e.target !== fxSel) fxEnd(); }, true);
function effectSelect(cls, value, apply, extra){ // extra: more [name, label] options after the effects (the top bar's Blackout)
  const all = EFFECTS.concat(extra || []), known = all.some(([n]) => n === value); // apply: v => …, the chosen effect's name
  return `<select class="${cls}${known && value !== "Static" ? " on" : ""}" aria-label="Effect" title="Effect"
      ${onEv("pointerdown", function(){ fxStart(this, true); })} ${onEv("focusin", function(){ fxStart(this, false); })} ${onEv("focusout", () => fxEnd())}
      ${onEv("change", function(){ fxPick(this, apply); })} ${onEv("keydown", function(e){ if (e.key === "Enter") fxPick(this, apply, true); else fxPointer = false; })}>${known ? "" : `<option value="" selected disabled hidden>Effect</option>`}${
    all.map(([n, label]) => `<option value="${esc(n)}"${n === value ? " selected" : ""}>${esc(label)}</option>`).join("")}</select>`;
}
const hex2 = n => (n ?? 0).toString(16).padStart(2, "0");
const hexOf = L => hex2(L.RgbR) + hex2(L.RgbG) + hex2(L.RgbB);
const fleetManaged = () => !!(settings && settings.state && (settings.state.Managed || []).includes("Lighting"));
function fleetLight(){ return settings && settings.state ? settings.state.Profile : null; }
let swOpen = false, briBusy = false;
const BLACKOUT = "_blackout"; // the top bar's dropdown option for Blackout (#227); never an effect name
function setLights(patch){
  if (fleetManaged()) return sendFleetLights(patch);
  swOpen = false; lightsBar();
  modal(patch.Blackout ? "Blackout every server?" : "Set every server's lighting?",
    "Each server keeps its own lighting now. This sets every server's lighting to the fleet's"
      + (patch.Blackout ? ": Blackout turns every server's lights and screens dark." : ".") + " Continue?",
    [[patch.Blackout ? "Blackout" : "Set lighting", "go", () => sendFleetLights(patch)]]);
}
async function sendFleetLights(patch){
  const p = fleetLight(), cur = p ? { RgbEnabled:p.RgbEnabled, RgbOff:p.RgbOff, RgbEffect:p.RgbEffect, RgbR:p.RgbR, RgbG:p.RgbG, RgbB:p.RgbB, RgbBrightness:p.RgbBrightness, RgbSpeed:p.RgbSpeed, Blackout:p.Blackout } : {};
  const body = Object.assign({ RgbEnabled:true, RgbOff:false, RgbEffect:"Static", RgbR:128, RgbG:0, RgbB:255, RgbBrightness:100, RgbSpeed:3, Blackout:false }, cur, patch, { managed:true });
  const r = await opWrite("/api/fleet/settings/lighting", { method:"PUT", headers:{"Content-Type":"application/json"}, body: JSON.stringify(body) }).catch(() => null);
  if (r && r.ok) { dmBanner("lights", null); toast("Lighting set for every server"); }
  else fail("lights", `Lighting not changed: ${(r && (await r.json().catch(() => ({}))).error) || (r ? "the hub answered " + r.status : "the hub isn't answering")}.`, () => sendFleetLights(patch));
  refresh();
  return !!(r && r.ok);
}
function blackoutOn(){ const L = fleetLight() || {}; return fleetManaged() && !!L.Blackout; }
/* the top bar's dropdown (#227): Blackout is its last option (lights and screens dark, #138); any effect turns it
   off again. Colour opens the swatches, so the colour is picked right there. */
function pickTopEffect(v){
  if (v === BLACKOUT) { swOpen = false; return setLights({Blackout:true}); }
  swOpen = v === "Static" && fleetManaged();
  if (swOpen) lightsBar();
  setLights({RgbEffect:v,RgbOff:false,Blackout:false});
}
function pickColour(h){
  swOpen = false; lightsBar();
  setLights({RgbEffect:"Static",RgbOff:false,Blackout:false,RgbR:parseInt(h.slice(0,2),16),RgbG:parseInt(h.slice(2,4),16),RgbB:parseInt(h.slice(4,6),16)});
}
function lightsBar(){
  if (!settings || !settings.writable) { $("lights").innerHTML = ""; return; } // a read-only hub can't change lighting
  if (briBusy || fxOpen()) return; // don't rebuild the bar under a finger on the brightness slider or an open effect list
  const L = fleetLight() || {}, live = fleetManaged() && !L.RgbOff && !L.Blackout;
  const colour = live && L.RgbEffect === "Static", cur = colour ? hexOf(L) : "";
  const blackout = blackoutOn(), bri = L.RgbBrightness ?? 100;
  const sw = SWATCHES.map(([h, n, ink]) => `<button class="sw${h === cur ? " on" : ""}" title="${esc(n)}" aria-label="${esc(n)}" style="background:#${esc(h)};color:#${esc(ink)}"
      ${on(() => pickColour(h))}>${h === cur ? "✓" : ""}</button>`).join("");
  // the swatches show only while the lights are on Colour, and only when asked for: tap the colour chip
  const chip = colour || swOpen ? `<span class="swwrap"><button class="chip colourbtn" title="Colour" aria-label="Colour" aria-expanded="${swOpen}"
      ${on(e => { e.stopPropagation(); swOpen = !swOpen; lightsBar(); })}><i style="background:#${esc(hexOf(L))}"></i></button>${swOpen ? `<div class="swpop">${sw}</div>` : ""}</span>` : "";
  $("lights").innerHTML = effectSelect("chip effsel", blackout ? BLACKOUT : live ? L.RgbEffect : "", v => pickTopEffect(v), [[BLACKOUT, "Blackout"]])
    + chip + `<span class="bri" title="Brightness">☀<input type="range" min="0" max="100" step="5" value="${+bri}"
      ${onEv("pointerdown", () => briBusy = true)} ${onEv("pointerup", () => briBusy = false)} ${onEv("pointercancel", () => briBusy = false)} ${onEv("focusout", () => briBusy = false)}
      ${onEv("input", function(){ this.nextElementSibling.textContent = this.value + "%"; })}
      ${onEv("change", function(){ briBusy = false; setLights({RgbBrightness:+this.value}); })}><b>${+bri}%</b></span>`;
}
// a tap anywhere outside the top bar's lighting closes the swatches
document.addEventListener("click", e => { const t = e.target; if (swOpen && t.isConnected && !(t.closest && t.closest("#lights"))) { swOpen = false; lightsBar(); } });

/* ---------------- the dashboard ---------------- */
function stateOf(m){ return m.Health ? "frozen" : !m.Online ? "off" : m.Failsafe ? "bad" : m.WarningCount ? "warn" : "ok"; }
function major(m){ const v = m.Version ? parseInt(m.Version.split("+")[0].split(".")[0], 10) : NaN; return isNaN(v) ? null : v; }
function dmVersion(m){ const v = major(m); return v == null ? "" : "v" + v; } // as "v157" (#181)
function newestVersion(){ const v = machines.map(major).filter(x => x != null); return v.length ? Math.max(...v) : null; }
/* the small print on the name line (#231): uptime and OS (or why it's not running normally), two short lines beside
   the name on a phone, one line on a wide tile */
function meta(m){
  const two = (a, b) => `<span class="meta"><span>${a}</span>${b ? `<span>${b}</span>` : ""}</span>`;
  if (m.Health) return two(`<b class="bad">Frozen</b>`, esc(m.Health)); // self-heal (#177)
  if (!m.Online) return two("offline", m.SecondsSinceSeen == null ? "never seen" : "seen " + ago(m.SecondsSinceSeen));
  if (m.Failsafe) return two(`<b class="bad">fans at 100 %</b>`, "up " + up(m.UptimeSeconds));
  return two("up " + up(m.UptimeSeconds), m.Platform ? esc(m.Platform) : "");
}
function powerBtn(m){
  if (busy[m.Name]) return `<span class="pwr busy" ${on(e => e.stopPropagation())}>${esc(busy[m.Name])}</span>`;
  if (m.Online) return `<button class="pwr" title="Power: restart or shut down" aria-label="Power" ${on(e => { e.stopPropagation(); powerMenu(m.Name); })}>⏻</button>`;
  if (m.CanWake) return `<button class="pwr go" title="Power on (Wake-on-LAN)" aria-label="Power on" ${on(e => { e.stopPropagation(); askPower(m.Name, "on"); })}>⏻</button>`;
  return `<span class="pwr dim" title="Can't be woken from here">⏻</span>`;
}
/* the update buttons beside the power button (#227): one tick while DeviceMaster is the fleet's newest and the
   OS is up to date; otherwise a ⇪ button for each kind of update waiting (DeviceMaster, OS), nothing for the other */
function updBtns(m, newest){
  if (!m.Online) return "";
  const v = major(m), dmBusy = busy[m.Name + ":dm"], osBusy = busy[m.Name + ":os"];
  const dmBehind = v != null && newest != null && v < newest;
  const osKnown = !!m.OsSummary, osUpd = osKnown && (m.OsCanInstall || m.OsBehind), first = osKnown ? String(m.OsSummary).split(" · ")[0] : "";
  if (!dmBehind && !osUpd && !dmBusy && !osBusy) {
    if (v == null && !osKnown) return "";
    const what = "Up to date: " + [v != null ? `DeviceMaster v${v}` : "", osKnown ? "OS" : ""].filter(Boolean).join(", ");
    const more = what + (osKnown ? " (" + m.OsSummary + ")" : ""); // escaped where it's used
    return `<button class="chip ok" title="${esc(more)}" aria-label="${esc(what)}" ${on(e => { e.stopPropagation(); toast(m.Name + " · " + more); })}>✓</button>`;
  }
  let html = "";
  if (dmBusy) html += `<span class="chip dim">Updating…</span>`;
  else if (dmBehind) html += `<button class="chip warn" title="DeviceMaster v${v}; v${newest} runs elsewhere in the fleet. Tap to update." aria-label="Update DeviceMaster to v${newest}"
    ${on(e => { e.stopPropagation(); updateNow(m.Name); })}>⇪ v${newest}</button>`;
  if (osBusy) html += `<span class="chip dim">Starting…</span>`;
  else if (osUpd) {
    const label = `⇪ OS<span class="t"> · ${esc(first)}</span>`;
    html += m.OsCanInstall
      ? `<button class="chip warn" title="OS: ${esc(m.OsSummary)}. Tap to install." aria-label="Install OS updates" ${on(e => { e.stopPropagation(); osUpdate(m.Name); })}>${label}</button>`
      : `<span class="chip warn" title="OS: ${esc(m.OsSummary)}">${label}</span>`;
  }
  return html;
}
// a machine's disks, biggest first (#227): "C:  0.9/1.8 TB" over a thin bar; the drill-down lists every one
function sizes(used, total){
  const u = ["B","KB","MB","GB","TB","PB"]; let i = 0, d = 1;
  while (total / d >= 1024 && i < u.length - 1) { d *= 1024; i++; }
  const f = x => { x /= d; return x >= 100 || Math.abs(x - Math.round(x)) < 0.05 ? Math.round(x).toFixed(0) : x.toFixed(1); };
  return `${f(used)}/${f(total)} ${u[i]}`;
}
function storage(m){
  const disks = (m.Storage || []).filter(d => d.TotalBytes > 0).sort((a, b) => b.TotalBytes - a.TotalBytes).slice(0, 3);
  return `<div class="st">` + disks.map(d => { const p = d.UsedBytes * 100 / d.TotalBytes, c = p >= 95 ? "bad" : p >= 85 ? "warn" : "";
    return `<div class="dk" title="${esc(d.Name)}: ${bytes(d.UsedBytes)} of ${bytes(d.TotalBytes)} used (${p.toFixed(0)}%)"><div class="dl"><span class="dn">${esc(d.Name)}</span>`
      + `<span class="ds ${c}">${sizes(d.UsedBytes, d.TotalBytes)}</span></div><div class="bar"><i class="${c}" style="width:${Math.min(100, p).toFixed(1)}%"></i></div></div>`; }).join("") + `</div>`;
}
/* one number of a tile (#231): a label, the big value, then a percentage beside its bar. pct null = no bar;
   o.warnAt colours a filling memory; o.barOnly leaves the percentage off (the fans' big number is already one) */
function metric(area, label, big, pct, o){
  o = o || {};
  const p = pct == null || !isFinite(pct) ? null : Math.max(0, Math.min(100, Math.round(+pct)));
  const c = o.warnAt && p != null ? (p >= 95 ? "bad" : p >= o.warnAt ? "warn" : "") : "";
  const txt = p == null ? (o.note ? `<span class="none">${esc(o.note)}</span>` : "") : o.barOnly ? "" : `<b class="${c}">${p}<small>%</small></b>`;
  return `<div class="mc c-${area}"${o.tip ? ` title="${esc(o.tip)}"` : ""}><div class="mk">${esc(label)}</div><div class="mv">${big}</div>`
    + `<div class="mp">${txt}${p == null ? "" : `<span class="bar"><i class="${c}" style="width:${p}%"></i></span>`}</div></div>`;
}
const tempV = v => v == null ? "—" : `<span class="${v >= 85 ? "bad" : v >= 75 ? "warn" : ""}">${Math.round(v)}°</span>`;
const gbN = v => v >= 10 ? Math.round(v).toFixed(0) : (+v).toFixed(1);
const gbV = v => v == null || !isFinite(v) ? "—" : gbN(v) + "<small>GB</small>";
const share = (used, total) => used != null && total > 0 ? used * 100 / total : null;
const memTip = (what, used, total) => used == null ? `${what}: no report` : `${what}: ${gbN(used)}${total > 0 ? " of " + gbN(total) : ""} GB in use`;
function numbers(m){
  const live = !!m.Online, gpuless = live && m.GpuTemperatureC == null && m.GpuLoadPercent == null;
  const load = (what, t, l) => `${what}: ${deg(t)}${live && l != null ? " · " + Math.round(l) + "% load" : ""}`;
  return `<div class="mx${gpuless ? " nogpu" : ""}">`
    + metric("cpu", "CPU", tempV(m.CpuTemperatureC), live ? m.CpuLoadPercent : null, { tip: load("CPU", m.CpuTemperatureC, m.CpuLoadPercent) })
    + metric("ram", "RAM", gbV(m.RamUsedGb), live ? share(m.RamUsedGb, m.RamTotalGb) : null, { warnAt: 85, tip: memTip("RAM", m.RamUsedGb, m.RamTotalGb) })
    + (gpuless ? metric("gpu", "GPU", `<span class="faint">—</span>`, null, { note: "no GPU" })
      : metric("gpu", "GPU", tempV(m.GpuTemperatureC), live ? m.GpuLoadPercent : null, { tip: load("GPU", m.GpuTemperatureC, m.GpuLoadPercent) })
        + metric("vram", "VRAM", gbV(m.VramUsedGb), live ? share(m.VramUsedGb, m.VramTotalGb) : null, { warnAt: 85, tip: memTip("VRAM", m.VramUsedGb, m.VramTotalGb) }))
    + metric("fan", "Fans", m.FanDutyPercent == null ? "—" : Math.round(m.FanDutyPercent) + "<small>%</small>", live ? m.FanDutyPercent : null,
        { barOnly: true, tip: m.FanDutyPercent == null ? "Fans" : `Fans at ${Math.round(m.FanDutyPercent)} %` })
    + `</div>`;
}
function tile(m, newest){
  const s = stateOf(m);
  const badge = m.Online && m.Failsafe ? `<span class="badge bad">Failsafe</span>`
    : m.Online && m.WarningCount ? `<span class="badge warn" title="${m.WarningCount} warning${m.WarningCount > 1 ? "s" : ""}">⚠ ${m.WarningCount}</span>` : "";
  return `<div class="tile ${s}" role="button" tabindex="0" title="${esc(m.Name)}: open" ${on(() => go("m", m.Name))}
    ${onEv("keydown", function(e){ if (e.target === this && (e.key === "Enter" || e.key === " ")) { e.preventDefault(); go("m", m.Name); } })}><div class="in">
    <div class="hd"><span class="dot ${s}"></span><span class="nm">${esc(m.Name)}</span>${meta(m)}${badge}<span class="tl">${updBtns(m, newest)}${powerBtn(m)}</span></div>
    ${numbers(m)}
    ${storage(m)}
  </div></div>`;
}
function fleetStatus(){ // the top bar's status button (#227): a dot, plus a count only when something needs a look
  const online = machines.filter(m => m.Online).length, n = machines.length;
  const failsafe = machines.filter(m => m.Online && m.Failsafe).length, frozen = machines.filter(m => m.Health).length;
  const warnings = machines.reduce((a, m) => a + (m.Online ? m.WarningCount || 0 : 0), 0);
  const healHubs = Object.keys(selfheal.current || {}).filter(k => k.startsWith("hub ")).length;
  const worst = failsafe || frozen || healHubs || online < n ? "bad" : warnings ? "warn" : "ok";
  $("fleetDot").className = "dot " + (n ? worst : "");
  $("fleetStatus").className = "status " + (n ? worst : "");
  $("fleetStatus").title = (n ? `${online} of ${n} online` : "No servers") + " · fleet status: self-heal, OS updates, wall displays, recent changes";
  const count = failsafe + frozen + healHubs + warnings;
  $("fleetText").innerHTML = count ? `<span class="${worst}">⚠ ${count}</span>` : "";
}
// pick the columns × rows that give tiles the best card shape for this screen and this many machines
function layout(){
  const g = $("grid"), n = Math.max(1, machines.length), W = g.clientWidth, Hh = g.clientHeight;
  if (!W || !Hh) return;
  const gap = parseFloat(getComputedStyle(g).columnGap) || 8;
  let cols = 1;
  if (innerWidth < 560) cols = n > 5 ? 2 : 1; // a phone in portrait: one full-width row per machine
  else {
    let best = Infinity;
    for (let c = 1; c <= n; c++) {
      const r = Math.ceil(n / c); if (c > 1 && (c - 1) * r >= n) continue;
      const w = (W - gap * (c - 1)) / c, h = (Hh - gap * (r - 1)) / r;
      const score = Math.abs(Math.log((w / h) / 2)) + 0.35 * (c * r - n); // a tile's numbers run across it (#231): wide tiles
      if (score < best) { best = score; cols = c; }
    }
  }
  g.style.setProperty("--cols", cols); g.style.setProperty("--rows", Math.ceil(n / cols));
}
new ResizeObserver(layout).observe($("grid"));
/* design guide, loading: nothing for 300 ms, then blocks in the shape of what is coming; after 10 s, say what it waits for */
const started = Date.now();
function waiting(shape){
  const t = Date.now() - started;
  return t < 300 ? "" : shape + (t > 10000 ? `<div class="note">Waiting for the hub to answer…</div>` : "");
}
setTimeout(() => { if (!loaded) render(); }, 320); setTimeout(() => { if (!loaded) render(); }, 10050);
function renderDash(){
  fleetStatus(); lightsBar();
  const newest = newestVersion();
  $("grid").innerHTML = machines.length ? machines.map(m => tile(m, newest)).join("")
    : loaded ? `<div class="empty">Servers appear here once DeviceMaster on them reports to this hub.</div>`
    : waiting(`<div class="dm-skel skel"></div><div class="dm-skel skel"></div>`);
  layout();
}

/* ---------------- fleet lighting and cooling settings (moved off the dashboard) ---------------- */
let editing = false;
const uid = s => "u" + Array.from(String(s ?? "fleet")).map(c => c.codePointAt(0).toString(36)).join("");
const LIGHT_KEYS = ["RgbEnabled","RgbOff","RgbR","RgbG","RgbB","RgbBrightness","RgbEffect","RgbSpeed","Blackout"];
const SPEEDS = ["","Slowest","Slow","Medium","Fast","Fastest"];
function ownLight(name){
  const o = settings && settings.state && settings.state.Overrides ? settings.state.Overrides[name] : null;
  return o && LIGHT_KEYS.some(k => o[k] != null) ? o : null;
}
function lightFor(name){ const f = fleetLight() || {}, o = ownLight(name) || {}; const r = {}; LIGHT_KEYS.forEach(k => r[k] = o[k] ?? f[k]); return r; }
function syncBadge(m){ return m.InSync === true ? `<span class="sbadge sync">in sync</span>` : m.InSync === false ? `<span class="sbadge differs">differs from fleet</span>` : ""; }
function mode(L){ return L.Blackout ? "blackout" : L.RgbOff ? "off" : !L.RgbEffect || L.RgbEffect === "Static" ? "colour" : "effect"; }
function sendLight(scope, L){
  return scope == null ? put("/api/fleet/settings/lighting", { ...L, RgbEnabled:true, managed:true })
                       : put(`/api/fleet/machines/${encodeURIComponent(scope)}/lighting`, { ...L, RgbEnabled:true });
}
function lightControls(scope, L){
  const id = uid(scope), md = mode(L), cur = hexOf(L), Ls = copy(L);
  const set = patch => on(() => sendLight(scope, Object.assign(copy(Ls), patch)));
  return `<div class="ctl"><label>Effect</label><div class="seg">
      ${effectSelect("effsel", md === "off" || md === "blackout" ? "" : (L.RgbEffect || "Static"),
        v => sendLight(scope, Object.assign(copy(Ls), {RgbEffect:v,RgbOff:false,Blackout:false})))}
      <button class="${md==="off"?"on":""}" ${set({RgbOff:true,Blackout:false})}>Lights out</button>
      <button class="${md==="blackout"?"on":""}" ${set({Blackout:true})}>Blackout</button></div></div>
    ${md === "colour" ? `<div class="ctl"><label>Colour</label>${SWATCHES.map(([h,n,ink]) => `<button class="sw${h===cur?" on":""}" title="${esc(n)}" style="background:#${esc(h)};color:#${esc(ink)}"
        ${set({RgbR:parseInt(h.slice(0,2),16),RgbG:parseInt(h.slice(2,4),16),RgbB:parseInt(h.slice(4,6),16),RgbEffect:"Static",RgbOff:false,Blackout:false})}>${h===cur?"✓":""}</button>`).join("")}
        </div>` : ""}
    ${md === "effect" ? `<div class="ctl"><label>Speed</label><input type="range" min="1" max="5" step="1" value="${+(L.RgbSpeed ?? 3)}"
        ${onEv("input", function(){ document.getElementById(id + "-spd").textContent = SPEEDS[this.value]; })} ${onEv("change", function(){ sendLight(scope, Object.assign(copy(Ls), {RgbSpeed:+this.value})); })}><span class="val" id="${id}-spd">${SPEEDS[L.RgbSpeed ?? 3] || ""}</span></div>` : ""}
    ${md === "colour" || md === "effect" ? `<div class="ctl"><label>Brightness</label><input type="range" min="0" max="100" value="${+(L.RgbBrightness ?? 100)}"
        ${onEv("input", function(){ document.getElementById(id + "-bri").textContent = this.value + "%"; })} ${onEv("change", function(){ sendLight(scope, Object.assign(copy(Ls), {RgbBrightness:+this.value})); })}><span class="val" id="${id}-bri">${+(L.RgbBrightness ?? 100)}%</span></div>` : ""}`;
}
function fleetLightingCard(){
  const on_ = fleetManaged(), L = fleetLight() || {}, Ls = copy(L);
  return `<div class="card light"><div class="row"><span class="cname">All servers</span>
      <span class="cmeta"><div class="segbar"><button class="${on_?"on":""}" ${on(() => sendLight(null, copy(Ls)))}>Fleet</button>
      <button class="${on_?"":"on"}" ${on(() => put("/api/fleet/settings/lighting", Object.assign(copy(Ls), {managed:false})))}>Each server</button></div></span></div>
    ${on_ ? lightControls(null, L) : `<div class="note">Each server keeps its own lighting. Pick Fleet to set every server at once.</div>`}</div>`;
}
function machineLightingCard(m, heading){
  if (!m.Capabilities || !m.Capabilities.Lighting) return "";
  if (!fleetManaged()) return `<div class="card light"><span class="cname">${heading}</span><div class="note">The fleet doesn't manage lighting; this server keeps its own (set it on the server, or switch the fleet lighting to Fleet).</div></div>`;
  const own = ownLight(m.Name), name = m.Name, mine = copy(lightFor(m.Name));
  return `<div class="card light"><div class="row"><span class="cname">${heading}</span>
      <span class="cmeta"><div class="segbar"><button class="${own?"":"on"}" ${on(() => put("/api/fleet/machines/" + encodeURIComponent(name) + "/lighting", {follow:true}))}>Follow fleet</button>
      <button class="${own?"on":""}" ${on(() => sendLight(name, copy(mine)))}>Own</button></div></span></div>
    ${own ? lightControls(m.Name, lightFor(m.Name)) : `<div class="note">Uses the fleet lighting.</div>`}
    ${m.PushError ? `<div class="note" style="color:var(--warn)">Last push failed: ${esc(m.PushError)}</div>` : ""}</div>`;
}
const SECTION_KEYS = { cooling: ["Mode","Source","CurvePoints"] }; // fleet Screens lives on /screens (#202)
const SECTION_NAME = { cooling:"Cooling" };
const managedSection = s => !!(settings && settings.state && (settings.state.Managed || []).includes(SECTION_NAME[s]));
function ownSection(name, s){
  const o = settings && settings.state && settings.state.Overrides ? settings.state.Overrides[name] : null;
  return o && SECTION_KEYS[s].some(k => o[k] != null) ? o : null;
}
function valuesFor(name, s){ const f = (settings && settings.state && settings.state.Profile) || {}, o = (name && ownSection(name, s)) || {}; const r = {}; SECTION_KEYS[s].forEach(k => r[k] = o[k] ?? f[k]); return r; }
function sendSection(s, scope, v){
  return scope == null ? put(`/api/fleet/settings/${s}`, { ...v, managed:true })
                       : put(`/api/fleet/machines/${encodeURIComponent(scope)}/${s}`, v);
}
function coolingControls(scope, v){
  // the fans always follow the curve (#116): both points at one duty = a constant speed
  const id = uid(scope), pts = (v.CurvePoints || []).length >= 2 ? v.CurvePoints : [{TemperatureC:20,DutyPercent:0},{TemperatureC:80,DutyPercent:100}];
  const vs = copy(v), apply = () => { const g = k => +document.getElementById(id + "-" + k).value;
    sendSection("cooling", scope, Object.assign(copy(vs), {Mode:"Curve"}, {CurvePoints:[{TemperatureC:g("t0"),DutyPercent:g("d0")},{TemperatureC:g("t1"),DutyPercent:g("d1")}]})); };
  return `<div class="ctl"><label>Curve</label>
        <input id="${id}-t0" type="number" min="20" max="99" value="${+pts[0].TemperatureC}" style="width:62px"> °C →
        <input id="${id}-d0" type="number" min="0" max="100" value="${+pts[0].DutyPercent}" style="width:58px"> %, rising to
        <input id="${id}-d1" type="number" min="0" max="100" value="${+pts[1].DutyPercent}" style="width:58px"> % at
        <input id="${id}-t1" type="number" min="21" max="100" value="${+pts[1].TemperatureC}" style="width:62px"> °C
        <div class="seg"><button class="on" ${on(apply)}>Apply</button></div></div>
      <div class="note">Each server follows the hotter of its own CPU and GPU (a server without a GPU uses its CPU). An unreadable temperature still means 100 %. Both points at one duty keep the fans at that speed.</div>`;
}
const CONTROLS = { cooling: coolingControls };
const DEFAULTS = { cooling: { Mode:"Curve", Source:"Hottest", CurvePoints:[{TemperatureC:20,DutyPercent:0},{TemperatureC:80,DutyPercent:100}] } };
function fleetSectionCard(s){
  const label = SECTION_NAME[s].toLowerCase(), managed = managedSection(s);
  const v = managed ? valuesFor(null, s) : Object.assign({}, valuesFor(null, s), s === "cooling" ? DEFAULTS.cooling : {}), vs = copy(v);
  return `<div class="card light"><div class="row"><span class="cname">All servers</span>
      <span class="cmeta"><div class="segbar"><button class="${managed?"on":""}" ${on(() => sendSection(s, null, copy(vs)))}>Fleet</button>
      <button class="${managed?"":"on"}" ${on(() => put(`/api/fleet/settings/${s}`, Object.assign(copy(vs), {managed:false})))}>Each server</button></div></span></div>
    ${managed ? CONTROLS[s](null, v) : `<div class="note">Each server keeps its own ${label}. Pick Fleet to set every server at once${s === "cooling" ? " (starts as the CPU/GPU curve 0 % at 20 °C → 100 % at 80 °C)" : ""}.</div>`}</div>`;
}
function machineSectionCard(s, m, heading){
  if (!managedSection(s)) return "";
  const own = ownSection(m.Name, s), name = m.Name, mine = copy(valuesFor(m.Name, s));
  return `<div class="card light"><div class="row"><span class="cname">${heading}</span>
      <span class="cmeta"><div class="segbar"><button class="${own?"":"on"}" ${on(() => put("/api/fleet/machines/" + encodeURIComponent(name) + "/" + s, {follow:true}))}>Follow fleet</button>
      <button class="${own?"on":""}" ${on(() => sendSection(s, name, copy(mine)))}>Own</button></div></span></div>
    ${own ? CONTROLS[s](m.Name, valuesFor(m.Name, s)) : `<div class="note">Uses the fleet ${SECTION_NAME[s].toLowerCase()}.</div>`}</div>`;
}
function auditCard(n){
  const audit = ((settings && settings.audit) || []).slice(0, n || 20).map(a => { try { const e = JSON.parse(a); return `${esc(new Date(e.at).toLocaleString())} · ${esc(e.who)} · ${esc(e.what)}`; } catch { return ""; } }).filter(Boolean);
  return audit.length ? `<h2>Recent changes</h2><div class="card"><div class="audit" style="margin:0">${audit.join("<br>")}</div></div>` : "";
}
function head(title, sub){
  return `<div class="phead"><button class="back" ${on(() => go("dash"))}>← All servers</button><div><h1>${title}</h1>${sub ? `<div class="sub">${sub}</div>` : ""}</div></div>`;
}
function readOnly(){ if (!settings) return loaded ? `<div class="card"><div class="note" style="margin:0">The fleet settings aren't answering right now.</div></div>` : waiting(`<div class="dm-skel skel"></div>`);
  return !settings.writable ? `<div class="card"><div class="note" style="margin:0">This hub is read-only (no fleet state file), so fleet settings can't be changed here.</div></div>` : ""; }
function perMachine(cards, title){ const html = cards.filter(Boolean).join(""); return html ? `<h2>${title || "Each server"}</h2><div class="cards">${html}</div>` : ""; }
function coolingPage(){
  if (!settings || !settings.writable) return head("Cooling") + readOnly();
  return head("Cooling", "One fan curve for every server, or a server's own")
    + fleetSectionCard("cooling") + perMachine(machines.map(m => machineSectionCard("cooling", m, esc(m.Name) + syncBadge(m)))) + auditCard(5);
}
function lightingPage(){
  if (!settings || !settings.writable) return head("Lighting") + readOnly();
  return head("Lighting", "One look for every server, or a server's own")
    + fleetLightingCard() + perMachine(machines.map(m => machineLightingCard(m, esc(m.Name) + syncBadge(m)))) + auditCard(5);
}
// Android kiosk displays (#160): page, brightness, screen on/off and orientation; Blackout follows the fleet
function putDisplay(name, body){ return put(`/api/fleet/displays/${encodeURIComponent(name)}`, body); }
async function changePage(name, current){
  const url = await dmDialog({ title: `Which page should ${name} show?`, text: "The display opens this address and keeps it after a restart.",
    input: { type: "url", value: current || "https://", label: "Page address" }, actions: [{ label: "Show this page", go: true }] });
  if (url && url !== current) putDisplay(name, { url });
}
function displaysSection(){
  if (!displays.length) return "";
  return `<h2>Wall displays · ${displays.filter(d => d.Online).length} of ${displays.length} online${fleetBlackout == null ? "" : ` · fleet Blackout ${fleetBlackout ? "on" : "off"}`}</h2><div class="cards">` + displays.map(d => {
    const s = d.Status || {}, name = d.Name, id = uid(d.Name), url = s.Url || "";
    const where = !d.Online ? `offline${d.Error ? " · " + d.Error : ""}` : [s.Blackout ? "blackout" : s.ScreenOn ? "on" : "screen off",
      s.BatteryPercent != null ? `battery ${s.BatteryPercent}%${s.Charging ? " ⚡" : ""}` : null, s.Version ? `v${s.Version}` : null].filter(Boolean).join(" · ");
    return `<div class="card light">
      <div class="row"><span class="dot ${d.Online ? (d.SyncError ? "warn" : "ok") : "bad"}"></span><span class="cname">${esc(d.Name)}</span><span class="cmeta">${esc(where)}</span></div>
      ${d.Online ? `<div class="sub" style="margin:8px 0 0;word-break:break-all">${esc(s.Url)}</div>
      <div class="ctl"><label>Screen</label><div class="segbar">
        <button class="${s.ScreenOn ? "on" : ""}" ${on(() => putDisplay(name, {screenOn:true}))}>On</button>
        <button class="${s.ScreenOn ? "" : "on"}" ${on(() => putDisplay(name, {screenOn:false}))}>Off</button></div>
        <div class="seg"><button ${on(() => changePage(name, url))}>Change page</button></div></div>
      <div class="ctl"><label>Brightness</label><input type="range" min="0" max="100" value="${+(s.Brightness ?? 100)}"
        ${onEv("input", function(){ document.getElementById(id + "-b").textContent = this.value + "%"; })} ${onEv("change", function(){ putDisplay(name, {brightness:+this.value}); })}><span class="val" id="${id}-b">${+(s.Brightness ?? 100)}%</span></div>
      <div class="ctl"><label>Orientation</label><div class="segbar">${["portrait","landscape","auto"].map(o =>
        `<button class="${s.Orientation === o ? "on" : ""}" ${on(() => putDisplay(name, {orientation:o}))}>${o[0].toUpperCase() + o.slice(1)}</button>`).join("")}</div></div>
      ${d.FollowBlackout ? "" : `<div class="note">Doesn't follow the fleet's Blackout.</div>`}
      ${d.SyncError ? `<div class="note">${esc(d.SyncError)}</div>` : ""}` : ""}</div>`;
  }).join("") + "</div>";
}
/* fleet status: self-heal (#177), OS updates (#129), the failover group (#68) and the audit log */
function osLine(m){
  if (!m.OsSummary) return `<div class="osup">OS: no report</div>`;
  const btn = m.OsCanInstall ? ` <div class="seg" style="display:inline-flex;margin-left:8px"><button ${on(() => osUpdate(m.Name))}>Install OS updates</button></div>` : "";
  return `<div class="osup${m.OsBehind ? " behind" : ""}">${m.OsBehind ? "⚠" : "✓"} OS: ${esc(m.OsSummary)}${btn}</div>`;
}
function statusPage(){
  const hubs = Object.entries(selfheal.current || {}).filter(([k]) => k.startsWith("hub ")), events = selfheal.events || [];
  const heal = `<h2>Self-heal</h2><div class="card">` + (hubs.length ? hubs.map(([k, v]) => `<div class="banner bad" style="margin:0 0 8px">${esc(k)}: ${esc(v)}</div>`).join("") : `<div class="note" style="margin:0">Nothing frozen right now.</div>`)
    + (events.length ? `<div class="audit">${events.map(e => `${esc(new Date(e.AtUtc).toLocaleString())} · ${esc(e.What)}`).join("<br>")}</div>` : "") + `</div>`;
  const os = `<h2>OS updates</h2><div class="cards">` + machines.map(m => `<div class="card"><div class="row"><span class="dot ${stateOf(m)}"></span><span class="cname">${esc(m.Name)}</span>
      <span class="cmeta">${esc([m.Platform, dmVersion(m)].filter(Boolean).join(" · "))}</span></div>${m.Online ? osLine(m) : `<div class="osup">offline</div>`}</div>`).join("") + `</div>`;
  const f = settings && settings.failover;
  const group = f ? `<h2>Hubs</h2><div class="card"><div class="note" style="margin:0">This hub: ${esc(f.self)} (${esc(f.role)})</div>${Array.isArray(f.hubs) ? `<div class="audit">${f.hubs.map(h => `${esc(h.name)} · ${esc(h.role || "?")} · priority ${esc(h.priority)} · ${h.online ? "online" : "offline"}${h.self ? " (this hub)" : ""}`).join("<br>")}</div>` : ""}</div>` : "";
  const online = machines.filter(m => m.Online).length;
  const look = `<h2>Theme</h2><div class="card"><div class="row">${themeBar()}<span class="note" style="margin:0">Follow uses this device's light or dark setting.</span></div></div>`;
  return head("Fleet status", `${online} of ${machines.length} online${settings && settings.user ? " · signed in as " + esc(settings.user) : ""}`) + heal + os + displaysSection() + group + look + auditCard(20);
}
/* a machine's drill-down: its numbers, overrides, warnings, devices, storage and containers; the full agent page one tap further */
function caps(c){
  if (!c) return "";
  const names = { CorsairHubs:"Corsair", LianLiFans:"Lian Li", MotherboardFans:"Board fans", MotherboardRgb:"Board RGB", RamRgb:"RAM RGB", GpuRgb:"GPU RGB", Turzx:"Turzx" };
  return `<div class="chips">${Object.keys(names).filter(k => c[k]).map(k => `<span class="cap">${names[k]}</span>`).join("")}</div>`;
}
// a machine's screen setting lives on the fleet Screens page; /screens#name highlights its row (HubScreensPage.Link)
const screensLink = name => "/screens" + kioskQ + "#" + encodeURIComponent(name);
function seen(m){ return m.Online ? "online" : m.Health ? "frozen" : (m.SecondsSinceSeen == null ? "never seen" : `offline · seen ${ago(m.SecondsSinceSeen)}`); }
function machinePage(name){
  const m = machines.find(x => x.Name === name);
  if (!m) return head(esc(name), loaded ? "not in the fleet" : "") + (loaded ? "" : waiting(`<div class="dm-skel skel"></div>`));
  const d = detail && detail.summary && detail.summary.Name === m.Name ? detail.status : null, mn = m.Name;
  const meta = [m.MachineName, m.Platform, dmVersion(m) && "DeviceMaster " + dmVersion(m)].filter(Boolean).join(" · ");
  const acts = m.Online
    ? `<a class="openfull" href="/m/${esc(encodeURIComponent(m.Name))}/${kioskQ}">Fans and devices →</a>
       <button ${on(() => updateNow(mn))}>⇪ Update DeviceMaster</button>${m.OsCanInstall ? `<button ${on(() => osUpdate(mn))}>Install OS updates</button>` : ""}
       <button ${on(() => askPower(mn, "reboot"))}>↻ Restart</button><button class="danger" ${on(() => askPower(mn, "off"))}>⏻ Shut down</button>`
    : (m.CanWake ? `<button class="go" ${on(() => askPower(mn, "on"))}>⏻ Power on</button>` : "");
  const screen = !m.Capabilities || m.Capabilities.Turzx ? `<a href="${esc(screensLink(m.Name))}">Turzx screen →</a>` : "";
  const heal = m.Health ? `<div class="banner bad">Self-heal: ${esc(m.Health)}</div>` : "";
  const banners = heal + (!m.Online ? `<div class="banner off">Not answering${m.Error ? ` — ${esc(m.Error)}` : ""}. It keeps running on its own settings.</div>`
    : (m.Failsafe ? `<div class="banner bad">Failsafe: fans at 100 % (temperature unreadable)</div>` : "") + osLine(m));
  let html = head(esc(m.Name) + syncBadge(m), esc(seen(m)) + (m.Online && m.UptimeSeconds != null ? " · up " + up(m.UptimeSeconds) : "") + (meta ? " · " + esc(meta) : ""))
    + `<div class="seg acts">${acts}${screen}</div>`
    + `<div class="card"><div class="stats">
        <div class="stat"><div class="k">CPU</div><div class="v">${deg(m.CpuTemperatureC)}</div><div class="l">${pctLoad(m.CpuLoadPercent)}</div></div>
        <div class="stat"><div class="k">GPU</div><div class="v">${deg(m.GpuTemperatureC)}</div><div class="l">${pctLoad(m.GpuLoadPercent)}</div></div>
        <div class="stat"><div class="k">Fans</div><div class="v">${m.FanDutyPercent == null ? "—" : +m.FanDutyPercent + "%"}</div><div class="l">${m.FanCount ? +m.FanCount + " under control" : "&nbsp;"}</div></div></div>
      ${banners}
      <div class="note">Fans follow ${esc(m.Source || "—")}${m.SourceTemperatureC != null ? ` at ${(+m.SourceTemperatureC).toFixed(1)} °C` : ""}${m.Mode ? " · " + esc(m.Mode) : ""}${m.RamTotalGb ? ` · RAM ${(+m.RamUsedGb).toFixed(1)} / ${(+m.RamTotalGb).toFixed(0)} GB` : ""}${m.VramTotalGb ? ` · VRAM ${(+m.VramUsedGb).toFixed(1)} / ${(+m.VramTotalGb).toFixed(0)} GB` : ""}</div>
      ${caps(m.Capabilities)}</div>`;
  if (settings && settings.writable) html += perMachine([machineSectionCard("cooling", m, "Cooling"), machineLightingCard(m, "Lighting")], "Fleet settings for this server");
  if (d && d.Warnings && d.Warnings.length) html += `<div class="card"><b>Warnings</b><ul class="warn">${d.Warnings.map(w => `<li>${esc(w)}</li>`).join("")}</ul></div>`;
  if (d && d.Notes && d.Notes.length) html += `<div class="note" style="margin:0 0 14px">${d.Notes.map(n => `ℹ ${esc(n)}`).join("<br>")}</div>`; // settled facts, not warnings
  if (d && d.Devices && d.Devices.length) html += `<div class="card"><b>Devices</b><table><tr><th>Device</th><th>Family</th><th>RPM</th><th>Duty</th></tr>` +
    d.Devices.map(x => `<tr><td>${esc(x.Name)}</td><td>${esc(x.Family)}</td><td>${esc(x.Rpm ?? "—")}</td><td>${esc(x.AppliedDutyPercent)}%</td></tr>`).join("") + "</table></div>";
  const disks = (m.Storage || []).filter(x => x.TotalBytes > 0);
  if (disks.length) html += `<div class="card"><b>Storage</b>` + disks.map(x => { const p = x.UsedBytes * 100 / x.TotalBytes;
    return `<div class="disk"><div class="lbl">${esc(x.Name)}<span>${bytes(x.UsedBytes)} / ${bytes(x.TotalBytes)} · ${p.toFixed(0)}%</span></div><div class="bar"><i class="${p >= 95 ? "bad" : p >= 85 ? "warn" : ""}" style="width:${p.toFixed(1)}%"></i></div></div>`; }).join("") + `</div>`;
  if (m.Docker) html += `<div class="card"><b>Containers</b> <span class="sub">${+m.Docker.Running} of ${+m.Docker.Total} running</span>${(m.Docker.Stopped || []).length
    ? `<div class="note">Stopped: ${m.Docker.Stopped.map(esc).join(", ")}</div>` : ""}</div>`;
  return html;
}

/* ---------------- render + refresh ---------------- */
function render(){
  if (view.kind === "dash") { renderDash(); return; }
  if (editing) return; // never redraw under a slider being dragged or a number being typed
  if (fxOpen() && $("page").contains(fxSel)) return; // nor under this page's open effect list (a few seconds at most)
  const pages = { cooling: coolingPage, lighting: lightingPage, status: statusPage };
  $("page").innerHTML = view.kind === "m" ? machinePage(view.name) : pages[view.kind]();
  document.title = (view.kind === "m" ? view.name : view.kind[0].toUpperCase() + view.kind.slice(1)) + " · DeviceMaster";
}
document.addEventListener("pointerdown", e => { if (e.target.closest && e.target.closest(".light")) editing = true; });
document.addEventListener("pointerup", () => setTimeout(() => editing = false, 400));
document.addEventListener("focusin", e => { if (e.target.type === "number") editing = true; });
document.addEventListener("focusout", e => { if (e.target.type === "number") setTimeout(() => editing = false, 300); });
const getJson = async url => { const r = await fetch(url, { cache:"no-store" }); if (!r.ok) throw new Error(url + " " + r.status); return r.json(); };
let lastSeen = 0;
async function refresh(){
  try {
    const [home, st, sh, ds] = await Promise.all([getJson("/api/fleet/home"), getJson("/api/fleet/settings").catch(() => settings),
      getJson("/api/fleet/selfheal").catch(() => ({})), getJson("/api/fleet/displays").catch(() => null)]);
    machines = home.machines || []; settings = st; selfheal = sh || {};
    displays = (ds && ds.displays) || home.displays || []; fleetBlackout = ds ? ds.fleetBlackout : null;
    if (view.kind === "m") detail = await getJson("/api/fleet/machines/" + encodeURIComponent(view.name)).catch(() => null);
    loaded = true; lastSeen = Date.now(); dmBanner("offline", null);
    render();
    return true;
  } catch {
    // design guide, offline: the last data stays, with the time it is from
    dmBanner("offline", { rank: 2, fix: refresh, text: lastSeen
      ? `The hub isn't answering. Showing what it reported at ${new Date(lastSeen).toLocaleTimeString([], {hour:"numeric", minute:"2-digit"})}.`
      : "The hub isn't answering yet." });
    return false;
  }
}
function tick(){ // the wall display's clock: date beside the time
  if (!kiosk) return;
  const d = new Date(), parts = d.toLocaleTimeString([], {hour:"numeric", minute:"2-digit"}).split(/\s+/);
  $("clock").innerHTML = esc(parts[0]) + (parts[1] ? `<small>${esc(parts[1])}</small>` : "");
  $("date").textContent = d.toLocaleDateString([], {weekday:"short", day:"numeric", month:"short"});
}
show(); tick(); setInterval(tick, 1000);
refresh(); setInterval(refresh, 3000);
</script>
</body>
</html>
""";
}
