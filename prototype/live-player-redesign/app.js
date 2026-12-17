/* ============================================================
   猫爪影视 · 直播播放页改版 HTML demo
   - 不用点播播放器那套进度条 / 快进快退 / 上下集按钮
   - 竖屏 = 16:9 画面 + 直播控制台；电视 / 横屏 = 自动收起的直播叠加层
   - 所有数据为演示用模拟数据；视频画面为自绘 SVG
   ============================================================ */
(function () {
  'use strict';

  const $ = (s, r) => (r || document).querySelector(s);
  const $$ = (s, r) => Array.from((r || document).querySelectorAll(s));
  const pad2 = n => String(n).padStart(2, '0');
  const fmt = m => { m = ((m % 1440) + 1440) % 1440; return pad2(Math.floor(m / 60)) + ':' + pad2(m % 60); };
  const esc = s => String(s).replace(/[&<>"']/g, ch => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[ch]));
  const clamp = (v, a, b) => Math.max(a, Math.min(b, v));
  const toRgb = hex => { const h = hex.replace('#', ''); return [0, 2, 4].map(i => parseInt(h.slice(i, i + 2), 16)).join(','); };
  const NOW = 20 * 60 + 42;                 // 演示时钟固定 20:42，保证当前节目 / 进度稳定
  const WD = ['周日', '周一', '周二', '周三', '周四', '周五', '周六'];
  const progressOf = item => clamp((NOW - item.start) / Math.max(1, item.end - item.start), 0, 1);
  const AUTO_HIDE_MS = 4000;
  const EPG_LOAD_MS = 260;
  const BUFFER_MS = 2000;

  const ICON = {
    back: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M19 12H5M11 18l-6-6 6-6"/></svg>',
    chevronLeft: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.1" stroke-linecap="round" stroke-linejoin="round"><path d="M15 5l-7 7 7 7"/></svg>',
    chevronRight: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.1" stroke-linecap="round" stroke-linejoin="round"><path d="M9 5l7 7-7 7"/></svg>',
    expand: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M9 4H4v5M15 4h5v5M9 20H4v-5M15 20h5v-5"/></svg>',
    pause: '<svg viewBox="0 0 24 24" fill="currentColor"><rect x="6.5" y="5" width="4" height="14" rx="1.2"/><rect x="13.5" y="5" width="4" height="14" rx="1.2"/></svg>',
    play: '<svg viewBox="0 0 24 24" fill="currentColor"><path d="M8 5.4v13.2L19 12z"/></svg>',
    close: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round"><path d="M6 6l12 12M18 6 6 18"/></svg>',
    grid: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linejoin="round"><rect x="3.5" y="3.5" width="7" height="7" rx="1.6"/><rect x="13.5" y="3.5" width="7" height="7" rx="1.6"/><rect x="3.5" y="13.5" width="7" height="7" rx="1.6"/><rect x="13.5" y="13.5" width="7" height="7" rx="1.6"/></svg>',
    calendar: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"><rect x="3.5" y="5" width="17" height="15" rx="2.5"/><path d="M3.5 10h17M8 3v4M16 3v4"/></svg>',
    signal: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"><circle cx="12" cy="12" r="2.1" fill="currentColor" stroke="none"/><path d="M7.8 7.8a6 6 0 000 8.4M16.2 7.8a6 6 0 010 8.4M5 5a10 10 0 000 14M19 5a10 10 0 010 14"/></svg>',
    sliders: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"><path d="M4 7h9M19 7h1M4 17h3M13 17h7"/><circle cx="16" cy="7" r="2.2"/><circle cx="10" cy="17" r="2.2"/></svg>',
    search: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.9" stroke-linecap="round"><circle cx="11" cy="11" r="6.5"/><path d="M16 16l4.5 4.5"/></svg>',
    warning: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.9" stroke-linecap="round" stroke-linejoin="round"><path d="M12 4l9 16H3z"/><path d="M12 10v4M12 17.5v.2"/></svg>',
    star: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linejoin="round"><path d="M12 3.6l2.6 5.3 5.8.8-4.2 4.1 1 5.8-5.2-2.7-5.2 2.7 1-5.8L3.6 9.7l5.8-.8z"/></svg>',
    starOn: '<svg viewBox="0 0 24 24" fill="currentColor" stroke="currentColor" stroke-width="1.4" stroke-linejoin="round"><path d="M12 3.6l2.6 5.3 5.8.8-4.2 4.1 1 5.8-5.2-2.7-5.2 2.7 1-5.8L3.6 9.7l5.8-.8z"/></svg>'
  };

  function hydrateIcons(root) {
    $$('[data-icon]', root).forEach(el => {
      const ic = ICON[el.dataset.icon];
      if (ic) el.innerHTML = ic;
    });
  }

  /* ============================================================
     直播画面：4 个自绘 SVG 场景（公路 / 城市 / 体育场 / 演播室）
     ============================================================ */
  const ROAD_SCENE = `
<svg class="scene scene-road" viewBox="0 0 1600 900" preserveAspectRatio="xMidYMid slice" aria-hidden="true">
  <defs>
    <linearGradient id="r-sky" x1="0" y1="0" x2="0" y2="1">
      <stop offset="0" stop-color="#081427"/><stop offset=".36" stop-color="#1b2c4b"/>
      <stop offset=".58" stop-color="#6c4657"/><stop offset=".76" stop-color="#d67c51"/><stop offset=".92" stop-color="#f6bd7e"/>
    </linearGradient>
    <radialGradient id="r-sun" cx=".5" cy=".5" r=".5">
      <stop offset="0" stop-color="#fff8dc"/><stop offset=".22" stop-color="#ffd596" stop-opacity=".95"/>
      <stop offset=".55" stop-color="#ffb36b" stop-opacity=".34"/><stop offset="1" stop-color="#ff9c5c" stop-opacity="0"/>
    </radialGradient>
    <linearGradient id="r-lake" x1="0" y1="0" x2="0" y2="1">
      <stop offset="0" stop-color="#3e4b63"/><stop offset=".35" stop-color="#1c2a45"/><stop offset="1" stop-color="#0a1322"/>
    </linearGradient>
    <linearGradient id="r-road" x1="0" y1="0" x2="1" y2="0">
      <stop offset="0" stop-color="#1c1a22"/><stop offset=".5" stop-color="#2a2530"/><stop offset="1" stop-color="#17161e"/>
    </linearGradient>
    <linearGradient id="r-fg" x1="0" y1="0" x2="0" y2="1">
      <stop offset="0" stop-color="#0d1818"/><stop offset="1" stop-color="#04090a"/>
    </linearGradient>
  </defs>
  <rect width="1600" height="900" fill="url(#r-sky)"/>
  <circle cx="1050" cy="405" r="430" fill="url(#r-sun)"/>
  <circle cx="1050" cy="405" r="64" fill="#ffedbe" opacity=".95"/>
  <g fill="#ffd4a4" opacity=".24" class="cloud">
    <ellipse cx="360" cy="250" rx="190" ry="26"/><ellipse cx="480" cy="228" rx="120" ry="18"/>
    <ellipse cx="1290" cy="190" rx="170" ry="20"/><ellipse cx="1420" cy="212" rx="90" ry="13"/>
  </g>
  <path d="M0 520 L120 468 230 495 370 426 510 480 650 438 790 488 930 455 1070 505 1220 452 1370 498 1510 470 1600 490 L1600 900 L0 900Z" fill="#46384f"/>
  <path d="M0 568 L150 520 330 566 470 498 640 556 780 512 880 560 1010 530 1180 570 1330 520 1470 560 1600 530 L1600 900 L0 900Z" fill="#26263f"/>
  <g class="cloud"><ellipse cx="900" cy="560" rx="520" ry="32" fill="#ffc78f" opacity=".18"/></g>
  <path d="M0 640 L200 602 470 633 720 676 840 748 720 812 430 856 0 850Z" fill="url(#r-lake)"/>
  <g opacity=".55">
    <ellipse cx="250" cy="700" rx="150" ry="5" fill="#ffcf9a" opacity=".35" class="ripple"/>
    <ellipse cx="420" cy="760" rx="100" ry="4" fill="#ffcf9a" opacity=".22" class="ripple"/>
  </g>
  <path d="M470 900 C600 850 720 792 758 724 C796 656 890 612 990 582" fill="none" stroke="#d8b58d" stroke-width="140" stroke-linecap="round" opacity=".26"/>
  <path d="M470 900 C600 850 720 792 758 724 C796 656 890 612 990 582" fill="none" stroke="url(#r-road)" stroke-width="130" stroke-linecap="round"/>
  <path d="M470 900 C600 850 720 792 758 724 C796 656 890 612 990 582" fill="none" stroke="#ffd6a4" stroke-width="4" stroke-linecap="round" stroke-dasharray="20 30" opacity=".72"/>
  <path d="M0 742 C190 700 390 762 520 900 L0 900Z" fill="url(#r-fg)"/>
  <path d="M1600 690 C1390 708 1170 772 1080 900 L1600 900Z" fill="#060d0f"/>
  <g opacity=".75" fill="#081012">
    <path d="M60 760 l16 -38 12 38z"/><path d="M92 774 l12 -28 10 28z"/>
    <path d="M1450 730 l14 -34 12 34z"/><path d="M1482 750 l10 -24 10 24z"/>
  </g>
  <g transform="translate(792 722) scale(.92)" class="car">
    <ellipse cx="-38" cy="-4" rx="36" ry="16" fill="#ffd08a" opacity=".28"/>
    <rect x="-21" y="-12" width="44" height="18" rx="6" fill="#0a0d14"/>
    <rect x="-12" y="-23" width="26" height="14" rx="5" fill="#0c1018"/>
    <circle cx="-12" cy="8" r="5" fill="#030406"/><circle cx="13" cy="8" r="5" fill="#030406"/>
    <rect x="-23" y="-9" width="5" height="4" rx="1.5" fill="#ffe8b8"/><rect x="-23" y="-2" width="5" height="4" rx="1.5" fill="#ffe8b8"/>
  </g>
  <g fill="none" stroke="#0a1218" stroke-width="3" opacity=".8">
    <path d="M310 210 q12 -8 24 0 q12 -8 24 0"/><path d="M380 176 q9 -6 18 0 q9 -6 18 0"/>
  </g>
</svg>`;

  function cityScene() {
    const far = [[-20, 520, 120], [90, 575, 90], [170, 500, 130], [300, 555, 85], [375, 470, 120], [485, 555, 150], [625, 515, 105], [720, 455, 95], [805, 535, 145], [940, 495, 115], [1045, 555, 150], [1185, 505, 95], [1270, 470, 125], [1385, 545, 115], [1490, 500, 130]];
    const mid = [[0, 600, 160], [150, 570, 110], [265, 625, 140], [420, 590, 90], [520, 640, 130], [900, 640, 120], [1030, 610, 90], [1110, 575, 120], [1240, 620, 130], [1360, 600, 100], [1450, 635, 150]];
    let farB = '', midB = '', wins = '';
    far.forEach(([x, y, w]) => { farB += `<rect x="${x}" y="${y}" width="${w}" height="${700 - y}" fill="#19223d"/>`; });
    far.forEach(([x, y, w], idx) => {
      for (let yy = y + 16; yy < 692; yy += 22) {
        for (let xx = x + 10; xx < x + w - 12; xx += 17) {
          const v = (xx + yy * 3 + idx * 11) % 13;
          if (v < 7) wins += `<rect class="win" x="${xx}" y="${yy}" width="8" height="11" rx="1" fill="${v % 3 === 0 ? '#ffc778' : '#8fd6ff'}" opacity="${(0.22 + (v % 5) * 0.1).toFixed(2)}"/>`;
        }
      }
    });
    mid.forEach(([x, y, w]) => { midB += `<rect x="${x}" y="${y}" width="${w}" height="${700 - y}" fill="#0c1424"/><rect x="${x}" y="${y}" width="${w}" height="3" fill="#26324d"/>`; });
    let midWins = '';
    mid.forEach(([x, y, w], idx) => {
      for (let yy = y + 14; yy < 692; yy += 19) {
        for (let xx = x + 9; xx < x + w - 11; xx += 15) {
          const v = (xx * 3 + yy + idx * 7) % 11;
          if (v < 5) midWins += `<rect class="win" x="${xx}" y="${yy}" width="7" height="9" rx="1" fill="${v % 2 ? '#ffd08a' : 'var(--scene-b)'}" opacity="${(0.25 + (v % 4) * 0.12).toFixed(2)}"/>`;
        }
      }
    });
    const refl = [120, 330, 560, 800, 1020, 1250, 1460].map((x, i) =>
      `<rect x="${x}" y="704" width="${16 + (i % 3) * 8}" height="${120 + (i % 2) * 30}" fill="${i % 2 ? '#ffc16a' : 'var(--scene-a)'}" opacity=".16" class="ripple"/>`).join('');
    const neons = [100, 400, 760, 1180, 1500].map((x, i) =>
      `<rect x="${x}" y="${i % 2 ? 545 : 510}" width="74" height="6" rx="3" style="fill:var(--scene-${i % 2 ? 'a' : 'b'})" opacity=".8"/>`).join('');
    return `
<svg class="scene scene-city" viewBox="0 0 1600 900" preserveAspectRatio="xMidYMid slice" aria-hidden="true">
  <defs>
    <linearGradient id="c-sky" x1="0" y1="0" x2="0" y2="1">
      <stop offset="0" stop-color="#071326"/><stop offset=".4" stop-color="#182140"/><stop offset=".68" stop-color="#4b3356"/><stop offset=".88" stop-color="#c9775c"/>
    </linearGradient>
    <radialGradient id="c-glow" cx=".5" cy=".5" r=".5">
      <stop offset="0" stop-color="#ffcc8f" stop-opacity=".55"/><stop offset=".55" stop-color="#ff9b6a" stop-opacity=".18"/><stop offset="1" stop-color="#ff9b6a" stop-opacity="0"/>
    </radialGradient>
    <linearGradient id="c-water" x1="0" y1="0" x2="0" y2="1">
      <stop offset="0" stop-color="#15233a"/><stop offset=".5" stop-color="#0c1424"/><stop offset="1" stop-color="#060b14"/>
    </linearGradient>
  </defs>
  <rect width="1600" height="900" fill="url(#c-sky)"/>
  <circle cx="1010" cy="560" r="460" fill="url(#c-glow)"/>
  <g fill="#ffd3ab" opacity=".3" class="cloud">
    <ellipse cx="300" cy="250" rx="210" ry="22"/><ellipse cx="430" cy="230" rx="120" ry="15"/>
    <ellipse cx="1200" cy="190" rx="180" ry="18"/>
  </g>
  <path d="M0 610 L200 560 380 590 560 540 760 590 960 555 1160 600 1360 550 1600 590 L1600 700 L0 700Z" fill="#1a2038"/>
  ${farB}${wins}
  <rect y="700" width="1600" height="200" fill="url(#c-water)"/>
  <g>${refl}</g>
  <path d="M0 700 H1600" stroke="#0b1320" stroke-width="7"/>
  <path d="M0 711 H1600" stroke="#ffc16a" stroke-width="1.5" opacity=".22"/>
  ${midB}${midWins}${neons}
  <g fill="#050a12" opacity=".55">
    <rect x="0" y="702" width="1600" height="6"/>
  </g>
</svg>`;
  }

  const STADIUM_SCENE = `
<svg class="scene scene-stadium" viewBox="0 0 1600 900" preserveAspectRatio="xMidYMid slice" aria-hidden="true">
  <defs>
    <linearGradient id="s-sky" x1="0" y1="0" x2="0" y2="1">
      <stop offset="0" stop-color="#041019"/><stop offset=".5" stop-color="#0b2432"/><stop offset="1" stop-color="#123c42"/>
    </linearGradient>
    <radialGradient id="s-glow" cx=".5" cy=".5" r=".5">
      <stop offset="0" stop-color="#f2fff7" stop-opacity=".95"/><stop offset=".22" stop-color="#c9f6e4" stop-opacity=".5"/><stop offset="1" stop-color="#8be6c8" stop-opacity="0"/>
    </radialGradient>
    <linearGradient id="s-pitch" x1="0" y1="0" x2="0" y2="1">
      <stop offset="0" stop-color="#1f9a62"/><stop offset="1" stop-color="#0a4b31"/>
    </linearGradient>
    <linearGradient id="s-beam" x1="0" y1="0" x2="0" y2="1">
      <stop offset="0" stop-color="#ecfff8" stop-opacity=".55"/><stop offset="1" stop-color="#b7f6de" stop-opacity="0"/>
    </linearGradient>
  </defs>
  <rect width="1600" height="900" fill="url(#s-sky)"/>
  <g opacity=".6" fill="#d8f5ff">
    <circle cx="140" cy="70" r="1.5"/><circle cx="420" cy="46" r="1.2"/><circle cx="700" cy="92" r="1.4"/>
    <circle cx="980" cy="52" r="1.1"/><circle cx="1180" cy="84" r="1.5"/><circle cx="1510" cy="60" r="1.3"/>
  </g>
  <circle cx="250" cy="110" r="330" fill="url(#s-glow)"/>
  <circle cx="1350" cy="110" r="330" fill="url(#s-glow)"/>
  <g class="beam">
    <path d="M250 104 L760 760 L360 780 Z" fill="url(#s-beam)" opacity=".2"/>
    <path d="M1350 104 L840 760 L1240 780 Z" fill="url(#s-beam)" opacity=".2"/>
    <path d="M250 104 L1020 700 L900 760 Z" fill="url(#s-beam)" opacity=".1"/>
    <path d="M1350 104 L580 700 L700 760 Z" fill="url(#s-beam)" opacity=".1"/>
  </g>
  <g fill="#dff8f5">
    <rect x="224" y="86" width="52" height="34" rx="7"/><rect x="1324" y="86" width="52" height="34" rx="7"/>
    <rect x="240" y="118" width="7" height="212" fill="#0a1820"/><rect x="1353" y="118" width="7" height="212" fill="#0a1820"/>
  </g>
  <g fill="#fff" opacity=".95">
    <circle cx="236" cy="96" r="3"/><circle cx="250" cy="96" r="3"/><circle cx="264" cy="96" r="3"/>
    <circle cx="1336" cy="96" r="3"/><circle cx="1350" cy="96" r="3"/><circle cx="1364" cy="96" r="3"/>
  </g>
  <path d="M0 420 C300 360 560 350 800 380 C1040 350 1300 360 1600 420 L1600 690 L0 690Z" fill="#0b1c26"/>
  <path d="M0 470 C300 415 560 408 800 436 C1040 408 1300 415 1600 470 L1600 690 L0 690Z" fill="#0e2631"/>
  <path d="M0 520 C300 472 560 468 800 490 C1040 468 1300 472 1600 520 L1600 690 L0 690Z" fill="#102f3a"/>
  <g fill="#213e49" opacity=".85">
    <rect x="80" y="505" width="1440" height="5" rx="2"/><rect x="40" y="556" width="1520" height="5" rx="2"/>
    <rect x="20" y="608" width="1560" height="5" rx="2"/>
  </g>
  <g fill="#3b6a74" opacity=".4">
    <circle cx="200" cy="560" r="3"/><circle cx="260" cy="560" r="3"/><circle cx="320" cy="560" r="3"/><circle cx="1280" cy="560" r="3"/>
    <circle cx="1340" cy="560" r="3"/><circle cx="1400" cy="560" r="3"/><circle cx="420" cy="612" r="3"/><circle cx="480" cy="612" r="3"/>
    <circle cx="1120" cy="612" r="3"/><circle cx="1180" cy="612" r="3"/>
  </g>
  <path d="M110 690 L1490 690 L1600 900 L0 900Z" fill="url(#s-pitch)"/>
  <g opacity=".22" fill="#d5ffe9">
    <path d="M110 690 L1490 690 L1520 742 L80 742Z"/><path d="M60 798 L1540 798 L1570 850 L30 850Z"/>
  </g>
  <g fill="none" stroke="#e7fff4" stroke-width="4" opacity=".8" stroke-linecap="round">
    <path d="M110 690 L1490 690"/><path d="M0 900 L110 690 M1600 900 L1490 690"/>
    <path d="M800 690 L800 900"/>
    <ellipse cx="800" cy="792" rx="132" ry="40"/>
    <path d="M300 690 L340 895 M1300 690 L1260 895"/>
    <path d="M560 690 L600 780 L1000 780 L1040 690"/>
    <path d="M60 900 L110 820 L1490 820 L1540 900"/>
  </g>
  <g class="player-dot">
    <circle cx="730" cy="750" r="8" fill="#fff" stroke="#0a3b27" stroke-width="2"/>
    <circle cx="965" cy="790" r="8" fill="#ff5f4a" stroke="#3a0c08" stroke-width="2"/>
    <circle cx="650" cy="820" r="7" fill="#ff5f4a" stroke="#3a0c08" stroke-width="2"/>
    <circle cx="1030" cy="742" r="7" fill="#fff" stroke="#0a3b27" stroke-width="2"/>
  </g>
  <circle cx="850" cy="772" r="5" fill="#fff"/>
  <g fill="#eafff7" opacity=".85"><rect x="92" y="668" width="4" height="38" rx="2"/><rect x="1504" y="668" width="4" height="38" rx="2"/></g>
  <g fill="#ff6b35" opacity=".9"><path d="M92 668 l16 6 -16 6z"/><path d="M1504 668 l-16 6 16 6z"/></g>
</svg>`;

  const STUDIO_SCENE = `
<svg class="scene scene-studio" viewBox="0 0 1600 900" preserveAspectRatio="xMidYMid slice" aria-hidden="true">
  <defs>
    <linearGradient id="n-bg" x1="0" y1="0" x2="0" y2="1">
      <stop offset="0" stop-color="#040b18"/><stop offset=".55" stop-color="#081a36"/><stop offset="1" stop-color="#0a1226"/>
    </linearGradient>
    <linearGradient id="n-wall" x1="0" y1="0" x2="1" y2="1">
      <stop offset="0" stop-color="#0a2a57"/><stop offset=".52" stop-color="#12417a"/><stop offset="1" stop-color="#221c4d"/>
    </linearGradient>
    <linearGradient id="n-arc" x1="0" y1="0" x2="1" y2="1">
      <stop offset="0" stop-color="#ff8c42" stop-opacity=".9"/><stop offset="1" stop-color="#ff3b5c" stop-opacity=".2"/>
    </linearGradient>
    <radialGradient id="n-glow" cx=".5" cy=".5" r=".5">
      <stop offset="0" stop-color="#6fb7ff" stop-opacity=".55"/><stop offset="1" stop-color="#6fb7ff" stop-opacity="0"/>
    </radialGradient>
  </defs>
  <rect width="1600" height="900" fill="url(#n-bg)"/>
  <circle cx="800" cy="120" r="520" fill="url(#n-glow)"/>
  <g opacity=".35" stroke="#7bb6ff" stroke-width="1.5">
    <path d="M0 90 H1600 M0 210 H1600 M0 330 H1600 M0 450 H1600"/>
    <path d="M240 0 V620 M480 0 V620 M720 0 V620 M960 0 V620 M1200 0 V620 M1440 0 V620"/>
  </g>
  <rect x="96" y="78" width="1408" height="512" rx="40" fill="#061226" stroke="#2d5d96" stroke-width="2"/>
  <rect x="118" y="100" width="1364" height="468" rx="30" fill="url(#n-wall)"/>
  <g opacity=".5" fill="none" stroke="#bfe0ff" stroke-width="1.2">
    <path d="M118 180 H1482 M118 260 H1482 M118 340 H1482 M118 420 H1482 M118 500 H1482"/>
    <path d="M250 100 V568 M410 100 V568 M570 100 V568 M730 100 V568 M890 100 V568 M1050 100 V568 M1210 100 V568 M1370 100 V568"/>
  </g>
  <g>
    <circle cx="1180" cy="330" r="184" fill="none" stroke="url(#n-arc)" stroke-width="34" opacity=".85"/>
    <circle cx="1180" cy="330" r="118" fill="none" stroke="#ffd08a" stroke-width="2" opacity=".55"/>
    <path d="M240 470 C420 300 620 360 780 310" fill="none" stroke="#7bc4ff" stroke-width="3" opacity=".55"/>
    <path d="M240 470 C430 350 650 420 860 380" fill="none" stroke="#ff9d43" stroke-width="2" opacity=".5"/>
    <g opacity=".85">
      <rect x="250" y="170" width="140" height="8" rx="4" fill="#ffb547"/>
      <rect x="250" y="196" width="360" height="22" rx="7" fill="#dcecff" opacity=".8"/>
      <rect x="250" y="234" width="270" height="12" rx="6" fill="#9fc8ff" opacity=".42"/>
    </g>
    <g opacity=".7">
      <rect x="250" y="430" width="360" height="7" rx="3.5" fill="#8fc1ff" opacity=".5"/>
      <rect x="250" y="450" width="280" height="7" rx="3.5" fill="#8fc1ff" opacity=".35"/>
    </g>
  </g>
  <rect x="96" y="590" width="1408" height="40" rx="10" fill="#08152c" stroke="#234a7a"/>
  <rect x="112" y="600" width="132" height="20" rx="5" style="fill:var(--scene-a)"/>
  <g fill="#cfe6ff" opacity=".6"><rect x="272" y="606" width="180" height="8" rx="4"/><rect x="476" y="606" width="120" height="8" rx="4"/><rect x="620" y="606" width="220" height="8" rx="4"/><rect x="864" y="606" width="90" height="8" rx="4"/></g>
  <path d="M0 700 H1600 V900 H0Z" fill="#040a15"/>
  <path d="M120 900 C260 760 520 720 800 720 C1080 720 1340 760 1480 900Z" fill="#081326"/>
  <ellipse cx="800" cy="736" rx="300" ry="22" fill="#142d4c" opacity=".85"/>
  <g fill="#0a1830"><rect x="760" y="640" width="80" height="62" rx="15"/><rect x="720" y="694" width="160" height="34" rx="12"/></g>
  <g opacity=".5" fill="#7bb6ff"><circle cx="150" cy="140" r="3"/><circle cx="300" cy="80" r="2"/><circle cx="1390" cy="130" r="2.5"/><circle cx="1470" cy="220" r="2"/></g>
</svg>`;

    const TONES = [
    ['#e2323c','#5a0b12'], // 0  央视红
    ['#ff6b35','#8c2a08'], // 1  橙
    ['#3b82f6','#132a66'], // 2  蓝
    ['#6366f1','#221c6b'], // 3  靛
    ['#8b5cf6','#351d7a'], // 4  紫
    ['#0ea5a4','#064744'], // 5  青
    ['#ec4899','#71103c'], // 6  玫
    ['#f59e0b','#7a4a05'], // 7  琥珀
    ['#10b981','#064d33'], // 8  翠绿
    ['#06b6d4','#083f52'], // 9  湖蓝
    ['#4f7df3','#13255f'], // 10 宝蓝
    ['#d7263d','#5f0a12'], // 11 绯红
    ['#5b6cff','#1b2266'], // 12 电光蓝
    ['#2f9be0','#0c3c63'], // 13 天蓝
    ['#c084fc','#3b1a6e'], // 14 品紫
    ['#84cc16','#2e4608'], // 15 青柠
    ['#e07a5f','#5f250f'], // 16 铜橙
    ['#64748b','#1e293b']  // 17 岩灰
  ];

  /* ch(name, group, emblem, tone, [now title, start, end], [[next title, start, end]...], catchup) */
  const ch = (name, group, em, tone, now, next, catchup) => ({
    name, group, em, tone,
    now: { title: now[0], start: now[1], end: now[2] },
    next: next.map(n => ({ title: n[0], start: n[1], end: n[2] })),
    catchup: !!catchup
  });
  const CCTV = (n, extra) => ({ top: 'CCTV', main: n, ...(extra || {}) });

  const CHANNELS = [
    /* ---------------- 央视 24 ---------------- */
    ch('CCTV-1 综合','央视',CCTV('1'),0,['黄金档剧场《大江大河》第 12 集',1206,1260],[['晚间新闻',1260,1290],['航拍中国 第四季',1290,1335],['电视剧《县委大院》第 9 集',1335,1420]],true),
    ch('CCTV-2 财经','央视',CCTV('2'),7,['经济半小时',1230,1260],[['央视财经评论',1260,1290],['是真的吗',1290,1340],['消费主张',1340,1420]],true),
    ch('CCTV-3 综艺','央视',CCTV('3'),0,['综艺《国家宝藏》第四季',1220,1320],[['回声嘹亮',1320,1380],['综艺《你好生活》',1380,1450]],true),
    ch('CCTV-4 中文国际','央视',CCTV('4'),0,['中国新闻',1230,1260],[['国家记忆',1260,1290],['海峡两岸',1290,1320],['中国文艺',1320,1400]],true),
    ch('CCTV-5 体育','央视',CCTV('5'),1,['中国男篮职业联赛 · 常规赛',1175,1300],[['体育世界',1300,1320],['体育新闻',1320,1350]],true),
    ch('CCTV-5+ 体育赛事','央视',CCTV('5+'),1,['世界乒乓球职业大联盟 · 总决赛',1200,1320],[['体育新闻',1320,1350],['冠军欧洲',1350,1430]],true),
    ch('CCTV-6 电影','央视',CCTV('6'),11,['电影《流浪地球》',1215,1350],[['电影《唐人街探案》',1350,1460]],true),
    ch('CCTV-7 国防军事','央视',CCTV('7'),0,['军事纪实《逐梦强军》',1230,1260],[['防务新观察',1260,1290],['军事报道',1290,1330]],true),
    ch('CCTV-8 电视剧','央视',CCTV('8'),0,['电视剧《人世间》第 42 集',1228,1280],[['电视剧《人世间》第 43 集',1280,1332],['电视剧《人世间》第 44 集',1332,1384]],true),
    ch('CCTV-9 纪录','央视',CCTV('9'),0,['纪录片《舌尖上的中国》第四季',1230,1285],[['纪录片《大国重器》',1285,1340],['纪录《航拍中国》',1340,1400]],true),
    ch('CCTV-10 科教','央视',CCTV('10'),0,['科教《探索·发现》',1220,1265],[['百家讲坛',1265,1315],['科教《科幻地带》',1315,1370]],true),
    ch('CCTV-11 戏曲','央视',CCTV('11'),0,['戏曲《空中剧院》',1200,1320],[['梨园周刊',1320,1360],['戏曲《九州大戏台》',1360,1440]],true),
    ch('CCTV-12 社会与法','央视',CCTV('12'),0,['社会与法《一线》',1230,1270],[['法律讲堂',1270,1310],['社会与法《天网》',1310,1350]],true),
    ch('CCTV-13 新闻','央视',CCTV('13'),0,['新闻直播间',1200,1260],[['新闻 1+1',1260,1290],['环球视线',1290,1320],['24 小时',1320,1380]],true),
    ch('CCTV-14 少儿','央视',CCTV('14'),6,['动画大放映《熊出没》',1200,1260],[['大风车',1260,1290],['动画《猪猪侠》',1290,1330]],true),
    ch('CCTV-15 音乐','央视',CCTV('15'),0,['音乐《精彩音乐汇》',1230,1290],[['民歌·中国',1290,1330],['音乐《聆听时刻》',1330,1390]],true),
    ch('CCTV-16 奥林匹克','央视',CCTV('16'),0,['奥林匹克《荣誉时刻》',1230,1260],[['奥运典藏',1260,1290],['体育赛事集锦',1290,1350]],true),
    ch('CCTV-17 农业农村','央视',CCTV('17'),0,['农业农村《致富经》',1230,1260],[['乡村大舞台',1260,1320],['三农群英汇',1320,1370]],true),
    ch('CGTN','央视',CCTV('CGTN'),10,['China Today',1230,1260],[['The Point',1260,1290],['Global Watch',1290,1330]],true),
    ch('CGTN 纪录','央视',CCTV('纪录'),17,['纪录片《美丽中国》',1230,1280],[['文化中国',1280,1320],['纪录《活力源》',1320,1370]],true),
    ch('央视新闻','央视',CCTV('新闻'),0,['新闻直播间',1200,1260],[['新闻 1+1',1260,1290],['环球视线',1290,1320]],true),
    ch('央视财经','央视',CCTV('财经'),7,['经济半小时',1230,1260],[['央视财经评论',1260,1290],['是真的吗',1290,1340]],true),
    ch('央视体育','央视',CCTV('体育'),1,['中国男篮职业联赛 · 常规赛',1175,1300],[['体育世界',1300,1320],['体育新闻',1320,1350]],true),
    ch('央视少儿','央视',CCTV('少儿'),6,['动画大放映《熊出没》',1200,1260],[['大风车',1260,1290],['动画《猪猪侠》',1290,1330]],true),

    /* ---------------- 卫视 32 ---------------- */
    ch('湖南卫视','卫视',{main:'湖南'},1,['综艺《乘风破浪》第六季',1210,1320],[['金鹰独播剧场《国色芳华》',1320,1410],['你好，星期六',1410,1500]],true),
    ch('浙江卫视','卫视',{main:'浙江'},2,['综艺《奔跑吧》',1220,1320],[['中国蓝剧场《藏海传》',1320,1400],['王牌对王牌',1400,1480]],true),
    ch('江苏卫视','卫视',{main:'江苏'},11,['电视剧《北上》第 15 集',1175,1270],[['非诚勿扰',1270,1360],['电视剧《北上》第 16 集',1360,1450]],true),
    ch('东方卫视','卫视',{main:'东方'},16,['电视剧《繁花》第 28 集',1175,1260],[['东方新闻',1260,1290],['极限挑战',1290,1380],['东方剧场',1380,1460]],true),
    ch('北京卫视','卫视',{main:'北京'},10,['电视剧《南来北往》第 30 集',1175,1265],[['北京新闻',1265,1290],['档案',1290,1340],['养生堂',1340,1390]],true),
    ch('安徽卫视','卫视',{main:'安徽'},8,['电视剧《县委大院》第 18 集',1175,1280],[['综艺《家宴》',1280,1340],['安徽新闻联播',1340,1360]],true),
    ch('广东卫视','卫视',{main:'广东'},13,['纪录片《老广的味道》',1200,1260],[['广东新闻联播',1260,1290],['财经郎眼',1290,1340],['广东剧场',1340,1420]],true),
    ch('深圳卫视','卫视',{main:'深圳'},12,['直播港澳台',1200,1260],[['关键洞察力',1260,1290],['温暖在身边',1290,1350],['深圳新闻',1350,1375]],true),
    ch('山东卫视','卫视',{main:'山东'},7,['电视剧《大运河》第 12 集',1180,1275],[['山东新闻联播',1275,1300],['国学小名士',1300,1360]],false),
    ch('湖北卫视','卫视',{main:'湖北'},5,['长江剧场《大江大河》',1175,1270],[['湖北新闻',1270,1295],['非正式会谈',1295,1380]],false),
    ch('河南卫视','卫视',{main:'河南'},6,['文化综艺《唐宫夜宴》',1200,1290],[['武林风',1290,1380],['河南新闻联播',1380,1400]],false),
    ch('四川卫视','卫视',{main:'四川'},4,['电视剧《故乡，别来无恙》第 9 集',1175,1270],[['四川新闻',1270,1295],['四川剧场',1295,1380]],false),
    ch('天津卫视','卫视',{main:'天津'},3,['相声大会',1200,1290],[['天津新闻',1290,1310],['非你莫属',1310,1380]],false),
    ch('重庆卫视','卫视',{main:'重庆'},9,['电视剧《红岩》第 8 集',1180,1270],[['重庆新闻联播',1270,1290],['重庆剧场',1290,1370]],false),
    ch('河北卫视','卫视',{main:'河北'},2,['电视剧《太行山上》',1175,1270],[['河北新闻联播',1270,1295],['河北剧场',1295,1380]],false),
    ch('辽宁卫视','卫视',{main:'辽宁'},6,['小品综艺《欢乐饭米粒儿》',1200,1280],[['辽宁新闻',1280,1305],['辽宁剧场',1305,1390]],false),
    ch('吉林卫视','卫视',{main:'吉林'},9,['电视剧《冰雪之名》',1175,1270],[['吉林新闻联播',1270,1295],['吉林剧场',1295,1380]],false),
    ch('黑龙江卫视','卫视',{main:'黑龙江'},3,['电视剧《人世间》第 20 集',1170,1275],[['新闻联播',1275,1300],['相亲相爱',1300,1380]],false),
    ch('江西卫视','卫视',{main:'江西'},0,['电视剧《井冈山》',1175,1270],[['江西新闻联播',1270,1295],['江西剧场',1295,1380]],false),
    ch('东南卫视','卫视',{main:'东南'},7,['综艺《海峡新干线》',1200,1260],[['东南新闻',1260,1290],['东南剧场',1290,1370]],false),
    ch('广西卫视','卫视',{main:'广西'},8,['电视剧《山海情》第 14 集',1175,1270],[['广西新闻',1270,1295],['广西剧场',1295,1380]],false),
    ch('云南卫视','卫视',{main:'云南'},5,['纪录片《七彩云南》',1200,1260],[['云南新闻联播',1260,1290],['云南剧场',1290,1370]],false),
    ch('贵州卫视','卫视',{main:'贵州'},16,['电视剧《奢香夫人》',1180,1270],[['贵州新闻联播',1270,1290],['贵州剧场',1290,1370]],false),
    ch('陕西卫视','卫视',{main:'陕西'},11,['电视剧《平凡的世界》第 22 集',1175,1270],[['陕西新闻联播',1270,1295],['陕西剧场',1295,1380]],false),
    ch('甘肃卫视','卫视',{main:'甘肃'},7,['纪录片《河西走廊》',1200,1260],[['甘肃新闻',1260,1290],['甘肃剧场',1290,1370]],false),
    ch('宁夏卫视','卫视',{main:'宁夏'},4,['电视剧《山海情》第 20 集',1175,1270],[['宁夏新闻联播',1270,1295],['宁夏剧场',1295,1380]],false),
    ch('青海卫视','卫视',{main:'青海'},9,['纪录片《三江源》',1200,1260],[['青海新闻联播',1260,1290],['青海剧场',1290,1370]],false),
    ch('新疆卫视','卫视',{main:'新疆'},13,['电视剧《山海情》第 22 集',1175,1270],[['新疆新闻联播',1270,1295],['新疆剧场',1295,1380]],false),
    ch('海南卫视','卫视',{main:'海南'},6,['综艺《大使家宴》',1200,1260],[['海南新闻联播',1260,1290],['海南剧场',1290,1370]],false),
    ch('内蒙古卫视','卫视',{main:'内蒙古'},5,['纪录片《马背上的民族》',1200,1260],[['内蒙古新闻联播',1260,1290],['内蒙古剧场',1290,1370]],false),
    ch('山西卫视','卫视',{main:'山西'},7,['电视剧《乔家大院》第 18 集',1175,1270],[['山西新闻联播',1270,1295],['山西剧场',1295,1380]],false),
    ch('西藏卫视','卫视',{main:'西藏'},10,['纪录片《天上西藏》',1200,1260],[['西藏新闻联播',1260,1290],['西藏剧场',1290,1370]],false),

    /* ---------------- 其他 1 ---------------- */
    ch('CETV-1 中国教育','其他',{top:'CETV',main:'1'},5,['纪录片《教育强国》',1200,1260],[['中国教育新闻',1260,1290],['名师讲堂',1290,1350]],false)
  ];
  CHANNELS.forEach((c, i) => { c.num = i + 1; });

  const PRE = {
    '央视': [['朝闻天下',150],['生活圈',55],['上午剧场《父母爱情》',150],['新闻30分',30],['今日说法',45],['下午剧场《人世间》',180],['第一动画乐园',90]],
    '卫视': [['早间剧场',110],['生活晨报',50],['上午剧场',130],['午间新闻',40],['动画剧场',70]],
    '其他': [['早间课堂',120],['名师讲堂',90],['午间新闻',30],['纪录片',90],['下午课堂',120],['教育新闻',30]]
  };
  const AFTER = {
    '央视': [['午间剧场《父母爱情》',100],['今日说法',45],['下午剧场《人世间》',150],['第一动画乐园',65]],
    '卫视': [['下午剧场',140],['动画剧场',70],['傍晚剧场',90],['晚间新闻',30],['黄金剧场',30]],
    '其他': [['午间课堂',60],['纪录片',90],['下午课堂',120],['教育新闻',30],['傍晚课堂',60]]
  };
  const LATE = {
    '央视': ['晚间剧场','新闻联播','焦点访谈','黄金档剧场'],
    '卫视': ['晚间剧场','省级新闻联播','黄金剧场','晚间综艺'],
    '其他': ['晚间课堂','教育新闻','纪录片','名师讲堂']
  };
  const TAIL = {
    '央视': ['晚间新闻','航拍中国','电视剧','纪录片','午夜剧场'],
    '卫视': ['晚间剧场','综艺重播','午夜剧场'],
    '其他': ['教育新闻','纪录片','课堂重播']
  };

  /* 节目单：今天按 now / next + 模板填充；其它日期用模板生成一整天 */
  function buildDaySchedule(c, offset) {
    const pre = PRE[c.group] || PRE['卫视'];
    const after = AFTER[c.group] || AFTER['卫视'];
    const late = LATE[c.group] || LATE['卫视'];
    const tail = TAIL[c.group] || TAIL['卫视'];
    const items = [];
    /* 06:00–12:00 早间模板 / 12:00–18:00 午后模板 / 18:00 起晚间模板 */
    function fillBefore(startT) {
      let t = 360, pi = 0, ai = 0, li = 0;
      while (t < startT) {
        let title, dur;
        if (t < 720) { const p = pre[pi % pre.length]; title = p[0]; dur = p[1]; pi++; }
        else if (t < 1080) { const a = after[ai % after.length]; title = a[0]; dur = a[1]; ai++; }
        else { title = late[li % late.length]; dur = [45, 30, 30, 60][li % 4]; li++; }
        const end = Math.min(t + dur, startT);
        items.push({ start: t, end, title });
        t = end;
      }
    }
    if (offset === 0) {
      fillBefore(c.now.start);
      items.push({ start: c.now.start, end: c.now.end, title: c.now.title });
      for (const n of c.next) items.push({ start: n.start, end: n.end, title: n.title });
      let tt = c.next.length ? c.next[c.next.length - 1].end : c.now.end;
      let j = 0;
      while (tt < 1440 + 60) {
        const dur = [45, 55, 60][j % 3];
        const end = Math.min(tt + dur, 1440 + 60);
        items.push({ start: tt, end, title: tail[j % tail.length] });
        tt = end; j++;
      }
      return items;
    }
    fillBefore(1440);
    return items;
  }

  function itemState(item, offset) {
    if (offset < 0) return 'past';
    if (offset > 0) return 'future';
    if (item.end <= NOW) return 'past';
    if (item.start <= NOW && NOW < item.end) return 'live';
    return 'future';
  }

  function dateFor(offset) { const d = new Date(); d.setHours(12, 0, 0, 0); d.setDate(d.getDate() + offset); return d; }
  function dayLabel(offset) {
    if (offset === 0) return '今天';
    if (offset === -1) return '昨天';
    if (offset === 1) return '明天';
    const d = dateFor(offset); return pad2(d.getMonth() + 1) + '-' + pad2(d.getDate());
  }
  function dateTitle(offset) { const d = dateFor(offset); return `${d.getMonth() + 1}月${d.getDate()}日 · ${WD[d.getDay()]}`; }


  /* 演示用线路：部分频道 2 条线路，其余 1 条（实际由 m3u 同名多地址合并得到） */
  const TWO_LINE = new Set([1, 5, 6, 25, 26, 27]);
  CHANNELS.forEach(c => {
    const base = { host: '127.0.0.1', quality: '1080P', speed: '2.4 Mbps', url: `http://127.0.0.1:8080/live/ch${pad2(c.num)}.m3u8` };
    c.lines = TWO_LINE.has(c.num)
      ? [base, { host: 'm3u.002397.xyz', quality: '720P', speed: '1.6 Mbps', url: `https://m3u.002397.xyz/live/ch${pad2(c.num)}.m3u8` }]
      : [base];
    c.catchup = !!c.catchup;
    if (c.tone === 1 && !/体育|湖南/.test(c.name)) { /* 保留数据原色 */ }
  });

  function dayShort(offset) {
    if (offset === 0) return '今天';
    if (offset === -1) return '昨天';
    if (offset === 1) return '明天';
    const d = dateFor(offset);
    return `${d.getMonth() + 1}月${d.getDate()}日`;
  }

  /* ============================================================
     状态与计时器
     ============================================================ */
  const state = {
    mode: 'portrait',
    channelIndex: 0,
    sourceIndex: 0,
    paused: false,
    buffering: false,
    error: null,
    replay: null,
    favorites: new Set([1, 5, 25]),
    panel: null,              // null | channels | epg | settings
    channelGroup: '',         // '' = 全部
    channelQuery: '',
    channelCursor: 1,
    epgDayOffset: 0,
    epgCursor: null,
    epgLoading: false,
    settingCursor: 0,
    numberBuffer: '',
    controlsVisible: true,
    toast: '',
    showTime: true,
    showSpeed: true,
    showResolution: true,
    autoFallback: true
  };
  let toastTimer = null, zapTimer = null, hideTimer = null, epgTimer = null, bufferTimer = null, retryTimer = null, numTimer = null, feedTimer = null;
  let lastPointerMove = 0;
  let railKey = '';

  function cur() { return CHANNELS[state.channelIndex] || CHANNELS[0]; }
  function curLine() { const c = cur(); return c.lines[state.sourceIndex] || c.lines[0]; }
  function sourceLabelFor(c) { return c.lines.length > 1 ? `线路 ${state.sourceIndex + 1}/${c.lines.length}` : '线路 1'; }
  function groupsOf() { return ['央视', '卫视', '其他'].filter(g => CHANNELS.some(c => c.group === g)); }
  function filteredChannels() {
    const kw = state.channelQuery.trim().toLowerCase();
    return CHANNELS.filter(c => {
      if (state.channelGroup && c.group !== state.channelGroup) return false;
      if (kw && !(c.name.toLowerCase().includes(kw) || c.group.toLowerCase().includes(kw))) return false;
      return true;
    });
  }

  /* ============================================================
     动力 / 计时辅助
     ============================================================ */
  function clearEpgTimer() { clearTimeout(epgTimer); epgTimer = null; }
  function clearBufferTimer() { clearTimeout(bufferTimer); bufferTimer = null; }
  function clearRetryTimer() { clearTimeout(retryTimer); retryTimer = null; }
  function clearNumber() {
    if (!state.numberBuffer) return;
    clearTimeout(numTimer); numTimer = null;
    state.numberBuffer = '';
    hideNum();
  }
  function cancelAutoHide() { clearTimeout(hideTimer); hideTimer = null; }

  function showControls() {
    if (state.mode === 'portrait') return;
    if (!state.controlsVisible) { state.controlsVisible = true; sync(); }
    scheduleAutoHide();
  }
  function scheduleAutoHide() {
    cancelAutoHide();
    if (state.mode === 'portrait' || state.panel || state.paused || state.buffering || state.error || !state.controlsVisible) return;
    hideTimer = setTimeout(() => {
      if (state.panel || state.paused || state.buffering || state.error || !state.controlsVisible) return;
      state.controlsVisible = false;
      sync();
    }, AUTO_HIDE_MS);
  }
  function toggleControls() {
    if (state.mode === 'portrait' || state.panel) return;
    clearNumber(false);
    if (state.paused || state.buffering || state.error) { showControls(); return; }
    if (state.controlsVisible) {
      state.controlsVisible = false;
      cancelAutoHide();
      sync();
    } else {
      state.controlsVisible = true;
      sync();
      scheduleAutoHide();
    }
  }

  /* ============================================================
     主同步：把 state 映射到两套 DOM
     ============================================================ */
  function emblemHTML(c, cls) {
    const tone = TONES[c.tone] || TONES[0];
    const main = c.em.main;
    let mc = 'em-main';
    if (main.length === 2) mc += ' m2';
    else if (main.length >= 3) mc += ' m3';
    return `<span class="emblem ${cls || ''}" style="--a:${tone[0]};--b:${tone[1]};--a-rgb:${toRgb(tone[0])}" aria-hidden="true">${c.em.top ? `<span class="em-top">${esc(c.em.top)}</span>` : ''}<span class="${mc}">${esc(main)}</span></span>`;
  }

  function zapHTML(c, emblemCls) {
    const pct = Math.round(progressOf(c.now) * 100);
    return `${emblemHTML(c, emblemCls)}<span class="zap-main"><small>CH ${pad2(c.num)} · ${esc(c.group)}</small><b>${esc(c.name)}</b><span>${esc(c.now.title)}</span><span class="zap-prog"><i style="width:${pct}%"></i></span></span>`;
  }
  function showZap(c) {
    $('#ppZap').innerHTML = zapHTML(c, 'em-sm');
    $('#tvZap').innerHTML = zapHTML(c, 'em-lg');
    $('#ppZap').classList.add('show');
    $('#tvZap').classList.add('show');
    clearTimeout(zapTimer);
    zapTimer = setTimeout(() => {
      $('#ppZap').classList.remove('show');
      $('#tvZap').classList.remove('show');
    }, 1700);
  }
  function sceneFor(c) {
    if (/体育|奥林匹克/.test(c.name)) return 'stadium';
    if (/新闻|财经|CGTN/.test(c.name)) return 'studio';
    if (c.group === '卫视') return 'city';
    return 'road';
  }
  function applyFeed(c) {
    const tone = TONES[c.tone] || TONES[0];
    $$('.feed').forEach(f => {
      f.dataset.scene = sceneFor(c);
      f.style.setProperty('--scene-a', tone[0]);
      f.style.setProperty('--scene-b', tone[1]);
    });
  }
  function flashFeed() {
    $$('.feed').forEach(f => { f.classList.remove('switching'); void f.offsetWidth; f.classList.add('switching'); });
    clearTimeout(feedTimer);
    feedTimer = setTimeout(() => $$('.feed').forEach(f => f.classList.remove('switching')), 540);
  }

  function sync() {
    const c = cur();
    const line = curLine();
    const rep = state.replay;
    const lc = c.lines.length;
    const pct = Math.round(progressOf(c.now) * 100);
    const remain = Math.max(0, Math.ceil(c.now.end - NOW));
    const pill = state.error ? { cls: 'error', text: '直播中断' }
      : state.buffering ? { cls: 'buffering', text: '缓冲中' }
      : state.paused ? { cls: 'paused', text: '已暂停' }
      : rep ? { cls: 'replay', text: '回看' } : { cls: '', text: 'LIVE' };
    const srcLabel = sourceLabelFor(c);
    const nextText = rep
      ? `${fmt(c.now.start)} ${c.now.title}`
      : (c.next.length ? c.next.slice(0, 2).map(n => `${fmt(n.start)} ${n.title}`).join(' · ') : '暂无预告');
    const binds = {
      chName: c.name,
      eyebrow: `${rep ? 'REPLAY' : 'ON AIR'} · ${c.group} · CH ${pad2(c.num)}`,
      chNum: pad2(c.num),
      chTotal: String(CHANNELS.length),
      chCountShort: `${CHANNELS.length} 频道`,
      tvMeta: `CH ${pad2(c.num)} · ${c.group}` + (rep ? ' · 回看' : (lc > 1 ? ` · 线路 ${state.sourceIndex + 1}/${lc}` : '')),
      nowTag: rep ? '回看中' : '正在播出',
      nowTitle: rep ? rep.title : c.now.title,
      nowStart: fmt(rep ? rep.start : c.now.start),
      nowEnd: fmt(rep ? rep.end : c.now.end),
      nowRange: rep ? `${dayShort(rep.dayOffset)} ${fmt(rep.start)} — ${fmt(rep.end)}` : `${fmt(c.now.start)} — ${fmt(c.now.end)}`,
      nowPct: rep ? '回看节目 · 已播完' : `已播 ${pct}% · 剩 ${remain} 分`,
      nextTag: rep ? '正在直播' : '接下来',
      nextText,
      clock: fmt(NOW),
      dateTitle: dateTitle(0),
      resolution: line.quality,
      speed: line.speed,
      sourceLabel: srcLabel,
      sourceShort: lc > 1 ? `${state.sourceIndex + 1}/${lc}` : '1',
      sourceFull: `直播源 ${line.host} · ${srcLabel}`,
      sigText: state.error ? '信号中断' : state.buffering ? '缓冲中…' : state.paused ? '已暂停' : rep ? '回看画面' : '信号稳定',
      bufferSub: `${srcLabel} · 正在连接${state.autoFallback ? ' · 超时 2 秒自动换源' : ' · 自动换源已关闭'}`,
      errorSub: state.error ? `${srcLabel} · ${state.error}` : '',
      railGroup: c.group
    };
    $$('[data-bind]').forEach(el => {
      const v = binds[el.dataset.bind];
      if (v !== undefined) el.textContent = v;
    });

    $$('.pp-screen, .tv-screen').forEach(el => {
      el.classList.toggle('is-paused', state.paused);
      el.classList.toggle('is-buffering', state.buffering);
      el.classList.toggle('is-error', !!state.error);
      el.classList.toggle('is-replay', !!rep);
    });
    const tv = $('#tvScreen');
    if (tv) {
      tv.classList.toggle('controls-off', !state.controlsVisible);
      tv.classList.toggle('controls-on', state.controlsVisible);
    }

    $$('[data-livepill]').forEach(el => {
      el.classList.remove('replay', 'paused', 'buffering', 'error');
      if (pill.cls) el.classList.add(pill.cls);
    });
    $$('[data-livepill-text]').forEach(el => { el.textContent = pill.text; });
    $$('[data-source-label]').forEach(el => { el.textContent = srcLabel; });
    $$('[data-pause-icon]').forEach(el => { el.innerHTML = state.paused ? ICON.play : ICON.pause; });
    $$('[data-pause-label]').forEach(el => { el.textContent = state.paused ? '继续' : '暂停'; });
    $$('[data-act="toggle-pause"]').forEach(el => { if (el.classList.contains('tv-act') || el.getAttribute('aria-label')) el.setAttribute('aria-label', state.paused ? '继续播放' : '暂停直播'); });

    $$('[data-show]').forEach(el => {
      const k = el.dataset.show;
      el.hidden = !(k === 'time' ? state.showTime : k === 'speed' ? state.showSpeed : state.showResolution);
    });

    $$('[data-main-fav]').forEach(b => {
      const fav = state.favorites.has(c.num);
      b.dataset.num = String(c.num);
      b.classList.toggle('on', fav);
      b.setAttribute('aria-pressed', String(fav));
      b.setAttribute('aria-label', fav ? `取消收藏 ${c.name}` : `收藏 ${c.name}`);
      const slot = b.querySelector('[data-fav-slot]');
      if (slot) slot.innerHTML = fav ? ICON.starOn : ICON.star;
    });
    $$('[data-emblem]').forEach(el => { el.innerHTML = emblemHTML(c, 'em-md'); });
    $$('[data-feedbug]').forEach(el => {
      const isTv = el.classList.contains('tv-feedbug');
      el.innerHTML = `${emblemHTML(c, isTv ? 'em-sm' : 'em-xs')}<span class="feedbug-name">${esc(c.name)}</span>${isTv ? `<small>${rep ? '回看' : '直播'} · 演示画面</small>` : ''}`;
    });
    $$('[data-liveback]').forEach(el => { el.hidden = !rep; });
    $$('[data-error-switchline]').forEach(el => {
      el.hidden = lc <= 1;
      if (lc > 1) el.textContent = `切换线路 ${((state.sourceIndex + 1) % lc) + 1}/${lc}`;
    });
    $$('[data-prog-fill]').forEach(el => { el.style.width = pct + '%'; });
    $$('[data-prog-dot]').forEach(el => { el.style.left = pct + '%'; });

    applyFeed(c);
    const rk = `${c.num}|${c.group}|${Array.from(state.favorites).sort((a, b) => a - b).join(',')}`;
    if (rk !== railKey) { railKey = rk; renderRail(); }

    $$('[data-toast]').forEach(el => {
      if (state.toast) { el.textContent = state.toast; el.classList.add('show'); }
      else el.classList.remove('show');
    });
  }

  function renderRail() {
    const c = cur();
    const list = CHANNELS.filter(x => x.group === c.group);
    const rail = $('#ppRail');
    if (!rail) return;
    rail.innerHTML = list.map(x => {
      const fav = state.favorites.has(x.num);
      return `<button type="button" class="rail-card${x.num === c.num ? ' on' : ''}" data-act="rail-channel" data-num="${x.num}" aria-pressed="${x.num === c.num}" aria-label="${esc(x.name)}${x.num === c.num ? '，当前频道' : ''}">
        ${emblemHTML(x, 'em-sm')}
        <span class="rail-main"><b>${esc(x.name)}</b><small>CH ${pad2(x.num)}${fav ? ' · ★' : ''}</small></span>
      </button>`;
    }).join('');
    renderSched(c);
  }
  function renderSched(c) {
    const el = $('#ppSched');
    if (!el) return;
    const list = (c.next || []).slice(0, 3);
    el.innerHTML = list.length
      ? list.map((n, i) => `<button type="button" class="sched-row" data-act="open-epg" aria-label="查看节目单：${esc(n.title)}">
          <span class="sched-time">${fmt(n.start)}</span>
          <span class="sched-title">${esc(n.title)}</span>
          <span class="sched-tag">${i === 0 ? '接下来' : '稍后'}</span>
        </button>`).join('')
      : '<div class="sched-empty">暂无后续节目预告 · 打开节目单查看</div>';
  }
  function centerRail() {
    requestAnimationFrame(() => {
      const rail = $('#ppRail');
      const on = rail && rail.querySelector('.rail-card.on');
      if (!rail || !on || !on.offsetParent) return;
      rail.scrollLeft = Math.max(0, on.offsetLeft - rail.clientWidth / 2 + on.clientWidth / 2);
    });
  }

  /* ============================================================
     弹层 / 抽屉
     ============================================================ */
  function drawerHead(eyebrow, title, sub) {
    return `<div class="drawer-head"><div><div class="eyebrow"><span class="dot"></span>${eyebrow}</div><h2>${title}</h2>${sub ? `<div class="drawer-sub">${sub}</div>` : ''}</div><button type="button" class="iconbtn" data-act="close-panel" aria-label="关闭面板">${ICON.close}</button></div>`;
  }
  function chRowHTML(c, cls) {
    const on = c.num === cur().num;
    const fav = state.favorites.has(c.num);
    return `<div class="ch-row${on ? ' on' : ''}${cls || ''}" role="button" tabindex="0" data-act="drawer-channel" data-num="${c.num}" aria-label="${esc(c.name)}，${esc(c.group)}${on ? '，正在播放' : ''}">
      <span class="ch-num">${pad2(c.num)}</span>${emblemHTML(c, 'em-sm')}
      <span class="ch-row-main"><b>${esc(c.name)}</b><small>${esc(c.group)}${on ? ' · 正在播出' : ''}</small></span>
      ${on ? '<span class="onair"><i></i>ON AIR</span>' : ''}
      <button type="button" class="row-star${fav ? ' on' : ''}" data-act="fav" data-num="${c.num}" aria-label="${fav ? '取消收藏' : '收藏'} ${esc(c.name)}" aria-pressed="${fav}">${fav ? ICON.starOn : ICON.star}</button>
    </div>`;
  }
  function channelRowsHTML() {
    const list = filteredChannels();
    if (!list.length) {
      const kw = state.channelQuery.trim();
      return `<div class="drawer-empty"><b>没有匹配的频道</b>${kw ? `没有找到包含「${esc(kw)}」的频道` : '当前分组里还没有频道'}<br><button type="button" class="btn-ghost" data-act="clear-ch-search">清空搜索</button></div>`;
    }
    if (state.channelCursor == null || !list.some(c => c.num === state.channelCursor)) {
      state.channelCursor = list.some(c => c.num === cur().num) ? cur().num : list[0].num;
    }
    return list.map(c => chRowHTML(c, c.num === state.channelCursor ? ' cursor' : '')).join('');
  }
  function channelsHTML() {
    const c = cur();
    const groups = ['', ...groupsOf()];
    const tabs = groups.map(g => {
      const label = g || '全部';
      const n = g ? CHANNELS.filter(x => x.group === g).length : CHANNELS.length;
      return `<button type="button" class="gtab${state.channelGroup === g ? ' on' : ''}" data-act="group" data-group="${esc(g)}" aria-pressed="${state.channelGroup === g}">${label}<i>${n}</i></button>`;
    }).join('');
    return `<div class="drawer-inner">
      ${drawerHead('LIVE CHANNELS', '切换频道', `${CHANNELS.length} 个频道 · ${groupsOf().length} 个分组 · 当前 #${pad2(c.num)}`)}
      <div class="drawer-tools">
        <div class="ch-search"><span data-icon="search"></span><input class="ch-search-input" type="search" placeholder="搜索频道 / 分组" value="${esc(state.channelQuery)}" autocomplete="off" spellcheck="false" aria-label="搜索频道"><button type="button" class="ch-clear" data-act="clear-ch-search" ${state.channelQuery ? '' : 'hidden'} aria-label="清空搜索">×</button></div>
        <div class="group-tabs">${tabs}</div>
      </div>
      <div class="drawer-body"><div class="ch-list">${channelRowsHTML()}</div></div>
      <div class="drawer-foot"><span>点按频道立即切换 · 星标直接收藏</span><span class="kbd-hint">↑↓ 选择 · ←→ 切分组 · Enter 切换 · Esc 关闭</span></div>
    </div>`;
  }
  function renderChannelList() {
    const html = channelRowsHTML();
    $$('.drawer-body').forEach(body => {
      if (body.closest('#ppSheet, #tvDrawer') && body.querySelector('.ch-list')) body.innerHTML = `<div class="ch-list">${html}</div>`;
    });
    $$('.ch-clear').forEach(b => { b.hidden = !state.channelQuery; });
    hydrateIcons();
    requestAnimationFrame(scrollCursorIntoView);
  }
  function epgRowHTML(it, i, c, day) {
    const st = itemState(it, day);
    const pct = Math.round(progressOf(it) * 100);
    let right = '';
    if (st === 'live') right = '<span class="epg-tag live"><i></i>LIVE</span>';
    else if (st === 'past') right = c.catchup ? `<button type="button" class="ereplay" data-act="epg-replay" data-idx="${i}">回看</button>` : '<span class="epast">已播</span>';
    else right = '<span class="efuture">预告</span>';
    return `<div class="epg-row ${st}${state.epgCursor === i ? ' cursor' : ''}" role="button" tabindex="0" data-act="epg-row" data-idx="${i}" aria-label="${fmt(it.start)} ${esc(it.title)}">
      <span class="epg-time"><b>${fmt(it.start)}</b><span>${fmt(it.end)}</span></span>
      <span class="epg-main"><span class="epg-title">${esc(it.title)}</span>${st === 'live' ? `<span class="epg-prog"><i style="width:${pct}%"></i></span>` : ''}</span>
      ${right}
    </div>`;
  }
  function epgHTML() {
    const c = cur();
    const day = state.epgDayOffset;
    const items = buildDaySchedule(c, day);
    const liveIdx = day === 0 ? items.findIndex(it => itemState(it, 0) === 'live') : -1;
    const liveItem = liveIdx >= 0 ? items[liveIdx] : null;
    const days = [-3, -2, -1, 0, 1, 2, 3];
    const pills = days.map(o => `<button type="button" class="day-pill${o === day ? ' on' : ''}" data-act="epg-day" data-day="${o}" aria-pressed="${o === day}">${dayLabel(o)}</button>`).join('');
    let body;
    if (state.epgLoading) {
      body = `<div class="epg-loading-note">正在加载 ${esc(c.name)} 的节目单…</div>` + Array.from({ length: 5 }).map(() => '<div class="epg-skel"><i class="s1"></i><i class="s2"></i><i class="s3"></i></div>').join('');
    } else if (!items.length) {
      body = '<div class="drawer-empty"><b>暂无节目单</b>该日期暂无节目单数据</div>';
    } else {
      body = items.map((it, i) => epgRowHTML(it, i, c, day)).join('');
    }
    const meta = `<span>${dateTitle(day)}</span><span>${liveItem ? '正在播出：' + esc(liveItem.title) : (day < 0 ? '历史节目' : day > 0 ? '节目预告' : '暂无正在播出')}</span>`;
    return `<div class="drawer-inner">
      ${drawerHead('PROGRAM GUIDE', '节目单', '')}
      <div class="epg-chline">${emblemHTML(c, 'em-sm')}<div style="min-width:0;flex:1"><b>${esc(c.name)}</b><small>${esc(c.group)} · CH ${pad2(c.num)}${c.catchup ? ' · 支持回看' : ' · 不支持回看'}</small></div></div>
      <div class="day-strip">${pills}</div>
      <div class="epg-meta">${meta}</div>
      <div class="drawer-body"><div class="epg-list">${body}</div></div>
      <div class="drawer-foot"><span>${c.catchup ? '支持 7 天回看 · 往期节目点「回看」' : '该频道暂不支持回看'}</span><span class="kbd-hint">↑↓ 选择 · ←→ 换天 · Enter 确认 · Esc 关闭</span></div>
    </div>`;
  }
  function settingsHTML() {
    const c = cur();
    const n = c.lines.length;
    state.settingCursor = clamp(state.settingCursor, 0, n + 7);
    let k = 0;
    const kc = extra => `krow${extra ? ' ' + extra : ''}${k === state.settingCursor ? ' cursor' : ''}`;
    const lines = c.lines.map((l, i) => {
      const cls = kc(`line-row${i === state.sourceIndex ? ' on' : ''}`); k++;
      return `<button type="button" class="${cls}" data-act="pick-line" data-line="${i}" aria-pressed="${i === state.sourceIndex}">
        <span class="radio"></span>
        <span class="line-main"><b>线路 ${i + 1}<span class="line-q">${esc(l.quality)}</span>${i === state.sourceIndex ? '<span class="line-cur">● 当前</span>' : ''}</b><small>${esc(l.host)} · ${esc(l.url)}</small></span>
      </button>`;
    }).join('');
    const trow = (on, act, label, sub) => {
      const cls = kc(`toggle-row${on ? ' on' : ''}`); k++;
      return `<button type="button" class="${cls}" data-act="${act}" aria-pressed="${on}"><span><b>${label}</b><small>${sub}</small></span><span class="switch"></span></button>`;
    };
    const toggles = [
      trow(state.showTime, 'toggle-time', '显示时钟', '电视 / 横屏右上角的当前时间'),
      trow(state.showSpeed, 'toggle-speed', '显示网速', '叠加层里的实时码率（演示值）'),
      trow(state.showResolution, 'toggle-resolution', '显示分辨率', '叠加层里的画质标识（演示值）'),
      trow(state.autoFallback, 'toggle-autofallback', '缓冲超时自动换线路', '演示：2 秒后自动尝试下一条线路')
    ].join('');
    const demo = [['sim-buffer', '模拟缓冲超时'], ['sim-error', '模拟播放失败'], ['sim-ready', '恢复正常']].map(([act, label]) => {
      const cls = kc(''); k++;
      return `<button type="button" class="${cls}" data-act="${act}">${label}</button>`;
    }).join('');
    return `<div class="drawer-inner">
      ${drawerHead('LIVE SETTINGS', '播放设置', `${esc(c.name)} · ${n} 条线路 · 直播叠加与容错`)}
      <div class="drawer-body">
        <section class="set-block">
          <div class="set-title">线路 <span>${n} 条${n > 1 ? ' · 播放中 ←→ 可快速切换' : ' · 当前频道只有一条'}</span></div>
          ${lines}
          <div class="set-note">换线路会重新连接当前频道；同一个频道名在多个直播源出现时，会合并成多条线路。</div>
        </section>
        <section class="set-block">
          <div class="set-title">直播叠加 <span>对应 TVBox LIVE_SHOW_*</span></div>
          ${toggles}
        </section>
        <section class="set-block demo-block">
          <div class="set-title">演示状态 <span>仅 demo 用</span></div>
          <div class="demo-btns">${demo}</div>
          <div class="demo-note">用来预览缓冲 / 播放失败 / 恢复三态：缓冲会在 2 秒后按上面的「自动换线路」开关处理；错误态提供重试、切线路、上一台。</div>
        </section>
      </div>
      <div class="drawer-foot"><span>演示配置不写入真实偏好</span><span class="kbd-hint">↑↓ 选择 · Enter 确认 · Esc 关闭</span></div>
    </div>`;
  }
  function drawerHTML() {
    if (state.panel === 'channels') return channelsHTML();
    if (state.panel === 'epg') return epgHTML();
    if (state.panel === 'settings') return settingsHTML();
    return '';
  }
  function scrollCursorIntoView() {
    const scope = state.mode === 'portrait' ? '#ppSheet' : '#tvDrawer';
    const el = $(`${scope} .cursor`) || $(`${scope} .epg-row.live`);
    if (el) el.scrollIntoView({ block: 'nearest', inline: 'nearest' });
  }
  function renderDrawer() {
    const open = !!state.panel;
    const ppLayer = $('#ppLayer');
    const tvDrawer = $('#tvDrawer');
    const scam = $('.drawer-scrim');
    if (ppLayer) { ppLayer.classList.toggle('open', open); ppLayer.setAttribute('aria-hidden', String(!open)); }
    if (tvDrawer) { tvDrawer.classList.toggle('open', open); tvDrawer.classList.toggle('left', state.panel === 'channels'); }
    if (scam) scam.classList.toggle('open', open);
    $$('.pp-screen, .tv-screen').forEach(el => el.classList.toggle('panel-open', open));
    const html = open ? drawerHTML() : '';
    const ppSheet = $('#ppSheet');
    if (ppSheet) ppSheet.innerHTML = html;
    if (tvDrawer) tvDrawer.innerHTML = html;
    hydrateIcons();
    if (open) requestAnimationFrame(() => { scrollCursorIntoView(); });
  }

  /* ============================================================
     动作
     ============================================================ */
  function showToast(msg) {
    state.toast = msg || '';
    sync();
    clearTimeout(toastTimer);
    if (msg) toastTimer = setTimeout(() => { state.toast = ''; sync(); }, 2300);
  }

  function switchChannel(num, opts) {
    opts = opts || {};
    const idx = CHANNELS.findIndex(c => c.num === num);
    if (idx < 0) return;
    clearNumber();
    clearBufferTimer();
    clearRetryTimer();
    clearEpgTimer();
    state.channelIndex = idx;
    state.sourceIndex = 0;
    state.replay = null;
    state.paused = false;
    state.buffering = false;
    state.error = null;
    state.epgDayOffset = 0;
    state.epgCursor = null;
    state.epgLoading = false;
    const c = CHANNELS[idx];
    flashFeed();
    showZap(c);
    sync();
    if (state.mode === 'portrait') centerRail();
    if (state.panel === 'channels') { /* caller closes the drawer after picking */ }
    else if (state.panel === 'epg') renderDrawer();
    if (opts.showControls !== false) showControls();
  }
  function switchChannelBy(delta) {
    if (state.mode === 'portrait') return;
    clearNumber();
    const next = ((state.channelIndex + delta) % CHANNELS.length + CHANNELS.length) % CHANNELS.length;
    switchChannel(CHANNELS[next].num);
  }
  function pickChannelFromDrawer(num) {
    switchChannel(num);
    closePanel();
  }

  function setLine(idx, opts) {
    opts = opts || {};
    const c = cur();
    const n = c.lines.length;
    if (n <= 1) {
      if (!opts.silentToast) showToast('当前频道只有 1 条线路');
      return false;
    }
    const safe = ((idx % n) + n) % n;
    if (safe === state.sourceIndex && !opts.force) {
      if (!opts.silentToast) showToast(`已是 ${sourceLabelFor(c)}`);
      return false;
    }
    clearBufferTimer();
    clearRetryTimer();
    state.sourceIndex = safe;
    state.replay = null;
    state.paused = false;
    state.error = null;
    state.buffering = false;
    const line = c.lines[safe];
    if (!opts.silentToast) showToast(`已切换 ${sourceLabelFor(c)} · ${line.quality} · ${line.host}`);
    if (state.panel === 'settings') { renderDrawer(); }
    sync();
    showControls();
    return true;
  }
  function switchLineCycle() {
    const c = cur();
    if (c.lines.length <= 1) { showToast('当前频道只有 1 条线路'); return; }
    setLine(state.sourceIndex + 1, { force: true });
  }

  function togglePause() {
    if (state.error || state.buffering) return;
    if (state.mode === 'portrait') clearNumber();
    state.paused = !state.paused;
    if (state.paused) { state.controlsVisible = true; cancelAutoHide(); }
    sync();
    if (state.paused) showControls(); else { showControls(); }
  }

  function toggleFavorite(num) {
    const c = CHANNELS.find(x => x.num === num);
    if (!c) return;
    if (state.favorites.has(num)) {
      state.favorites.delete(num);
      showToast(`已取消收藏 ${c.name}`);
    } else {
      state.favorites.add(num);
      showToast(`已收藏 ${c.name}`);
    }
    if (state.panel === 'channels') renderChannelList();
    sync();
  }

  function openPanel(kind) {
    clearNumber();
    cancelAutoHide();
    clearEpgTimer();
    if (kind === 'channels') {
      state.channelGroup = '';
      state.channelQuery = '';
      state.channelCursor = cur().num;
    } else if (kind === 'epg') {
      state.epgDayOffset = 0;
      state.epgCursor = null;
      state.epgLoading = true;
    } else if (kind === 'settings') {
      state.settingCursor = 0;
    }
    state.panel = kind;
    state.controlsVisible = true;
    sync();
    renderDrawer();
    if (kind === 'epg') {
      epgTimer = setTimeout(finishEpgLoad, EPG_LOAD_MS);
    }
  }
  function closePanel() {
    clearEpgTimer();
    state.epgLoading = false;
    state.panel = null;
    renderDrawer();
    sync();
    if (state.mode !== 'portrait') showControls();
  }
  function finishEpgLoad() {
    epgTimer = null;
    if (state.panel !== 'epg') return;
    state.epgLoading = false;
    const items = buildDaySchedule(cur(), state.epgDayOffset);
    if (state.epgCursor == null || state.epgCursor >= items.length) {
      if (state.epgDayOffset === 0) {
        const live = items.findIndex(it => itemState(it, 0) === 'live');
        state.epgCursor = Math.max(0, live);
      } else if (state.epgDayOffset < 0) {
        state.epgCursor = Math.max(0, items.length - 1);
      } else {
        state.epgCursor = 0;
      }
    }
    renderDrawer();
  }
  function setEpgDay(day) {
    clearEpgTimer();
    state.epgDayOffset = clamp(day, -3, 3);
    state.epgLoading = true;
    state.epgCursor = null;
    renderDrawer();
    epgTimer = setTimeout(finishEpgLoad, EPG_LOAD_MS);
  }
  function shiftEpgDay(delta) {
    setEpgDay(state.epgDayOffset + delta);
  }
  function startReplay(item) {
    const c = cur();
    if (!item || !c.catchup) { showToast('该频道暂不支持回看'); return; }
    clearBufferTimer();
    clearRetryTimer();
    clearNumber();
    state.replay = { title: item.title, start: item.start, end: item.end, dayOffset: state.epgDayOffset };
    state.paused = false;
    state.buffering = false;
    state.error = null;
    closePanel();
    showToast(`正在回看：${item.title}`);
    sync();
    showControls();
  }
  function handleEpgRow(idx) {
    if (state.epgLoading) return;
    const c = cur();
    const day = state.epgDayOffset;
    const items = buildDaySchedule(c, day);
    const it = items[idx];
    if (!it) return;
    state.epgCursor = idx;
    const st = itemState(it, day);
    if (st === 'live') {
      if (state.replay) goLive();
      closePanel();
      return;
    }
    if (st === 'past') {
      if (c.catchup) startReplay(it);
      else { renderDrawer(); showToast('该频道暂不支持回看'); }
      return;
    }
    renderDrawer();
    showToast('该节目尚未开始 · 可稍后再看');
  }
  function goLive() {
    if (!state.replay && !state.paused && !state.error && !state.buffering) { showToast('当前正在直播'); return; }
    clearBufferTimer();
    clearRetryTimer();
    state.replay = null;
    state.paused = false;
    state.error = null;
    state.buffering = false;
    showToast('已回到直播');
    sync();
    showControls();
  }
  function retry() {
    if (!state.error) return;
    clearRetryTimer();
    state.error = null;
    state.buffering = true;
    state.paused = false;
    state.controlsVisible = true;
    sync();
    showControls();
    retryTimer = setTimeout(() => {
      state.buffering = false;
      showToast(`已重新连接 · ${sourceLabelFor(cur())}`);
      sync();
      showControls();
    }, 650);
  }
  function simulateBuffer() {
    closePanel();
    clearBufferTimer();
    clearRetryTimer();
    clearNumber();
    state.paused = false;
    state.replay = null;
    state.error = null;
    state.buffering = true;
    state.controlsVisible = true;
    cancelAutoHide();
    sync();
    bufferTimer = setTimeout(() => {
      bufferTimer = null;
      if (!state.buffering) return;
      const c = cur();
      state.buffering = false;
      if (state.autoFallback && c.lines.length > 1) {
        state.sourceIndex = (state.sourceIndex + 1) % c.lines.length;
        showToast(`缓冲超时 · 已自动切换 ${sourceLabelFor(c)} · ${c.lines[state.sourceIndex].quality}`);
      } else if (state.autoFallback) {
        state.error = '缓冲超时 · 当前频道只有 1 条线路';
      } else {
        state.error = '缓冲超时 · 自动换源已关闭';
      }
      sync();
      showControls();
    }, BUFFER_MS);
  }
  function simulateError() {
    closePanel();
    clearBufferTimer();
    clearRetryTimer();
    clearNumber();
    state.paused = false;
    state.buffering = false;
    state.replay = null;
    state.error = '演示错误码 22001';
    state.controlsVisible = true;
    cancelAutoHide();
    sync();
    showControls();
  }
  function simReady() {
    closePanel();
    clearBufferTimer();
    clearRetryTimer();
    clearNumber();
    state.paused = false;
    state.buffering = false;
    state.replay = null;
    state.error = null;
    state.controlsVisible = true;
    sync();
    showToast('已恢复正常播放');
    showControls();
  }
  function toggleSetting(kind) {
    const labels = { time: '显示时钟', speed: '显示网速', resolution: '显示分辨率', autofallback: '缓冲超时自动换线路' };
    let on;
    if (kind === 'time') { state.showTime = !state.showTime; on = state.showTime; }
    else if (kind === 'speed') { state.showSpeed = !state.showSpeed; on = state.showSpeed; }
    else if (kind === 'resolution') { state.showResolution = !state.showResolution; on = state.showResolution; }
    else if (kind === 'autofallback') { state.autoFallback = !state.autoFallback; on = state.autoFallback; }
    else return;
    renderDrawer();
    sync();
    showToast(`已${on ? '开启' : '关闭'}「${labels[kind]}」`);
  }

  /* ---------- 频道面板交互 ---------- */
  function setChannelGroup(group) {
    state.channelGroup = group;
    const list = filteredChannels();
    state.channelCursor = list.some(c => c.num === cur().num) ? cur().num : (list[0] ? list[0].num : null);
    renderDrawer();
  }
  function cycleGroup(dir) {
    const groups = ['', ...groupsOf()];
    const i = Math.max(0, groups.indexOf(state.channelGroup));
    setChannelGroup(groups[(i + dir + groups.length) % groups.length]);
  }
  function clearChannelSearch() {
    state.channelQuery = '';
    const list = filteredChannels();
    state.channelCursor = list.some(c => c.num === cur().num) ? cur().num : (list[0] ? list[0].num : null);
    $$('.ch-search-input').forEach(inp => { inp.value = ''; });
    renderChannelList();
  }
  function movePanelCursor(delta) {
    if (state.panel === 'channels') {
      const list = filteredChannels();
      if (!list.length) return;
      let i = list.findIndex(c => c.num === state.channelCursor);
      if (i < 0) i = 0; else i = clamp(i + delta, 0, list.length - 1);
      state.channelCursor = list[i].num;
      renderChannelList();
    } else if (state.panel === 'epg') {
      if (state.epgLoading) return;
      const items = buildDaySchedule(cur(), state.epgDayOffset);
      if (!items.length) return;
      let i = state.epgCursor == null ? 0 : state.epgCursor;
      i = clamp(i + delta, 0, items.length - 1);
      state.epgCursor = i;
      renderDrawer();
    } else if (state.panel === 'settings') {
      const rows = $$('#tvDrawer .krow');
      if (!rows.length) return;
      state.settingCursor = clamp(state.settingCursor + delta, 0, rows.length - 1);
      renderDrawer();
    }
  }
  function activatePanelCursor() {
    if (state.panel === 'channels') {
      const list = filteredChannels();
      if (list.some(c => c.num === state.channelCursor)) pickChannelFromDrawer(state.channelCursor);
    } else if (state.panel === 'epg') {
      if (!state.epgLoading && state.epgCursor != null) handleEpgRow(state.epgCursor);
    } else if (state.panel === 'settings') {
      const row = $$('#tvDrawer .krow')[state.settingCursor];
      if (row) row.click();
    }
  }

  /* ---------- 数字键换台 ---------- */
  function hideNum() {
    const el = $('#tvNum');
    if (el) el.classList.remove('show', 'invalid');
  }
  function showNum() {
    const el = $('#tvNum');
    if (!el) return;
    const n = Number(state.numberBuffer);
    const target = CHANNELS.find(c => c.num === n);
    el.innerHTML = `<span class="num-big">${esc(state.numberBuffer)}</span><span class="num-to">${target ? '→ ' + esc(target.name) : '无此频道'}</span>`;
    el.classList.toggle('invalid', !target);
    el.classList.add('show');
  }
  function appendDigit(d) {
    state.numberBuffer = (state.numberBuffer + d).slice(-3);
    state.controlsVisible = true;
    cancelAutoHide();
    sync();
    showNum();
    clearTimeout(numTimer);
    numTimer = setTimeout(() => {
      const n = Number(state.numberBuffer);
      state.numberBuffer = '';
      hideNum();
      if (n >= 1 && n <= CHANNELS.length) switchChannel(n);
      else { showToast('无此频道'); showControls(); }
    }, 1300);
  }

  /* ---------- 模式切换 / 返回 ---------- */
  const HINTS = {
    portrait: '手机竖屏：<b>上方 16:9 直播画面 + 下方「直播控制台」</b> —— 节目进度只读，不提供拖动 / 快进；点「换台」看全部频道，点「节目单」7 天回看，点「线路」一键切；<b>点画面暂停</b>，右上角全屏切到手机横屏。',
    tv: '电视横屏：控制栏约 4 秒无操作自动收起，移动鼠标或按任意键唤出。<b>↑↓ 换台 · ←→ 切线路 · Enter 频道列表 · E 节目单 · M 设置 · 空格 暂停 · F 收藏 · 0–9 数字直达 · Esc 收起 / 返回</b>。',
    'phone-land': '手机横屏（约 20:9）：沿用电视的沉浸叠加，只把尺寸收紧；<b>↑↓ 换台 · ←→ 切线路 · Enter 频道列表 · E 节目单 · 空格 暂停 · 数字键直达</b>。点画面显示 / 隐藏控制栏，左上返回退出全屏。'
  };
  function setMode(mode) {
    if (!['portrait', 'tv', 'phone-land'].includes(mode)) mode = 'portrait';
    state.mode = mode;
    $('#devicePortrait').classList.toggle('hidden', mode !== 'portrait');
    $('#deviceLandscape').classList.toggle('hidden', mode === 'portrait');
    $('#deviceLandscape').classList.toggle('phone-land', mode === 'phone-land');
    $$('.seg [data-mode]').forEach(b => b.classList.toggle('active', b.dataset.mode === mode));
    const hint = $('#demoHint');
    if (hint) hint.innerHTML = HINTS[mode];
    cancelAutoHide();
    state.controlsVisible = true;
    clearNumber();
    sync();
    if (state.panel) renderDrawer();
    if (mode !== 'portrait') showControls();
    centerRail();
  }
  function backAction() {
    if (state.panel) { closePanel(); return; }
    clearNumber();
    if (state.mode === 'phone-land') {
      setMode('portrait');
      showToast('已退出全屏');
      return;
    }
    showToast('返回直播列表（demo 中仅提示）');
  }

  /* ============================================================
     事件绑定
     ============================================================ */
  function bindEvents() {
    document.addEventListener('click', e => {
      const el = e.target.closest('[data-act]');
      if (!el) return;
      const act = el.dataset.act;
      if (act === 'back') backAction();
      else if (act === 'fullscreen') setMode('phone-land');
      else if (act === 'tv-tap') toggleControls();
      else if (act === 'video-toggle') { if (state.mode === 'portrait' && !state.error && !state.buffering) togglePause(); }
      else if (act === 'toggle-pause') togglePause();
      else if (act === 'open-channels') openPanel('channels');
      else if (act === 'open-epg') openPanel('epg');
      else if (act === 'open-settings') openPanel('settings');
      else if (act === 'switch-line') {
        if (state.error) {
          const c = cur();
          if (c.lines.length > 1) setLine(state.sourceIndex + 1, { force: true });
          else showToast('当前频道只有 1 条线路');
        } else switchLineCycle();
      } else if (act === 'fav') toggleFavorite(Number(el.dataset.num || cur().num));
      else if (act === 'prev-channel') switchChannelBy(-1);
      else if (act === 'next-channel') switchChannelBy(1);
      else if (act === 'go-live') { goLive(); if (state.panel === 'epg') closePanel(); }
      else if (act === 'close-panel') closePanel();
      else if (act === 'rail-channel') switchChannel(Number(el.dataset.num));
      else if (act === 'drawer-channel') pickChannelFromDrawer(Number(el.dataset.num));
      else if (act === 'group') setChannelGroup(el.dataset.group || '');
      else if (act === 'clear-ch-search') clearChannelSearch();
      else if (act === 'epg-day') setEpgDay(Number(el.dataset.day));
      else if (act === 'epg-replay') {
        if (state.epgLoading) return;
        const it = buildDaySchedule(cur(), state.epgDayOffset)[Number(el.dataset.idx)];
        if (it) startReplay(it);
      } else if (act === 'epg-row') handleEpgRow(Number(el.dataset.idx));
      else if (act === 'pick-line') { setLine(Number(el.dataset.line), { force: true }); }
      else if (act === 'retry') retry();
      else if (act === 'sim-buffer') simulateBuffer();
      else if (act === 'sim-error') simulateError();
      else if (act === 'sim-ready') simReady();
      else if (act === 'toggle-time') toggleSetting('time');
      else if (act === 'toggle-speed') toggleSetting('speed');
      else if (act === 'toggle-resolution') toggleSetting('resolution');
      else if (act === 'toggle-autofallback') toggleSetting('autofallback');
    });

    document.addEventListener('input', e => {
      const inp = e.target;
      if (inp && inp.classList && inp.classList.contains('ch-search-input')) {
        state.channelQuery = inp.value;
        const list = filteredChannels();
        if (!list.some(c => c.num === state.channelCursor)) {
          state.channelCursor = list.some(c => c.num === cur().num) ? cur().num : (list[0] ? list[0].num : null);
        }
        renderChannelList();
      }
    });

    const tvScreen = $('#tvScreen');
    if (tvScreen) {
      tvScreen.addEventListener('pointermove', () => {
        if (state.mode === 'portrait' || state.panel) return;
        const now = Date.now();
        if (now - lastPointerMove < 140) return;
        lastPointerMove = now;
        showControls();
      });
    }

    $$('.seg [data-mode]').forEach(b => b.addEventListener('click', () => setMode(b.dataset.mode)));

    document.addEventListener('keydown', e => {
      const ae = document.activeElement;
      const typing = ae && (ae.tagName === 'INPUT' || ae.tagName === 'TEXTAREA' || ae.isContentEditable);
      if (e.key === 'Escape' && typing) {
        e.preventDefault();
        ae.blur();
        closePanel();
        return;
      }
      if (typing) return;
      if (e.ctrlKey || e.metaKey || e.altKey) return;
      const k = e.key;

      if (state.mode === 'portrait') {
        if (k === 'Escape' && state.panel) { e.preventDefault(); closePanel(); }
        return;
      }

      // ---- 横屏 / 电视快捷键 ----
      if (state.panel) {
        if (k === 'Escape') { e.preventDefault(); clearNumber(); closePanel(); return; }
        if (k === 'ArrowUp' || k === 'ArrowDown') { e.preventDefault(); movePanelCursor(k === 'ArrowUp' ? -1 : 1); return; }
        if (k === 'ArrowLeft' || k === 'ArrowRight') {
          if (state.panel === 'channels') { e.preventDefault(); cycleGroup(k === 'ArrowLeft' ? -1 : 1); return; }
          if (state.panel === 'epg') { e.preventDefault(); shiftEpgDay(k === 'ArrowLeft' ? -1 : 1); return; }
        }
        if (k === 'Enter') { e.preventDefault(); activatePanelCursor(); return; }
        if (k === 'e' || k === 'E') { e.preventDefault(); if (state.panel === 'epg') closePanel(); else openPanel('epg'); return; }
        if (k === 'm' || k === 'M') { e.preventDefault(); if (state.panel === 'settings') closePanel(); else openPanel('settings'); return; }
        return;
      }

      if (/^[0-9]$/.test(k)) { e.preventDefault(); appendDigit(k); return; }
      switch (k) {
        case 'ArrowUp': e.preventDefault(); switchChannelBy(-1); break;
        case 'ArrowDown': e.preventDefault(); switchChannelBy(1); break;
        case 'ArrowLeft': e.preventDefault(); clearNumber(); switchLineCycle(); break;
        case 'ArrowRight': e.preventDefault(); clearNumber(); switchLineCycle(); break;
        case 'Enter': e.preventDefault(); clearNumber(); openPanel('channels'); break;
        case ' ':
        case 'Spacebar': e.preventDefault(); clearNumber(); togglePause(); break;
        case 'e': case 'E': e.preventDefault(); clearNumber(); openPanel('epg'); break;
        case 'm': case 'M': case 's': case 'S': e.preventDefault(); clearNumber(); openPanel('settings'); break;
        case 'f': case 'F': e.preventDefault(); clearNumber(); toggleFavorite(cur().num); break;
        case 'b': case 'B': e.preventDefault(); clearNumber(); simulateBuffer(); break;
        case 'x': case 'X': e.preventDefault(); clearNumber(); simulateError(); break;
        case 'Escape':
          e.preventDefault();
          if (state.numberBuffer) { clearNumber(); return; }
          if (state.paused || state.error || state.buffering) { backAction(); return; }
          if (state.controlsVisible) { state.controlsVisible = false; cancelAutoHide(); sync(); }
          else backAction();
          break;
        default:
          showControls();
          break;
      }
    });
  }

  /* ============================================================
     启动
     ============================================================ */
  function initFeeds() {
    const all = ROAD_SCENE + cityScene() + STADIUM_SCENE + STUDIO_SCENE;
    $$('.feed').forEach(f => { f.innerHTML = all + '<span class="scan"></span>'; });
  }

  function init() {
    initFeeds();
    hydrateIcons();
    bindEvents();
    const q = new URLSearchParams(location.search);
    const wanted = q.get('mode');
    setMode(['tv', 'phone-land', 'portrait'].includes(wanted) ? wanted : 'portrait');
    window.__liveDemo = { state, CHANNELS, cur, switchChannel, openPanel, setMode, closePanel };
  }

  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', init);
  else init();
})();
