'use strict';

// ============================================================================
// app.js — 手机端：只负责画和触摸。所有坐标都是电脑端算好的图片像素。
//
// 分工：电脑端（LocalServer + MobileState）把"世界坐标 → 图片像素"算完，
// 这里不做任何投影；所以手机上的位置和电脑上永远一致，也不可能对不上。
//
// 文件结构（按顺序看就是数据流）：
//   轮询 poll()            GET /api/state，350ms 一次（断线时退到 1.5s）
//   状态 applyState()      收状态 → 换图就 fit/跟随 → 重画
//   视图 fit/centerOn      纯 2D 仿射：屏幕 = 图片 * S.scale + (S.tx, S.ty)
//   图片 image()           /img/{目录}/{名字}，按需加载，加载完自己重画
//   绘制 draw()            底图 → 楼层 → 区域 → 多地点连线 → 撤离点 → 玩家 → 坐标轴 → 坐标
//   顶栏 renderChips()     楼层 chip（点了 POST setFloor）+ 图层开关（本地）
//   抽屉 renderTasks()     任务列表（点了 POST selectTask + 地图框过去）
//   动作 sendAction()      POST /api/action
//   触摸 pointer 事件      单指拖动 / 双指缩放 / 双击复位
//   全屏 / 防熄屏          两个都有浏览器限制，见文件末尾的注释
//   动画                   ~11fps 重画：玩家脉冲、虚线流动（识别度优先，性能可以让）
//
// 改接口时必须和 LocalServer.cs 头部的路由表、MobileState.cs 头部的字段表对齐。
// 调试：直接改这个文件不生效，它是嵌进 exe 的；要么重新打包，
//       要么把它放到 exe 同目录的 Assets\mobile\ 下（Assets.Open 优先读散文件）。
// ============================================================================

const canvas = document.getElementById('map');
const ctx = canvas.getContext('2d');
let markerDefinitions = null;
const markerSprites = new Map();
const markerOutline = getComputedStyle(document.documentElement).getPropertyValue('--icon-outline').trim() || '#0e1012';
const playerTheme = getComputedStyle(document.documentElement);
const playerColors = {
  marker: playerTheme.getPropertyValue('--player-marker').trim() || '#4de8ff',
  tail: playerTheme.getPropertyValue('--player-tail').trim() || '#22a8bd',
  edge: playerTheme.getPropertyValue('--player-edge').trim() || '#f6fdff',
  outline: playerTheme.getPropertyValue('--player-outline').trim() || '#081015',
};
const storyColor = playerTheme.getPropertyValue('--story-marker').trim() || '#ff6d3d';
fetch('/icons.json').then(r => { if (!r.ok) throw Error('icons'); return r.json(); })
  .then(data => { markerDefinitions = data; draw(); }).catch(() => {});

// 与桌面菜单和地图使用同一份 24 单位轮廓；保留外层 globalAlpha 的楼层淡化。
function drawMarkerIcon(name,x,y,color) {
  const icon = markerDefinitions?.[name];
  if (!icon) return false;
  const dpr = Math.min(3,Math.max(1,window.devicePixelRatio || 1));
  const key = name + color + dpr;
  let sprite = markerSprites.get(key);
  if (!sprite) {
    sprite = document.createElement('canvas');
    sprite.width = sprite.height = Math.round(16*dpr);
    const ink = sprite.getContext('2d');
    ink.translate(sprite.width/12,sprite.height/12);
    ink.scale(sprite.width*5/6/24,sprite.height*5/6/24);
    ink.beginPath();
    for (const points of icon.lines || []) {
      ink.moveTo(points[0],points[1]);
      for (let i=2;i<points.length;i+=2) ink.lineTo(points[i],points[i+1]);
      if (points[0] === points.at(-2) && points[1] === points.at(-1)) ink.closePath();
    }
    for (const [x,y,w,h] of icon.rects || []) ink.rect(x,y,w,h);
    for (const [x,y,r] of icon.circles || []) { ink.moveTo(x+r,y); ink.arc(x,y,r,0,Math.PI*2); }
    for (const [x,y,w,h] of icon.ellipses || []) { ink.moveTo(x+w,y+h/2); ink.ellipse(x+w/2,y+h/2,w/2,h/2,0,0,Math.PI*2); }
    ink.lineJoin=ink.lineCap='round';
    ink.lineWidth=4.35; ink.strokeStyle=markerOutline; ink.stroke();
    ink.lineWidth=2.1; ink.strokeStyle=color; ink.stroke();
    markerSprites.set(key,sprite);
    if (markerSprites.size > 64) markerSprites.delete(markerSprites.keys().next().value);
  }
  ctx.drawImage(sprite,x-8,y-8,16,16);
  return true;
}


const ui = {
  title: document.getElementById('title'),
  net: document.getElementById('net'),
  floors: document.getElementById('floors'),
  layers: document.getElementById('layers'),
  follow: document.getElementById('follow'),
  fit: document.getElementById('fit'),
  fullscreen: document.getElementById('fullscreen'),
  drawer: document.getElementById('drawer'),
  handle: document.getElementById('handle'),
  drawerCount: document.getElementById('drawerCount'),
  taskList: document.getElementById('taskList'),
  taskDetail: document.getElementById('taskDetail'),
  toast: document.getElementById('toast'),
};

const S = {
  data: null,
  taskIndex: Object.create(null),
  mapKey: '',
  scale: 1,
  tx: 0,
  ty: 0,
  fitScale: 1,
  follow: true,
  showZones: true,
  showMarks: true,
  onlyActive: true,
  sel: null,
  images: Object.create(null),
  connected: false,
  tasksKey: '',
  detailRev: -1,
  w: 0,
  h: 0,
  dpr: 1,
  // 动画：玩家脉冲、虚线流动（用户要求手机端以识别度优先，性能可以让步）
  pulse: 0,
  dash: 0,
  wake: null,
};

// ---------------------------------------------------------------- 轮询

let pollTimer = 0;

async function poll() {
  pollTimer = 0;
  try {
    const controller = new AbortController();
    const guard = setTimeout(() => controller.abort(), 4000);
    const response = await fetch('/api/state', { cache: 'no-store', signal: controller.signal });
    clearTimeout(guard);
    if (!response.ok) {
      throw new Error('HTTP ' + response.status);
    }
    const data = await response.json();
    setConnected(true);
    applyState(data);
  } catch (error) {
    setConnected(false);
  }
  // 连着的时候 3Hz（走路的位置点够顺），断了就慢一点重试，别把手机电池烧了
  pollTimer = setTimeout(poll, S.connected ? 330 : 1500);
}

function setConnected(ok) {
  if (S.connected === ok) {
    return;
  }
  S.connected = ok;
  ui.net.className = 'badge ' + (ok ? 'ok' : 'bad');
  ui.net.textContent = ok ? '已连接' : '断线';
  if (!ok && S.data) {
    ui.title.textContent = (S.data.map ? S.data.map.name : '地图') + ' · 连接中断';
  }
}

