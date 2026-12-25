// Uses the real state snapshot emitted by DesktopChecks --all.
const {chromium} = require(process.env.PLAYWRIGHT_MODULE || 'playwright');
const path = require('node:path');
const fs = require('node:fs/promises');
const assert = require('node:assert/strict');

(async () => {
  const out = path.resolve(process.argv[2]);
  const state = JSON.parse(await fs.readFile(path.join(out, 'icebreaker-state.json'), 'utf8'));
  const assets = path.resolve(__dirname, '../../Assets');
  const map = JSON.parse(await fs.readFile(path.join(assets, 'maps/maps.json'), 'utf8')).maps.find(m => m.key === 'icebreaker');
  const browser = await chromium.launch({headless:true, executablePath:process.env.BROWSER_PATH});
  try {
    const page = await browser.newPage({viewport:{width:360,height:800},hasTouch:true});
    const errors = [], actions = [];
    let former = [];
    page.on('pageerror', e => errors.push(e.message));
    await page.route('**/*', async route => {
      const request = route.request();
      const {pathname} = new URL(request.url());
      if (pathname === '/api/state') return route.fulfill({json: state});
      if (pathname === '/api/action') {
        const {type,value} = request.postDataJSON();
        if (type === 'drawing') {
          const op = JSON.parse(value);
          actions.push(op);
          assert.equal(op.map, 'icebreaker');
          assert.equal(op.layer, state.map.layer);
          if (op.op === 'line') state.drawings.lines.push({floor:state.map.floor, color:op.color, points:op.points});
          if (op.op === 'undo') former.push(state.drawings.lines.pop());
          if (op.op === 'redo') state.drawings.lines.push(former.pop());
          if (op.op === 'clear') state.drawings.lines = state.drawings.lines.filter(s => s.floor !== state.map.floor);
          state.drawings.undo = !!state.drawings.lines.length;
          state.drawings.redo = !!former.length;
          state.rev++;
          return route.fulfill({json:{}});
        }
        assert.equal(type, 'setFloor');
        state.map.layer = value;
        state.map.floor = value ? map.layers.find(l => l.svgLayer === value).level : 0;
        state.rev++;
        return route.fulfill({json:{}});
      }
      if (pathname.startsWith('/img/icebreaker/')) {
        return route.fulfill({path:path.join(assets,'maps/icebreaker',path.basename(pathname)+'.png')});
      }
      return route.fulfill({path:path.join(assets,'mobile',pathname==='/'?'index.html':path.basename(pathname))});
    });
    await page.goto('http://localhost/');
    const chips = page.locator('#floors button');
    await chips.first().waitFor();
    assert.equal(await chips.count(), 16);
    for (const {l,n} of state.map.floors) {
      await chips.filter({hasText:new RegExp('^'+n+'$')}).tap();
      await page.waitForFunction(layer => S.data.map.layer === layer && S.images['icebreaker/'+(layer || 'base')]?.ok, l, {timeout:5000});
      assert.equal(await page.locator('#title').textContent(), '破冰船 · '+n);
      assert.equal(await page.locator('#floors .on').textContent(), n);
      const rect = await page.locator('#floors .on').boundingBox();
      assert(rect.x >= 0 && rect.x + rect.width <= 361, n+' off screen');
      assert(await page.evaluate(() => Object.keys(S.images).length <= 2));
      if (l === 'Bridge') await page.screenshot({path:path.join(out,'icebreaker-mobile.png')});
    }
    await page.locator('#penMode').tap();
    await page.getByLabel('绿色',{exact:true}).tap();
    await page.mouse.move(100,360);
    await page.mouse.down();
    await page.mouse.move(202,420,{steps:18});
    await page.mouse.up();
    await page.waitForFunction(() => S.data.drawings.lines.length === 1);
    assert.equal(actions[0].color, 2);
    assert(actions[0].points.length >= 8);
    assert.equal(actions[0].layer, 'Storage_Security');
    const line = await page.evaluate(() => S.data.drawings.lines[0]);
    assert.equal(line.floor, -1);
    await page.getByText('撤销',{exact:true}).tap();
    await page.waitForFunction(() => S.data.drawings.lines.length === 0);
    await page.getByText('重做',{exact:true}).tap();
    await page.waitForFunction(() => S.data.drawings.lines.length === 1);
    await page.screenshot({path:path.join(out, 'phone-drawing.png')});
    await page.getByText('清层',{exact:true}).tap();
    await page.waitForFunction(() => !S.data.drawings.lines.length);
    const session = await page.context().newCDPSession(page);
    const touch = (type, touchPoints) => session.send('Input.dispatchTouchEvent', {type,touchPoints});
    await touch('touchStart', [{x:142,y:400,id:1}]);
    await touch('touchStart', [{x:142,y:400,id:1},{x:220,y:425,id:2}]);
    await touch('touchMove', [{x:120,y:395,id:1},{x:248,y:450,id:2}]);
    await touch('touchEnd', []);
    await page.waitForTimeout(500);
    assert.deepEqual(actions.map(a=>a.op), ['line','undo','redo','clear']);
    await page.locator('#penMode').tap();
    assert(await page.locator('#layers').isVisible());
    assert.deepEqual(errors, []);
    console.log('PASS: 16 decks, scroll, image cache, drawing, undo/redo, clear and two-finger gesture');
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode=1; });
