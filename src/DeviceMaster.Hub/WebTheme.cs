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

""";
}
