const el = id => document.getElementById(id);
let placementPending = false;
let csrf, latest, selected = Number(sessionStorage.order), preview, busy = false, polling = false, queued;

async function request(path, data) {
    const response = await fetch('/api/' + path, data ? {
        method: 'POST',
        headers: { 'Content-Type': 'application/json', 'X-Showcase': csrf || '' },
        body: JSON.stringify(data)
    } : {});
    if (response.status === 401) {
        el('login').hidden = false;
        el('desk').hidden = true;
        if (path === 'orders') return;
        throw Error('Presenter access required. Check the code or restart the session.');
    }
    csrf = response.headers.get('X-Showcase');
    const body = await response.text();
    if (!response.ok) throw Error(response.status >= 500
        ? 'Evidence unavailable. Check the journal before continuing.' : JSON.parse(body));
    return body && JSON.parse(body);
}

function showError(message) {
    el('error').hidden = !message;
    el('error').textContent = message;
}

function render(data) {
    latest = data;
    const { orders, down } = data;
    const current = orders[0];
    const order = orders.find(item => item.number === selected) || current;
    el('login').hidden = true;
    el('desk').hidden = false;
    el('availability').textContent = down ? '● Inventory offline' : '● Inventory available';
    el('toggle').textContent = down ? 'Restore Inventory' : 'Simulate inventory outage';
    el('queue-warning').hidden = data.queueAvailable;
    el('place').disabled = !data.queueAvailable || !data.empty || (!!current && !current.done);
    el('toggle').disabled = !data.queueAvailable || !!current && !current.done && !(down && current.atHead);
    el('empty').hidden = !!order;
    el('journey').hidden = !order;
    el('orders').hidden = !order;
    if (!order) return;
    selected = order.number;
    sessionStorage.order = selected;
    if (el('orders').options[0]?.value !== String(current.number)) {
        el('orders').replaceChildren(...orders.map(o => new Option('Order #' + o.number, o.number)));
    }
    el('orders').value = selected;
    const submission = el('submission');
    submission.hidden = order.submission === 'Acknowledged' && order.received;
    submission.textContent = ({
        Queued: 'Order saved. Waiting for the dispatcher to send it to Billing.',
        'Retry pending': 'Send unconfirmed. The dispatcher will retry the same command automatically.',
        Acknowledged: 'Command sent. Waiting for Billing to process it.',
        Quarantined: 'Automatic retries stopped. Inspect the quarantined command in Tooling.',
        Unknown: 'Submission evidence unavailable. Check the message ID in Tooling.'
    })[order.submission];
    const failed = order.attempts.filter(a => a.failed).length;
    const status = order.done ? (order.settled ? 'Recovered' : 'Reserved') :
        !order.received ? 'Billing submission · ' + order.submission :
        order.recovery ? (order.settled ? 'Awaiting reservation' : 'Check recovery journal') :
        order.atHead ? 'Dead-lettered' : order.sequence != null ? 'Check queue' : 'Processing';
    el('state').textContent = status;
    el('state').className = order.done ? 'good' : failed ? 'bad' : '';
    const steps = [
        ['Invoice created', order.invoices],
        ['Receipt command dispatched', order.receipts],
        ['Stock reserved', order.reservations]
    ];
    document.querySelector('.steps').replaceChildren(...steps.map(([title, count], i) => {
        const card = document.createElement('div');
        const label = document.createElement('small');
        label.textContent = i === 2 ? '03   INVENTORY' : '0' + (i + 1) + '   BILLING';
        const text = document.createElement('strong');
        text.textContent = title;
        const blocked = i === 2 && failed && !count;
        card.className = count === 1 ? 'good' : blocked || count > 1 ? 'bad' : '';
        card.append(label, text, count ? '✓ ' + count + ' recorded' : blocked ? '0 · Failed' : 'Pending');
        return card;
    }));
    el('incident').hidden = !failed;
    el('failure').textContent = 'Inventory outage · ' + failed + ' failed attempts';
    el('explain').textContent = !data.queueAvailable ? 'Queue and recovery evidence unavailable.' : order.recovery
        ? (order.sent ? 'Resubmission acknowledged. ' : 'Send unconfirmed. ') +
          (order.settled ? 'Original dead letter removed.' : 'Settlement unconfirmed. Reconcile before retrying.')
        : order.done ? 'Inventory succeeded on retry.'
        : order.sequence == null ? 'Waiting for dead-letter evidence.'
        : !order.atHead ? 'The selected delivery is no longer at the queue head.' : down
          ? 'Restore Inventory to recover the reservation.' : 'The command is still in the dead-letter queue.';
    const eligible = data.queueAvailable && current === order && !down && order.billed && order.atHead && !order.recovery;
    if (!eligible || preview?.number !== selected || Date.parse(preview.expiresAt) <= Date.now()) preview = null;
    el('preview').hidden = !eligible || !!preview;
    el('confirm').hidden = !preview;
    if (preview) el('destination').textContent = 'Delivery ' + order.sequence + ' → ' + preview.destination +
        ' · Confirm before ' + new Date(preview.expiresAt).toLocaleTimeString();
    el('export').onclick = () => {
        const { invoice, messageId, invoices, receipts, command, recovery, sent, settled, sequence } = order;
        const report = {
            identifiersIncluded: true,
            showcase: { invoice, messageId, invoices, receipts, command, recovery, sent, settled,
                deadLetter: sequence != null, exportedAt: new Date().toISOString() },
            gaps: data.queueAvailable ? [] : ['Queue and recovery evidence unavailable.'],
            events: order.attempts.map(a => ({
                timestamp: a.at, endpointName: 'Inventory', messageId: a.messageId,
                correlationId: invoice, causationId: a.originalId === a.messageId ? messageId : a.originalId,
                processingOutcome: a.failed ? 'reservation-failed' : 'reserved'
            }))
        };
        const link = document.createElement('a');
        link.href = URL.createObjectURL(new Blob([JSON.stringify(report)], { type: 'application/json' }));
        link.download = 'order-' + order.number + '.json';
        link.click();
        setTimeout(() => URL.revokeObjectURL(link.href), 1000);
    };
    el('history').textContent = [
        'Correlation   ' + order.invoice,
        'Submission    ' + order.submission,
        'Inbox         ' + order.messageId + (order.received ? ' · processed' : ' · pending'),
        'Payment saga  ' + (order.saga || 'No record yet'),
        '', 'OUTBOX',
        ...order.outbox.map(x => x.type + ' · ' + x.id + (x.dispatched ? ' · dispatched' : ' · pending')),
        '', 'INVENTORY',
        ...order.attempts.map((a, i) => new Date(a.at).toLocaleTimeString() + '  ' +
            (a.failed ? 'Attempt ' + (i + 1) + ' failed' : 'Reserved') + ' · ' + a.messageId),
        ...(order.sequence != null ? ['Dead letter #' + order.sequence + ' · ' + order.enqueued] : []),
        ...(order.recovery ? ['Transport ID  ' + order.recovery, 'Original ID   ' + order.command] : [])
    ].join('\n');
    el('tool').href = 'http://127.0.0.1:' + data.tooling;
}