// ---------------------------------------------------------------- 状态

function applyState(data) {
  const previousMap = S.data && S.data.map ? S.data.map.key : '';
  const mapChanged = !S.data || !data.map || data.map.key !== previousMap;

  syncDrawing(data, mapChanged);
  S.data = data;
  S.taskIndex = Object.create(null);
  if (data.taskStates) Object.assign(S.taskIndex, data.taskStates);
  else for (const task of data.tasks) S.taskIndex[task.id] = task.s;
  if (S.sel && (S.sel === data.sel || !data.tasks.some(t => t.id === S.sel))) S.sel = null;
  renderTaskFilters(data);

  if (data.map) {
    ui.title.textContent = data.map.name + (floorLabel(data.map) ? ' · ' + floorLabel(data.map) : '');
  } else {
    ui.title.textContent = '等待电脑端…';
  }

  if (mapChanged && data.map) {
    S.mapKey = data.map.key;
    S.sel = null;
    S.tasksKey = '';
    fit();
    // 换图通常意味着开了新局：直接回到"跟着我"的状态，放大看清楚
    if (data.player) {
      setFollow(true);
      S.scale = clampScale(Math.max(S.scale, S.fitScale * 2.0));
      centerOn(data.player.x, data.player.y);
    }
  }

  if (S.follow && data.player) {
    centerOn(data.player.x, data.player.y);
  }

  renderChips();
  renderTasks();
  renderDetail();
  draw();
}

function floorLabel(map) {
  const floor = map.floors.find(f => f.l === map.layer);
  return floor && (map.layer || floor.n !== '地面') ? floor.n : '';
}

// ---------------------------------------------------------------- 视图

function fit() {
  const map = S.data && S.data.map;
  if (!map || !S.w) {
    return;
  }
  S.fitScale = Math.min(S.w / map.w, S.h / map.h);
  S.scale = S.fitScale;
  S.tx = (S.w - map.w * S.scale) / 2;
  S.ty = (S.h - map.h * S.scale) / 2;
}

function centerOn(x, y) {
  S.tx = S.w / 2 - x * S.scale;
  S.ty = S.h / 2 - y * S.scale;
}

function clampScale(scale) {
  const min = Math.max(S.fitScale * 0.6, 0.02);
  const max = Math.max(S.fitScale * 9, 1.2);
  return Math.min(Math.max(scale, min), max);
}

/// 把某个任务的所有区域框进可视区（顶栏和底部抽屉要留出来），点任务后地图直接带过去
function focusTask(taskId) {
  const data = S.data;
  if (!data) {
    return;
  }
  let minX = Infinity;
  let minY = Infinity;
  let maxX = -Infinity;
  let maxY = -Infinity;
  for (const zone of data.zones) {
    if (zone.i !== taskId) {
      continue;
    }
    for (let i = 0; i < zone.p.length; i += 2) {
      const x = zone.p[i];
      const y = zone.p[i + 1];
      if (x < minX) minX = x;
      if (y < minY) minY = y;
      if (x > maxX) maxX = x;
      if (y > maxY) maxY = y;
    }
  }
  if (!isFinite(minX) || !isFinite(maxX)) {
    return;
  }
  // 顶栏两层 chip 大概 150px，底部抽屉收起时 50px
  const left = 24;
  const right = S.w - 24;
  const top = 150;
  const bottom = Math.max(S.h - 70, top + 120);
  const scale = clampScale(Math.min(
    (right - left) / Math.max(maxX - minX, 1),
    (bottom - top) / Math.max(maxY - minY, 1)));
  S.scale = scale;
  S.tx = (left + right) / 2 - (minX + maxX) / 2 * scale;
  S.ty = (top + bottom) / 2 - (minY + maxY) / 2 * scale;
  setFollow(false);
}

function toX(x) {
  return x * S.scale + S.tx;
}

function toY(y) {
  return y * S.scale + S.ty;
}

// ---------------------------------------------------------------- 图片

function image(folder, stem) {
  const key = folder + '/' + stem;
  let entry = S.images[key];
  if (!entry) {
    entry = { img: new Image(), ok: false };
    entry.img.onload = () => {
      entry.ok = true;
      draw();
    };
    // 这一层没有单独的图（不少图只有地面）：底图已经画上了，什么都不用做
    entry.img.onerror = () => { entry.failed = true; };
    entry.img.src = '/img/' + encodeURIComponent(folder) + '/' + encodeURIComponent(stem);
    // Keep only the current base and deck. Sixteen decoded decks would exceed 250 MiB.
    for (const old of Object.keys(S.images)) {
      if (old === folder + '/base' || old === folder + '/' + S.data?.map?.layer) continue;
      S.images[old].img.onload = S.images[old].img.onerror = null;
      delete S.images[old];
    }
    S.images[key] = entry;
  }
  return entry.ok ? entry.img : null;
}

// ---------------------------------------------------------------- 绘制

function draw() {
  const dpr = Math.min(window.devicePixelRatio || 1, 2.5);
  S.dpr = dpr;
  const w = canvas.clientWidth || window.innerWidth;
  const h = canvas.clientHeight || window.innerHeight;
  if (S.w !== w || S.h !== h) {
    const zoomed = S.fitScale > 0 && Math.abs(S.scale - S.fitScale) > 1e-6;
    S.w = w;
    S.h = h;
    if (!zoomed) {
      fit();
    }
  }
  const pixelW = Math.round(S.w * dpr);
  const pixelH = Math.round(S.h * dpr);
  if (canvas.width !== pixelW || canvas.height !== pixelH) {
    canvas.width = pixelW;
    canvas.height = pixelH;
  }
  ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
  ctx.fillStyle = '#0d0f11';
  ctx.fillRect(0, 0, S.w, S.h);

  const data = S.data;
  if (!data || !data.map) {
    ctx.fillStyle = '#6d7783';
    ctx.font = '14px system-ui, sans-serif';
    ctx.textAlign = 'center';
    ctx.fillText(S.connected ? '等待电脑端…' : '连接不上电脑端', S.w / 2, S.h / 2);
    return;
  }

  const map = data.map;
  const base = image(map.img, 'base');
  if (base) {
    ctx.save();
    ctx.globalAlpha = map.layer ? 0.05 : 1;
    ctx.drawImage(base, S.tx, S.ty, map.w * S.scale, map.h * S.scale);
    ctx.restore();
  }
  if (map.layer) {
    const floor = image(map.img, map.layer);
    if (floor) {
      ctx.drawImage(floor, S.tx, S.ty, map.w * S.scale, map.h * S.scale);
    }
  }

  if (S.showZones) {
    drawZones(data);
    drawConnectors(data);
  }
  drawLines(data);
  if (S.showMarks) {
    drawMarks(data);
  }
  drawPlayer(data.player);
  drawAxes(data.map);
  drawCoords(data.player);
}

