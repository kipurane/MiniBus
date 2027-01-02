// Exercise the same loopback surface used by a presenter. Never print the bootstrap secret.
const { chromium } = require('playwright-core');
const fs = require('node:fs');
const assert = require('node:assert/strict');

async function walkthrough(browser, origin, codeFile, pictures) {
    assert.match(origin, /^http:\/\/127\.0\.0\.1:\d+$/);
    const page = await browser.newPage({ viewport: { width: 1180, height: 900 } });
    page.setDefaultTimeout(90000);
    const picture = async name => {
        if (pictures) await page.screenshot({path: pictures + '/' + name + '.png', fullPage:true});
    };
    const state = () => page.evaluate(async () => (await fetch('/api/orders')).json());
    const wait = status => page.waitForFunction(value => document.querySelector('#state').textContent === value, status);
    const click = id => page.locator('#' + id).click();
    const post = (body, source = origin, token = true) => page.request.post(origin + '/api/action', {
        headers: {Origin:source, 'X-Showcase':token ? csrf : ''}, data:body
    }).then(r => r.status());
    let csrf = '';
    assert.equal(await post({action:'place',number:0}),401);
    assert.equal(await post({action:'confirm',number:1,confirmed:true}),401);
    await page.route('**/api/orders', route => route.fulfill({status:503}), {times:1});
    await page.goto(origin);
    await page.getByText('Evidence unavailable', {exact:true}).waitFor();
    const code = fs.readFileSync(codeFile,'utf8').trim();
    await page.fill('#code', code);
    await page.route('**/api/orders', route => route.fulfill({status:503}), {times:1});
    await page.click('#login button');
    await page.getByText('Evidence unavailable', {exact:true}).waitFor();
    await page.waitForSelector('#desk');
    csrf = (await page.request.get(origin + '/api/orders')).headers()['x-showcase'];
    assert.equal(await post({action:'place',number:0},'http://invalid.local'),403);
    assert.equal(await post({action:'place',number:0},origin,false),401);
    assert.ok(!fs.existsSync(codeFile));
    assert.deepEqual((await state()).orders, []);
    console.log('Presenter boundary and fresh session passed');
    if (process.env.SHOWCASE_FRESH_ONLY) return;
    // A competing placement completes while this tab has a click queued behind a poll.
    let release, started;
    const held = new Promise(resolve => { release = resolve; });
    const polling = new Promise(resolve => { started = resolve; });
    await page.route('**/api/orders', async route => {
        started();
        await held;
        await route.continue();
    }, {times:1});
    await polling;
    await click('place');
    assert.equal(await post({action:'place',number:0}),200);
    const deadline = Date.now() + 90000;
    while (!(await (await page.request.get(origin + '/api/orders')).json()).orders[0]?.done) {
        assert.ok(Date.now() < deadline, 'Competing placement did not finish');
        await new Promise(resolve => setTimeout(resolve, 300));
    }
    const stale = page.waitForResponse(r => r.url().endsWith('/api/action'));
    release();
    assert.equal((await stale).status(),409);
    await wait('Reserved');
    assert.equal((await state()).orders.length,1);
    const first = (await state()).orders[0];
    assert.deepEqual([first.invoices,first.receipts,first.reservations],[1,1,1]);
    await page.click('summary');
    await page.waitForFunction(() => document.querySelector('#history').textContent.includes('Awaiting payment'));
    assert.match(await page.innerText('#history'), /processed/);
    assert.ok((await page.innerText('#history')).includes(first.invoice));
    await page.locator('#history').filter({hasText:/Submission +Acknowledged/}).waitFor();
    assert.ok(first.messageId.startsWith('producer:'));
    assert.equal(await post({action:'place',number:0}),409);
    assert.match(await page.innerText('.steps'),/Receipt command dispatched/);
    assert.equal((await page.request.get(await page.getAttribute('#tool','href') + '/api/tooling/outbox')).status(),200);
    await picture('happy');
    // Keep confirmed business evidence visible while the producer lacks an acknowledgement.
    const uncertain = await state();
    uncertain.orders[0].submission = 'Retry pending';
    await page.route('**/api/orders', route => route.fulfill({json:uncertain}));
    await page.getByText(/dispatcher will retry/).waitFor();
    assert.equal(await page.innerText('#state'), 'Reserved');
    assert.match(await page.innerText('#history'), /Submission +Retry pending/);
    await picture('retry');
    uncertain.queueAvailable = false;
    await page.waitForSelector('#queue-warning');
    assert.ok(await page.isDisabled('#place') && await page.isDisabled('#toggle'));
    assert.match(await page.innerText('#history'), /Submission +Retry pending/);
    await page.unroute('**/api/orders');
    await page.route('**/api/orders', route => route.fulfill({status:503}), {times:1});
    await page.getByText('Evidence unavailable', {exact:true}).waitFor();
    await page.waitForSelector('#error',{state:'hidden'});
    console.log('Billing, reservation and saga passed');
    await click('toggle');
    await page.getByText('Restore Inventory').waitFor();
    // Lose the HTTP acknowledgement after the server commits the second order.
    await page.route('**/api/action', async route => {
        const response = await route.fetch();
        assert.equal(response.status(), 200);
        await route.abort();
    }, {times:1});
    await click('place');
    await page.getByText(/Placement unconfirmed/).waitFor();
    await wait('Dead-lettered');
    assert.equal((await state()).orders.length, 2);
    await page.reload();
    await wait('Dead-lettered');
    await page.click('summary');
    const failed = await state();
    const order = failed.orders[0];
    assert.notEqual(order.messageId,first.messageId);
    assert.notEqual(order.invoice,first.invoice);
    const unchanged = async () => {
        const snapshot = await state();
        assert.equal(snapshot.empty,false);
        const pending = snapshot.orders[0];
        assert.equal(pending.sequence,order.sequence);
        assert.equal(pending.atHead,true);
        assert.equal(pending.recovery,null);
        assert.equal(pending.reservations,0);
        assert.deepEqual(pending.attempts,order.attempts);
    };
    await unchanged();
    assert.deepEqual([order.invoices,order.receipts,order.reservations,order.attempts.length],[1,1,0,4]);
    assert.ok(order.attempts.every(a => a.failed));
    const tooling = await browser.newPage({ viewport: { width: 1180, height: 900 } });
    await tooling.goto(await page.getAttribute('#tool','href'));
    const journey = tooling.getByRole('region', {name:'Message journey'});
    const compare = async (item, name) => {
        const download = page.waitForEvent('download');
        await click('export');
        const path = await (await download).path();
        assert.doesNotMatch(fs.readFileSync(path,'utf8'), /SharedAccessKey|Password=|sample-customer|HeadersJson|DataJson/i);
        await tooling.getByLabel('Correlation id', {exact:true}).fill(item.invoice);
        await tooling.getByRole('button', {name:'Timeline',exact:true}).click();
        await journey.getByText(item.invoice, {exact:true}).waitFor();
        await journey.getByLabel('Choose report').setInputFiles(path);
        await journey.getByText(/Billing · Invoices 1 · Receipt commands dispatched 1/).waitFor();
        assert.equal(await journey.getByText('Inventory · reservation-failed').count(),4);
        assert.ok((await journey.innerText()).includes(item.command));
        assert.ok((await journey.innerText()).includes(item.messageId));
        assert.ok((await journey.innerText()).includes('SQL · '));
        assert.ok(!(await journey.innerText()).includes('Ambiguous ID'));
        assert.ok((await journey.innerText()).includes('Confirmed reservations ' + item.reservations));
        if (item.settled) {
            assert.ok((await journey.innerText()).includes('Replay ' + item.recovery));
            await journey.getByText(/send acknowledged · original settled/).waitFor();
        } else {
            assert.ok(!(await journey.innerText()).includes('original settled'));
        }
        if (pictures) await journey.screenshot({path:pictures + '/journey-' + name + '.png'});
        await journey.getByRole('button',{name:'Clear report'}).click();
        await tooling.reload();
    };
    await compare(order,'outage');
    await picture('outage');
    const request = {action:'preview',number:order.number};
    assert.equal(await post(request),409);
    await unchanged();
    await click('toggle');
    await page.waitForSelector('#preview');
    await unchanged();
    assert.equal(await post({...request,number:first.number}),409);
    await unchanged();
    const response = page.waitForResponse(r => r.url().endsWith('/api/action'));
    await click('preview');
    const {preview} = await (await response).json();
    await page.waitForSelector('#reason');
    const confirm = {...request,preview,action:'confirm',confirmed:true,reason:'Inventory restored'};
    assert.equal(await post({...confirm,preview:'stale'}),400);
    await unchanged();
    assert.equal(await post({...confirm,reason:' '}),400);
    await unchanged();
    assert.equal(await post({...confirm,confirmed:false}),400);
    await unchanged();
    console.log('Outage, dead letter and recovery guards passed');
    await page.fill('#reason',confirm.reason);
    let concurrent;
    await page.route('**/api/action', async route => {
        const original = route.request();
        concurrent = post(original.postDataJSON());
        await route.continue();
    }, {times:1});
    const actionResponse = page.waitForResponse(r => r.url().endsWith('/api/action'));
    await page.click('#confirm button');
    await wait('Recovered');
    const recovered = await state();
    const second = recovered.orders[0];
    assert.deepEqual([(await actionResponse).status(), await concurrent].sort(), [200,409]);
    const exposed = JSON.stringify(recovered) + await page.innerText('body');
    assert.ok(!exposed.includes(code) && !exposed.includes(csrf));
    assert.doesNotMatch(exposed, /SharedAccessKey|Password=|sample-customer|HeadersJson|DataJson/i);
    assert.equal(second.attempts.length,5);
    assert.equal(second.attempts[4].originalId,second.command);
    assert.equal(second.attempts[4].messageId,second.recovery);
    assert.notEqual(second.command,second.recovery);
    assert.ok(recovered.empty && second.sent && second.settled);
    assert.deepEqual([second.invoices,second.receipts,second.reservations],[1,1,1]);
    assert.deepEqual(second.outbox,order.outbox);
    assert.deepEqual(second.attempts.slice(0,4),order.attempts);
    assert.deepEqual(recovered.orders[1],failed.orders[1]);
    assert.equal(await post(confirm),409);
    await page.reload();
    await wait('Recovered');
    await page.click('summary');
    assert.deepEqual((await state()).orders[0],second);
    await compare(second,'recovered');
    await tooling.close();
    await picture('recovered');
    await page.route('**/api/orders', route => route.fulfill({status:503}));
    await page.getByText('Evidence unavailable', {exact:true}).waitFor();
    await page.selectOption('#orders',String(first.number));
    await wait('Reserved');
    assert.equal(await page.innerText('#live'), 'Evidence unavailable');
    await page.unroute('**/api/orders');
    await page.waitForSelector('#error',{state:'hidden'});
    assert.match(await page.innerText('#live'), /Live/);
    console.log('Single reservation, unchanged Billing and empty DLQ passed');
}

(async () => {
    const browser = await chromium.launch({channel:'chrome'});
    try { await walkthrough(browser, ...process.argv.slice(2)); }
    finally { await browser.close(); }
})().catch(error => { console.error(error.stack); process.exitCode = 1; });