async function refresh(action, number = latest?.orders[0]?.number || 0) {
    if (busy) {
        if (polling && action) queued = { action, number };
        return;
    }
    polling = !action;
    busy = true;
    try {
        if (action) {
            showError('');
            if (action === 'login') {
                await request('login', { code: el('code').value.trim() });
                el('login').hidden = true;
                el('code').value = '';
            } else {
                if (action === 'place') {
                    // Follow the latest order even when the response never reaches this tab.
                    placementPending = true;
                    selected = 0;
                    sessionStorage.removeItem('order');
                    el('place').disabled = true;
                }
                const result = await request('action', { action, number, preview: preview?.preview,
                    reason: el('reason').value, confirmed: action === 'confirm' });
                preview = result ? { ...result, number } : null;
                el('reason').value = '';
            }
        }
        polling = true;
        const data = await request('orders');
        if (data) {
            if (el('live').textContent === 'Evidence unavailable' || placementPending) showError('');
            placementPending = false;
            el('live').textContent = '● Live · Local session';
            render(data);
        }
    } catch (error) {
        preview = null;
        el('live').textContent = polling ? 'Evidence unavailable' : 'Refresh pending';
        showError(action === 'place' && el('login').hidden
            ? 'Placement unconfirmed. Check the latest order before placing another.' : error.message);
    } finally {
        busy = false;
        if (queued) {
            const next = queued;
            queued = null;
            refresh(next.action, next.number);
        }
    }
}
for (const id of ['login', 'confirm']) el(id).onsubmit = event => {
    event.preventDefault();
    refresh(id);
};
el('place').onclick = () => refresh('place');
el('toggle').onclick = () => refresh(latest.down ? 'restore' : 'interrupt');
el('preview').onclick = () => refresh('preview');
el('orders').onchange = () => { selected = Number(el('orders').value); render(latest); };
refresh();
setInterval(() => { if (el('login').hidden) refresh(); }, 1800);