function drawZones(data) {
  const requestedTask = S.sel || data.sel || null;
  const selected = data.zones.some(z => z.i === requestedTask) ? requestedTask : null;
  const scale = S.scale;
  for (const zone of data.zones) {
    if (zone.story && !data.taskFilters?.showStory) continue;
    if (selected && zone.i !== selected) {
      continue;
    }
    const state = S.taskIndex[zone.i] || 0;
    if (!zone.story && !selected && S.onlyActive && state !== 1) {
      continue;
    }
    const points = zone.p;
    if (points.length < 6) {
      continue;
    }
    const originalAlpha = ctx.globalAlpha;
    if (zone.story && zone.floorKnown !== false && zone.f !== (data.map?.floor ?? 0)) ctx.globalAlpha *= .35;
    ctx.beginPath();
    let visible = false;
    for (let i = 0; i < points.length; i += 2) {
      const x = toX(points[i]);
      const y = toY(points[i + 1]);
      if (i === 0) {
        ctx.moveTo(x, y);
      } else {
        ctx.lineTo(x, y);
      }
      if (x > -40 && y > -40 && x < S.w + 40 && y < S.h + 40) {
        visible = true;
      }
    }
    if (!visible) {
      ctx.globalAlpha = originalAlpha;
      continue;
    }
    ctx.closePath();
    const dim = !zone.story && (state === 2 || state === 3);
    ctx.fillStyle = zone.story ? storyColor : stateColor(state, dim ? 0.1 : 0.22);
    if (zone.story) ctx.globalAlpha *= .22;
    ctx.fill();
    if (zone.story) ctx.globalAlpha /= .22;
    // 线宽按屏幕像素算，缩小时不会糊成一条边
    ctx.lineWidth = zone.story ? 1.5 : Math.max(1.2 / scale, 0.6);
    ctx.strokeStyle = zone.story ? storyColor : dim ? 'rgba(255,255,255,.55)' : 'rgba(255,255,255,.92)';
    ctx.stroke();
    if (zone.story) {
      let x = 0, y = 0;
      for (let i=0;i<points.length;i+=2) { x += toX(points[i]); y += toY(points[i+1]); }
      x /= points.length/2; y /= points.length/2;
      ctx.beginPath(); ctx.arc(x,y,6,0,Math.PI*2); ctx.fillStyle=storyColor; ctx.fill();
      ctx.lineWidth=1.5; ctx.strokeStyle=playerColors.outline; ctx.stroke();
    }
    ctx.globalAlpha = originalAlpha;
  }
}

function stateColor(state, alpha) {
  const rgb = state === 1 ? [76, 154, 255]
    : state === 3 ? [120, 200, 140]
      : state === 2 ? [220, 110, 110]
        : [150, 150, 160];
  return 'rgba(' + rgb[0] + ',' + rgb[1] + ',' + rgb[2] + ',' + alpha + ')';
}

function drawMarks(data) {
  const marks = data.marks;
  if (!marks.length) {
    return;
  }
  ctx.font = '11px system-ui, "PingFang SC", sans-serif';
  ctx.textBaseline = 'middle';
  ctx.textAlign = 'left';
  const placed = [];
  ctx.save();
  for (const mark of [...marks].sort((a, b) => (a.a ?? 1) - (b.a ?? 1))) {
    const x = toX(mark.x);
    const y = toY(mark.y);
    if (x < -30 || y < -30 || x > S.w + 30 || y > S.h + 30) {
      continue;
    }
    ctx.globalAlpha = mark.a ?? 1;
    const extract = mark.k === 'e';
    if (!drawMarkerIcon(extract ? 'Extract' : 'Transit',x,y,extract ? '#78dc96' : '#be96f5')) {
      // 图标资源未就绪或读取失败时，保留原有点位以便继续使用。
      ctx.beginPath();
      if (extract) {
        ctx.rect(x - 4.5, y - 4.5, 9, 9);
      } else {
        ctx.moveTo(x, y - 6);
        ctx.lineTo(x + 6, y);
        ctx.lineTo(x, y + 6);
        ctx.lineTo(x - 6, y);
        ctx.closePath();
      }
      ctx.fillStyle = extract ? '#78dc96' : '#be96f5';
      ctx.fill();
      ctx.lineWidth = 1.2;
      ctx.strokeStyle = 'rgba(20,24,20,.85)';
      ctx.stroke();
    }

    // 名字：挤不下就跳过，而不是叠成一团
    const text = mark.n;
    if (!text) {
      continue;
    }
    const width = ctx.measureText(text).width;
    let tx = x + 10;
    let ty = y;
    if (tx + width > S.w - 4) {
      tx = x - width - 10;
    }
    const box = { x: tx - 2, y: ty - 7, w: width + 4, h: 14 };
    if (placed.some(other => box.x < other.x + other.w && box.x + box.w > other.x
      && box.y < other.y + other.h && box.y + box.h > other.y)) {
      continue;
    }
    placed.push(box);
    ctx.lineWidth = 3;
    ctx.strokeStyle = 'rgba(0,0,0,.75)';
    ctx.strokeText(text, tx, ty);
    ctx.fillStyle = 'rgba(238,242,248,.95)';
    ctx.fillText(text, tx, ty);
  }
  ctx.restore();
}

function drawPlayer(player) {
  if (!player) {
    return;
  }
  const x = toX(player.x);
  const y = toY(player.y);
  const onScreen = x > 0 && y > 0 && x < S.w && y < S.h;
  if (!onScreen) {
    // 不在视野里：在边缘画个箭头指过去
    const margin = 24;
    const ex = Math.min(Math.max(x, margin), S.w - margin);
    const ey = Math.min(Math.max(y, margin), S.h - margin);
    const angle = Math.atan2(y - ey, x - ex);
    ctx.save();
    ctx.translate(ex, ey);
    ctx.rotate(angle);
    ctx.beginPath();
    ctx.moveTo(11, 0);
    ctx.lineTo(-6, -7);
    ctx.lineTo(-6, 7);
    ctx.closePath();
    ctx.fillStyle = playerColors.marker;
    ctx.fill();
    ctx.strokeStyle = 'rgba(0,0,0,.6)';
    ctx.lineWidth = 1.2;
    ctx.stroke();
    ctx.restore();
    return;
  }

  // 与桌面一致：稳定的高亮箭头，黑白双描边；仅外圈做低频扩散。
  const {marker,tail,edge,outline} = playerColors;
  const phase = S.pulse % 1;
  ctx.save();
  ctx.beginPath();
  ctx.arc(x,y,18+phase*18,0,Math.PI*2);
  ctx.globalAlpha = Math.pow(1-phase,1.3)*.55;
  ctx.strokeStyle=outline; ctx.lineWidth=3.5; ctx.stroke();
  ctx.strokeStyle=marker; ctx.lineWidth=1.7; ctx.stroke();
  ctx.globalAlpha=1;
  ctx.translate(x,y);
  const dx = Number.isFinite(player.dx) ? player.dx : 0;
  const dy = Number.isFinite(player.dy) ? player.dy : -1;
  ctx.rotate(Math.hypot(dx,dy)>1e-4 ? Math.atan2(dy,dx) : -Math.PI/2);
  ctx.lineJoin='round';
  ctx.beginPath();
  ctx.moveTo(20,0); ctx.lineTo(-7.8,9); ctx.lineTo(-18.8,0); ctx.lineTo(-7.8,-9); ctx.closePath();
  ctx.lineWidth=5.6; ctx.strokeStyle=outline; ctx.stroke();
  ctx.lineWidth=2.8; ctx.strokeStyle=edge; ctx.stroke();
  ctx.beginPath();
  ctx.moveTo(20,0); ctx.lineTo(-7.8,9); ctx.lineTo(-7.8,-9); ctx.closePath();
  ctx.fillStyle=marker; ctx.fill();
  ctx.beginPath();
  ctx.moveTo(-7.8,9); ctx.lineTo(-18.8,0); ctx.lineTo(-7.8,-9); ctx.closePath();
  ctx.fillStyle=tail; ctx.fill();
  ctx.globalAlpha=.43; ctx.strokeStyle=edge;ctx.lineWidth=1;
  ctx.beginPath();ctx.moveTo(20,0);ctx.lineTo(-18.8,0);ctx.moveTo(-7.8,9);ctx.lineTo(-7.8,-9);ctx.stroke();
  ctx.restore();
}

// ---------------------------------------------------------------- 多地点连线

// 分散点位各自显示名称和编号；选中任务后才画关联线。
// 屏幕上挨得很近的几块（同一个房间里的 5 个 zone）先合并成一处，否则线会绕成一团。
function taskMapGroups(data) {
  const requested = S.sel || data.sel || null;
  const selected = data.zones.some(z => z.i === requested) ? requested : null;
  const groups = new Map();
  for (const zone of data.zones) {
    if (zone.story && !data.taskFilters?.showStory) continue;
    if (selected && zone.i !== selected) continue;
    const state = S.taskIndex[zone.i] || 0;
    if (!zone.story && !selected && S.onlyActive && state !== 1) continue;
    if (zone.p.length < 6) continue;
    if (!groups.has(zone.i)) groups.set(zone.i,{id:zone.i,name:zone.n || '',state,story:!!zone.story,rows:[],places:[]});
    groups.get(zone.i).rows.push(zone);
  }
  for (const group of groups.values()) {
    const counts = new Map();
    for (const z of group.rows) if(z.t === 'findQuestItem') counts.set(z.o || '',(counts.get(z.o || '') || 0)+1);
    for (const z of group.rows) {
      let x=0,y=0;
      for(let i=0;i<z.p.length;i+=2){x+=z.p[i];y+=z.p[i+1];}
      x=toX(x/(z.p.length/2));y=toY(y/(z.p.length/2));
      const known=z.floorKnown!==false, floor=known?z.f:(data.map?.floor || 0);
      const candidate=z.t==='findQuestItem' && (!z.o || counts.get(z.o)>1);
      const near=group.places.find(p=>p.floor===floor && p.known===known && Math.hypot(p.x-x,p.y-y)<=22);
      if(near){near.x=(near.x*near.count+x)/(near.count+1);near.y=(near.y*near.count+y)/(near.count+1);near.count++;near.candidate ||= candidate;}
      else group.places.push({x,y,floor,known,candidate,count:1});
    }
  }
  return {selected,groups};
}

// Overview keeps named/numbered points. Only an explicitly selected task gets association lines.
function drawConnectors(data) {
  const {selected,groups}=taskMapGroups(data), occupied=[];
  ctx.save();ctx.font='bold 11px system-ui, sans-serif';ctx.textAlign='left';ctx.textBaseline='top';
  for(const group of groups.values()){
    const places=group.places, color=group.story?storyColor:stateColor(group.state,.9);
    const links=places.filter(p=>p.known && p.floor===(data.map?.floor || 0) && !p.candidate);
    if(group.id===selected && links.length>1){
      ctx.setLineDash([6,5]);ctx.lineDashOffset=-S.dash;ctx.strokeStyle=color;ctx.lineWidth=1.6;ctx.beginPath();
      links.forEach((p,i)=>i?ctx.lineTo(p.x,p.y):ctx.moveTo(p.x,p.y));ctx.stroke();ctx.setLineDash([]);
    }
    places.forEach((p,index)=>{
      if(p.x<0 || p.y<0 || p.x>S.w || p.y>S.h)return;
      ctx.beginPath();ctx.arc(p.x,p.y,7.5,0,Math.PI*2);ctx.fillStyle=color;ctx.fill();
      ctx.strokeStyle=playerColors.outline;ctx.lineWidth=1.5;ctx.stroke();
      if(places.length>1){
        ctx.beginPath();ctx.arc(p.x+7,p.y-9,6.5,0,Math.PI*2);ctx.fillStyle=playerColors.outline;ctx.fill();
        ctx.fillStyle='white';ctx.textAlign='center';ctx.textBaseline='middle';ctx.fillText(String(index+1),p.x+7,p.y-9);
        ctx.textAlign='left';ctx.textBaseline='top';
      }
      let text=group.name+(places.length>1?' · '+(p.candidate?'候选 ':'')+(index+1):'');
      if(!text)return;
      const maxWidth=Math.max(50,Math.min(240,S.w-16));
      if(ctx.measureText(text).width>maxWidth){
        const suffix=places.length>1?' · '+(p.candidate?'候选 ':'')+(index+1):'';
        let name=group.name;while(name.length && ctx.measureText(name+'…'+suffix).width>maxWidth)name=name.slice(0,-1);
        text=name+'…'+suffix;
      }
      const width=ctx.measureText(text).width,height=14;
      let box=null;
      for(const [dx,dy] of [[12,-height-4],[12,10],[-width-12,-height-4],[-width-12,10]]){
        const x=Math.max(4,Math.min(p.x+dx,S.w-width-4)),y=Math.max(4,Math.min(p.y+dy,S.h-height-4));
        const trial={x:x-2,y:y-2,w:width+4,h:height+4};
        if(!occupied.some(b=>trial.x<b.x+b.w && trial.x+trial.w>b.x && trial.y<b.y+b.h && trial.y+trial.h>b.y)){box=trial;break;}
      }
      if(!box)return;
      occupied.push(box);ctx.lineWidth=3;ctx.strokeStyle=playerColors.outline;ctx.strokeText(text,box.x+2,box.y+2);
      ctx.fillStyle=group.story?storyColor:'white';ctx.fillText(text,box.x+2,box.y+2);
    });
  }
  ctx.restore();
}

// ---------------------------------------------------------------- 坐标轴 / 坐标

// 参考坐标轴：电脑端把世界 +X/+Z 投影成两个方向向量发过来，这里只负责画箭头。
// 地图旋转 90/180 度时方向会自动跟着变，所以不用在这边判断朝向。
function drawAxes(map) {
  const axes = map && map.axes;
  if (!axes) {
    return;
  }
  const cx = 34;
  const cy = S.h - 108;
  const len = 20;
  ctx.save();
  ctx.font = 'bold 10px system-ui, sans-serif';
  ctx.textAlign = 'center';
  ctx.textBaseline = 'middle';

  const arrow = (vector, color, text) => {
    if (!vector) {
      return;
    }
    const norm = Math.hypot(vector[0], vector[1]);
    if (norm < 1e-6) {
      return;
    }
    const ux = vector[0] / norm;
    const uy = vector[1] / norm;
    const tipX = cx + ux * len;
    const tipY = cy + uy * len;
    ctx.beginPath();
    ctx.moveTo(cx, cy);
    ctx.lineTo(tipX, tipY);
    ctx.strokeStyle = color;
    ctx.lineWidth = 2;
    ctx.stroke();
    // 箭头三角
    const angle = Math.atan2(uy, ux);
    ctx.beginPath();
    ctx.moveTo(tipX + Math.cos(angle) * 5, tipY + Math.sin(angle) * 5);
    ctx.lineTo(tipX + Math.cos(angle + 2.5) * 6, tipY + Math.sin(angle + 2.5) * 6);
    ctx.lineTo(tipX + Math.cos(angle - 2.5) * 6, tipY + Math.sin(angle - 2.5) * 6);
    ctx.closePath();
    ctx.fillStyle = color;
    ctx.fill();
    // 字母
    ctx.lineWidth = 3;
    ctx.strokeStyle = 'rgba(0,0,0,.8)';
    const tx = cx + ux * (len + 9);
    const ty = cy + uy * (len + 9);
    ctx.strokeText(text, tx, ty);
    ctx.fillStyle = color;
    ctx.fillText(text, tx, ty);
  };

  arrow(axes.x, '#f5f06262', 'X');
  arrow(axes.z, '#f570b4f4', 'Z');
  ctx.restore();
}

// 玩家的世界坐标（多人报点用），画在坐标轴上方
function drawCoords(player) {
  if (!player || player.wx === undefined) {
    return;
  }
  const text = `${player.preview ? '临时投影 · ' : ''}X ${player.wx.toFixed(1)}   Z ${player.wz.toFixed(1)}`;
  ctx.save();
  ctx.font = 'bold 11px ui-monospace, Consolas, monospace';
  ctx.textAlign = 'left';
  ctx.textBaseline = 'middle';
  const width = ctx.measureText(text).width;
  ctx.fillStyle = 'rgba(10,14,18,.62)';
  ctx.fillRect(12, S.h - 140, width + 12, 20);
  ctx.fillStyle = 'rgba(180,240,255,.95)';
  ctx.fillText(text, 18, S.h - 130);
  ctx.restore();
}

// ---------------------------------------------------------------- 顶栏 chip

function renderChips() {
  const data = S.data;
  const map = data && data.map;
  const oldFloorScroll = ui.floors.scrollLeft;
  const floorKey = map && map.key + '/' + map.layer;
  ui.floors.textContent = '';
  if (map && map.floors.length > 1) {
    for (const floor of map.floors) {
      const chip = document.createElement('button');
      chip.type = 'button';
      chip.className = 'chip' + (floor.l === map.layer ? ' on' : '');
      chip.textContent = floor.n;
      chip.addEventListener('click', () => {
        sendAction('setFloor', floor.l);
        toast('切换楼层：' + floor.n);
      });
      ui.floors.appendChild(chip);
    }
    ui.floors.scrollLeft = oldFloorScroll;
    if (floorKey !== S.floorKey) {
      const active = ui.floors.querySelector('.on');
      if (active) ui.floors.scrollLeft = active.offsetLeft - (ui.floors.clientWidth - active.offsetWidth) / 2;
      S.floorKey = floorKey;
    }
  }

  ui.layers.textContent = '';
  addLayerChip('区域', S.showZones, on => {
    S.showZones = on;
    draw();
  });
  addLayerChip('撤离点', S.showMarks, on => {
    S.showMarks = on;
    draw();
  });
  addLayerChip('仅进行中', S.onlyActive, on => {
    S.onlyActive = on;
    draw();
  });
}

function addLayerChip(text, active, onChange) {
  const chip = document.createElement('button');
  chip.type = 'button';
  chip.className = 'chip' + (active ? ' on' : '');
  chip.textContent = text;
  chip.addEventListener('click', () => {
    const next = !chip.classList.contains('on');
    chip.classList.toggle('on', next);
    onChange(next);
  });
  ui.layers.appendChild(chip);
}

// ---------------------------------------------------------------- 任务抽屉

const taskFilterFields = {
  region: ['taskRegion', 'regions'], status: ['taskStatus', 'states'], trader: ['taskTrader', 'traders'],
  category: ['taskCategory', 'categories'], faction: ['taskFaction', 'factions'],
  kappa: ['taskKappa', 'kappa'], lightkeeper: ['taskLightkeeper', 'lightkeeper'],
  search: ['taskSearch'], playerLevel: ['taskLevel'],
  storySeries: ['taskStorySeries', 'storySeries'],
};
const pendingTaskFilters = new Map();
let taskFilterQueue = Promise.resolve();
const taskFilterTimers = new Map();
let taskSearchComposing = false;

function updateTaskFilter(field, value) {
  value = String(value ?? '');
  pendingTaskFilters.set(field, { value, until: Date.now() + 5000 });
  taskFilterQueue = taskFilterQueue.then(async () => {
    const ok = await sendAction('setTaskFilter', JSON.stringify({ field, value }));
    if (!ok && pendingTaskFilters.get(field)?.value === value) pendingTaskFilters.delete(field);
  });
}

function renderTaskFilters(data) {
  const filters = data.taskFilters;
  if (!filters) return;
  const storyToggle = document.getElementById('taskStoryToggle');
  storyToggle.textContent = filters.showStory ? '主线：已开启' : '主线：关闭';
  storyToggle.setAttribute('aria-pressed', String(!!filters.showStory));
  document.getElementById('taskStorySeries').disabled = !filters.showStory;
  for (const id of ['taskStatus','taskLevel','taskFaction','taskKappa','taskLightkeeper'])
    document.getElementById(id).disabled = filters.trader === 'story';
  for (const [field, [id, optionsKey]] of Object.entries(taskFilterFields)) {
    const input = document.getElementById(id);
    if (optionsKey) {
      const options = data.taskOptions?.[optionsKey] || [];
      const key = JSON.stringify(options);
      if (input.dataset.options !== key) {
        input.replaceChildren(...options.map(option => new Option(option.label, option.value)));
        input.dataset.options = key;
      }
    }
    const serverValue = String(filters[field] ?? '');
    const pending = pendingTaskFilters.get(field);
    if (pending && (pending.value === serverValue || pending.until < Date.now())) pendingTaskFilters.delete(field);
    // Polls must not overwrite an in-flight edit, reset IME, or move the caret.
    if ((optionsKey || document.activeElement !== input) && !pendingTaskFilters.has(field) && input.value !== serverValue)
      input.value = serverValue;
  }
  document.getElementById('taskFilterSummary').textContent = data.taskSummary || '';
}

for (const [field, [id, optionsKey]] of Object.entries(taskFilterFields)) {
  const input = document.getElementById(id);
  if (optionsKey) input.addEventListener('change', () => updateTaskFilter(field, input.value));
  else {
    const clearTimer = () => { clearTimeout(taskFilterTimers.get(field)); taskFilterTimers.delete(field); };
    const send = () => {
      if (taskSearchComposing) return;
      clearTimer();
      taskFilterTimers.set(field, setTimeout(() => {
        const level = document.getElementById('taskLevel');
        if (field === 'playerLevel' && !level.checkValidity()) {
          document.getElementById('taskFilterSummary').textContent = '角色等级请输入 1～100；留空表示不限';
          return;
        }
        updateTaskFilter(field, input.value);
      }, 200));
    };
    input.addEventListener('input', send);
    input.addEventListener('compositionstart', () => { taskSearchComposing = true; clearTimer(); });
    input.addEventListener('compositionend', () => { taskSearchComposing = false; send(); });
    input.addEventListener('blur', () => { if (S.data && !taskSearchComposing) renderTaskFilters(S.data); });
  }
}
document.getElementById('taskReset').addEventListener('click', () => {
  for (const timer of taskFilterTimers.values()) clearTimeout(timer);
  taskFilterTimers.clear(); pendingTaskFilters.clear();
  const defaults = { search: '', playerLevel: '', region: 'current', status: '1', trader: '', category: '', faction: '', kappa: '', lightkeeper: '' };
  for (const [field, value] of Object.entries(defaults)) pendingTaskFilters.set(field, { value, until: Date.now() + 5000 });
  document.getElementById('taskSearch').value = ''; document.getElementById('taskLevel').value = '';
  updateTaskFilter('reset', '');
});
document.getElementById('taskStoryToggle').addEventListener('click', () =>
  updateTaskFilter('showStory', String(!S.data?.taskFilters?.showStory)));
document.getElementById('taskFilterToggle').addEventListener('click', event => {
  const advanced = document.getElementById('taskAdvanced');
  advanced.hidden = !advanced.hidden;
  event.currentTarget.setAttribute('aria-expanded', String(!advanced.hidden));
  event.currentTarget.textContent = advanced.hidden ? '筛选' : '收起';
});

function renderTasks() {
  const data = S.data;
  if (!data) {
    return;
  }
  const selected = S.sel || data.sel || '';
  const key = JSON.stringify(data.tasks) + '#' + selected + '#' + (data.map?.key || '');
  if (key === S.tasksKey) {
    return;
  }
  S.tasksKey = key;

  ui.drawerCount.textContent = (() => {
    return data.tasks.length + ' 个';
  })();
  const previousScroll = ui.taskList.scrollTop;
  ui.taskList.textContent = '';
  if (!data.tasks.length) {
    const empty = document.createElement('div');
    empty.className = 'task';
    const hint = document.createElement('div');
    hint.className = 'name';
    hint.textContent = '没有符合条件的任务，可选择全部地区或全部状态';
    const reset = document.createElement('button');
    reset.className = 'filter-button'; reset.type = 'button'; reset.textContent = '清除筛选';
    reset.addEventListener('click', () => updateTaskFilter('reset', ''));
    empty.append(hint, reset);
    ui.taskList.appendChild(empty);
    return;
  }
  for (const task of data.tasks) {
    const row = document.createElement('div');
    row.className = 'task'
      + (task.id === selected ? ' sel' : '')
      + (task.s === 1 ? ' s-active' : '')
      + (task.s === 3 ? ' s-done' : '')
      + (task.s === 2 ? ' s-fail' : '');
    const name = document.createElement('div');
    name.className = 'name';
    name.textContent = task.n;
    const sub = document.createElement('div');
    sub.className = 'task-tags';
    for (const text of task.tags || [task.sub]) {
      const tag = document.createElement('span');
      tag.className = 'task-tag';
      if (['进行中','已完成','已失败','日志未记录'].includes(text)) tag.classList.add('task-state');
      tag.textContent = text; sub.appendChild(tag);
    }
    row.appendChild(name);
    row.appendChild(sub);
    row.addEventListener('click', () => {
      const next = task.id === selected ? '' : task.id;
      S.sel = next || null;
      S.tasksKey = '';
      // 电脑端跟着一起选，两边看到的是同一件事
      sendAction('selectTask', next);
      if (next) {
        focusTask(next);
        // Keep the details and explicit cross-map destinations visible. Selection never switches maps.
      } else {
        fit();
      }
      renderTasks();
      draw();
    });
    ui.taskList.appendChild(row);
  }
  ui.taskList.scrollTop = previousScroll;
}

function renderDetail() {
  const data = S.data;
  if (!data) {
    return;
  }
  const selected = S.sel || data.sel || '';
  const revKey = JSON.stringify([selected, data.detail, data.wiki, data.taskDestinations]);
  if (revKey === S.detailRev) {
    return;
  }
  S.detailRev = revKey;
  ui.taskDetail.textContent = '';
  if (!selected) {
    const empty = document.createElement('div');
    empty.className = 'empty';
    empty.textContent = '点上面的任务，这里显示目标和要带的物品。';
    ui.taskDetail.appendChild(empty);
    return;
  }
  const destinations = document.createElement('div');
  destinations.className = 'wiki';
  for (const map of data.taskDestinations || []) {
    const button = document.createElement('button');
    button.type = 'button'; button.className = 'filter-button'; button.textContent = '前往' + map.name;
    button.addEventListener('click', () => sendAction('jumpTaskMap', map.key));
    destinations.appendChild(button);
  }
  if (destinations.childElementCount) ui.taskDetail.appendChild(destinations);
  const detail = data.detail || { obj: [], items: [] };
  if (!detail.obj.length) {
    const empty = document.createElement('div');
    empty.className = 'empty';
    empty.textContent = '正在从电脑端取目标…';
    ui.taskDetail.appendChild(empty);
    return;
  }
  for (const line of detail.obj) {
    const row = document.createElement('div');
    row.className = 'obj';
    row.textContent = '• ' + line;
    ui.taskDetail.appendChild(row);
  }
  const wiki = data.wiki || [];
  if (wiki.length) {
    const bar = document.createElement('div');
    bar.className = 'wiki';
    for (const link of wiki) {
      const a = document.createElement('a');
      a.className = 'wikibtn';
      a.href = link.u;
      a.target = '_blank';
      a.rel = 'noreferrer noopener';
      a.textContent = link.l;
      bar.appendChild(a);
    }
    ui.taskDetail.appendChild(bar);
  }
  if (detail.items.length) {
    const box = document.createElement('div');
    box.className = 'items';
    const head = document.createElement('div');
    head.className = 'head empty';
    head.textContent = '要带的物品';
    box.appendChild(head);
    for (const item of detail.items) {
      const chip = document.createElement('span');
      chip.className = 'item';
      chip.textContent = item.n;
      box.appendChild(chip);
    }
    ui.taskDetail.appendChild(box);
  }
}

// ---------------------------------------------------------------- 反向动作

async function sendAction(type, value) {
  try {
    const response = await fetch('/api/action', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ type: type, value: value || '' }),
      cache: 'no-store',
    });
    if (!response.ok) throw new Error('HTTP ' + response.status);
    return true;
  } catch (error) {
    toast('电脑端没有响应');
    return false;
  }
}

let toastTimer = 0;

function toast(text) {
  ui.toast.textContent = text;
  ui.toast.classList.add('show');
  clearTimeout(toastTimer);
  toastTimer = setTimeout(() => ui.toast.classList.remove('show'), 1400);
}

// ---------------------------------------------------------------- 触摸

// Hand drawings use native image pixels in transit. The desktop keeps the shared world coordinates.
const pen = {
  editing: false, color: 0, draft: null, pending: [],
  colors: ['#FF565D', '#FFD044', '#58E698', '#48CFFF', '#BE93FF', '#FFFFFF'],
  button: document.getElementById('penMode'), tools: document.getElementById('penTools'),
};
const penActions = {};
function palette() {
  for (const [index, button] of [...pen.tools.querySelectorAll('.swatch')].entries())
    button.setAttribute('aria-pressed', String(index === pen.color));
}
for (const [index, name] of ['红色','黄色','绿色','蓝色','紫色','白色'].entries()) {
  const button = document.createElement('button');
  button.className = 'swatch';
  button.setAttribute('aria-label', name);
  button.style.setProperty('--pen-color', pen.colors[index]);
  button.addEventListener('click', () => { pen.color = index; palette(); });
  pen.tools.append(button);
}
palette();
for (const [op, text] of [['undo','撤销'], ['redo','重做'], ['clear','清层']]) {
  const button = penActions[op] = document.createElement('button');
  button.textContent = text;
  button.addEventListener('click', () => sendDrawing(op));
  pen.tools.append(button);
}

function penMode(editing) {
  pen.editing = editing;
  pen.draft = null;
  pen.tools.hidden = !editing;
  ui.layers.hidden = editing;
  pen.button.textContent = editing ? '完成' : '标记';
  pen.button.classList.toggle('on', editing);
  if (editing) {
    setFollow(false);
    toast('单指画线，双指移动或缩放');
  }
  draw();
}
pen.button.addEventListener('click', () => penMode(!pen.editing));

function syncDrawing(data, changed) {
  if (changed || data.map?.layer !== S.data?.map?.layer) {
    pen.draft = null;
    pen.pending = [];
    if (changed && pen.editing) penMode(false);
  }
  pen.button.hidden = !data.drawings || !data.map;
  const ink = data.drawings;
  if (!ink) return;
  penActions.undo.disabled = !ink.undo;
  penActions.redo.disabled = !ink.redo;
  penActions.clear.disabled = !ink.lines.some(line => line.floor === data.map.floor);
  pen.pending = pen.pending.filter(line => line.expiry > Date.now() && !ink.lines.some(s =>
    s.floor === line.floor && s.color === line.color && s.points.length === line.points.length &&
    Math.abs(s.points[0]-line.points[0]) < .01 && Math.abs(s.points[1]-line.points[1]) < .01));
}

function sendDrawing(op, line) {
  const map = S.data.map;
  if (!map) return;
  if (line) {
    line.expiry = Date.now() + 1800;
    pen.pending.push(line);
  }
  sendAction('drawing', JSON.stringify({map:map.key, layer:map.layer, op, color:line?.color, points:line?.points}))
    .then(ok => { if (!ok && line) { pen.pending = pen.pending.filter(l => l !== line); draw(); } });
}

function penPoint(event, last = false) {
  if (!pen.draft) return;
  const points = pen.draft.points, map = S.data.map;
  const x = Math.max(0,Math.min(map.w, (event.clientX-S.tx)/S.scale));
  const y = Math.max(0,Math.min(map.h, (event.clientY-S.ty)/S.scale));
  if (points.length && Math.hypot(x-points.at(-2),y-points.at(-1))*S.scale < (last ? .1 : 2)) return;
  if (points.length >= 4096) {
    for (let i=0; i<points.length; i+=4) { points[i/2]=points[i]; points[i/2+1]=points[i+1]; }
    points.length /= 2;
  }
  points.push(Math.min(map.w, +x.toFixed(3)), Math.min(map.h, +y.toFixed(3)));
}

function drawLines(data) {
  const lines = data.drawings?.lines || [];
  if (!lines.length && !pen.draft && !pen.pending.length) return;
  ctx.save();
  ctx.beginPath(); ctx.rect(S.tx, S.ty, data.map.w*S.scale, data.map.h*S.scale); ctx.clip();
  ctx.lineJoin = ctx.lineCap = 'round';
  function stroke(s, alpha) {
    const p = s.points;
    ctx.beginPath();
    ctx.moveTo(toX(p[0]), toY(p[1]));
    for (let i=2; i<p.length-2; i+=2)
      ctx.quadraticCurveTo(toX(p[i]), toY(p[i+1]), toX((p[i]+p[i+2])/2), toY((p[i+1]+p[i+3])/2));
    ctx.lineTo(toX(p.at(-2)), toY(p.at(-1)));
    ctx.globalAlpha=alpha; ctx.strokeStyle='rgba(12,17,21,.67)'; ctx.lineWidth=5; ctx.stroke();
    ctx.strokeStyle=pen.colors[s.color]; ctx.lineWidth=3; ctx.stroke();
  }
  for (const s of lines) if (s.floor !== data.map.floor) stroke(s, .35);
  for (const s of lines) if (s.floor === data.map.floor) stroke(s, 1);
  for (const s of pen.pending) stroke(s, 1);
  if (pen.draft) stroke(pen.draft, 1);
  ctx.restore();
}

const pointers = new Map();
let gesture = null;
let lastTapTime = 0;
let lastTapX = 0;
let lastTapY = 0;

function distance(a, b) {
  return Math.hypot(a.x - b.x, a.y - b.y);
}

function midpoint(a, b) {
  return { x: (a.x + b.x) / 2, y: (a.y + b.y) / 2 };
}

canvas.addEventListener('pointerdown', event => {
  canvas.setPointerCapture(event.pointerId);
  pointers.set(event.pointerId, { x: event.clientX, y: event.clientY });

  if (pointers.size === 1) {
    const m = S.data?.map;
    if (pen.editing && m && event.clientX >= S.tx && event.clientX <= S.tx + m.w*S.scale &&
        event.clientY >= S.ty && event.clientY <= S.ty + m.h*S.scale) {
      setFollow(false);
      ui.toast.classList.remove('show');
      gesture = { mode: 'pen' };
      pen.draft = { points: [], color: pen.color, floor: m.floor };
      penPoint(event);
      draw();
      return;
    }
    gesture = {
      mode: 'pan',
      startX: event.clientX,
      startY: event.clientY,
      tx: S.tx,
      ty: S.ty,
      moved: 0,
    };
  } else if (pointers.size === 2) {
    if (pen.draft) { pen.draft = null; draw(); }
    const [a, b] = [...pointers.values()];
    gesture = {
      mode: 'pinch',
      d0: Math.max(distance(a, b), 1),
      scale0: S.scale,
      tx0: S.tx,
      ty0: S.ty,
      // 两指中点下方的那个图片坐标，缩放时要钉在原地
      anchorX: (midpoint(a, b).x - S.tx) / S.scale,
      anchorY: (midpoint(a, b).y - S.ty) / S.scale,
    };
    setFollow(false);
  }
});

canvas.addEventListener('pointermove', event => {
  if (!pointers.has(event.pointerId) || !gesture) {
    return;
  }
  pointers.set(event.pointerId, { x: event.clientX, y: event.clientY });

  if (gesture.mode === 'pen') {
    penPoint(event);
    draw();
  } else if (gesture.mode === 'pan' && pointers.size === 1) {
    const dx = event.clientX - gesture.startX;
    const dy = event.clientY - gesture.startY;
    gesture.moved = Math.max(gesture.moved, Math.hypot(dx, dy));
    S.tx = gesture.tx + dx;
    S.ty = gesture.ty + dy;
    if (gesture.moved > 8) {
      setFollow(false);
    }
    draw();
  } else if (gesture.mode === 'pinch' && pointers.size >= 2) {
    const [a, b] = [...pointers.values()];
    const scale = clampScale(gesture.scale0 * (distance(a, b) / gesture.d0));
    const mid = midpoint(a, b);
    S.scale = scale;
    S.tx = mid.x - gesture.anchorX * scale;
    S.ty = mid.y - gesture.anchorY * scale;
    draw();
  }
});

function endPointer(event) {
  if (!pointers.has(event.pointerId)) {
    return;
  }
  pointers.delete(event.pointerId);
  if (pointers.size === 0) {
    if (gesture?.mode === 'pen' && pen.draft) {
      if (event.type === 'pointerup') {
        penPoint(event, true);
        sendDrawing('line', pen.draft);
      }
      pen.draft = null;
      draw();
    }
    const tap = gesture && gesture.mode === 'pan' && gesture.moved < 8;
    gesture = null;
    if (tap) {
      const now = Date.now();
      if (now - lastTapTime < 320
        && Math.hypot(event.clientX - lastTapX, event.clientY - lastTapY) < 34) {
        fit();
        setFollow(false);
        draw();
        lastTapTime = 0;
      } else {
        lastTapTime = now;
        lastTapX = event.clientX;
        lastTapY = event.clientY;
      }
    }
  } else if (pointers.size === 1) {
    // 松开一根手指：剩下的那根继续当拖动，不要突然跳一下
    const [only] = [...pointers.values()];
    gesture = {
      mode: 'pan',
      startX: only.x,
      startY: only.y,
      tx: S.tx,
      ty: S.ty,
      moved: 10,
    };
  }
}

canvas.addEventListener('pointerup', endPointer);
canvas.addEventListener('pointercancel', endPointer);

function setFollow(on) {
  if (S.follow === on) {
    return;
  }
  S.follow = on;
  ui.follow.classList.toggle('on', on);
}

ui.follow.addEventListener('click', () => {
  setFollow(!S.follow);
  if (S.follow) {
    if (S.data && S.data.player) {
      S.scale = clampScale(Math.max(S.scale, S.fitScale * 2));
      centerOn(S.data.player.x, S.data.player.y);
    } else {
      toast('还没定位到玩家');
    }
    draw();
  }
});

ui.fit.addEventListener('click', () => {
  setFollow(false);
  fit();
  draw();
});

// ---------------------------------------------------------------- 抽屉开合

ui.handle.addEventListener('click', () => {
  ui.drawer.classList.toggle('open');
  document.body.classList.toggle('drawer-open', ui.drawer.classList.contains('open'));
});

// ---------------------------------------------------------------- 全屏 / 防熄屏

ui.fullscreen.addEventListener('click', async () => {
  try {
    if (document.fullscreenElement) {
      await document.exitFullscreen();
    } else {
      await document.documentElement.requestFullscreen({ navigationUI: 'hide' });
    }
  } catch (error) {
    // iOS Safari 没有网页全屏，只能走「分享 → 添加到主屏幕」
    toast('这个浏览器不支持网页全屏：iOS 请用「分享 → 添加到主屏幕」');
  }
});

document.addEventListener('fullscreenchange', () => {
  const on = !!document.fullscreenElement;
  ui.fullscreen.classList.toggle('on', on);
  ui.fullscreen.textContent = on ? '退出' : '全屏';
  setTimeout(draw, 80);
});

// Screen Wake Lock 只在安全上下文（https / localhost）里存在。
// 局域网 http://192.168.x.x 下 navigator.wakeLock 根本不存在，
// 所以只能"试一下"，失败提醒一次就够，别反复骚扰。
async function keepAwake() {
  if (!('wakeLock' in navigator)) {
    return false;
  }
  try {
    S.wake = await navigator.wakeLock.request('screen');
    return true;
  } catch (error) {
    return false;
  }
}

let awakeWarned = false;

function tryKeepAwake() {
  keepAwake().then(ok => {
    if (!ok && !awakeWarned) {
      awakeWarned = true;
      toast('这个浏览器不允许屏幕常亮（局域网 http 不支持），建议把页面加到主屏幕');
    }
  });
}

// 必须由用户手势触发；第一次按屏幕时试一次
canvas.addEventListener('pointerdown', () => tryKeepAwake(), { once: true });

document.addEventListener('visibilitychange', () => {
  if (document.hidden) {
    return;
  }
  // 从后台回来：立刻取一次状态（后台里定时器会被系统压到很慢）
  clearTimeout(pollTimer);
  pollTimer = 0;
  poll();
  keepAwake();
});

// ---------------------------------------------------------------- 启动

window.addEventListener('resize', () => draw());
window.addEventListener('orientationchange', () => setTimeout(draw, 220));
window.addEventListener('keydown', event => {
  if (event.isComposing) return;
  if (event.key === 'Escape') {
    ui.drawer.classList.remove('open');
    document.body.classList.remove('drawer-open');
  }
});

fit();
draw();
poll();

// 动画循环：约 11fps 重画，够看出脉冲和虚线在动，又不至于把手机烤了。
// 页面在后台时直接跳过（浏览器本来也会节流定时器）。
setInterval(() => {
  if (document.hidden || !S.data) {
    return;
  }
  S.pulse = (S.pulse + 0.09 / 1.5) % 1;
  S.dash = (S.dash + 1.1) % 22;
  draw();
}, 90);
