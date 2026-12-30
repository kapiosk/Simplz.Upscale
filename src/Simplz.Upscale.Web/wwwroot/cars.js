// Shows how far the current step is, and loads the page again when it ends.
const busy = document.getElementById('busy');
if (busy) setInterval(async () => {
    if (document.hidden) return;
    try {
        const response = await fetch(busy.dataset.state);
        if (!response.ok || response.redirected) return;
        const state = await response.json();
        if (!state.busy) return location.reload();
        busy.querySelector('progress').value = state.percent;
        busy.querySelector('[data-stage]').textContent = state.stage;
        busy.querySelector('[data-percent]').textContent = state.percent + '%';
        busy.querySelector('[data-left]').textContent = state.left ?? '';
    } catch { /* try again next time */ }
}, 2000);

for (const form of document.querySelectorAll('[data-confirm]')) form.addEventListener('submit', e => { if (!confirm(form.dataset.confirm)) e.preventDefault(); });

// Draws the road on the picture. The number fields do the same without a mouse or finger.
const road = document.querySelector('[data-road]');
if (road) {
    const box = road.querySelector('span'), fields = document.getElementById('road').elements;
    const show = () => {
        const [l, t, r, b] = ['left', 'top', 'right', 'bottom'].map(n => +fields[n].value);
        Object.assign(box.style, { left: l + '%', top: t + '%', width: Math.max(0, r - l) + '%', height: Math.max(0, b - t) + '%' });
    };
    const at = event => {
        const area = road.getBoundingClientRect(), part = (v, from, size) => Math.min(100, Math.max(0, (v - from) / size * 100));
        return [part(event.clientX, area.left, area.width), part(event.clientY, area.top, area.height)];
    };
    let start;
    road.addEventListener('pointerdown', event => { start = at(event); road.setPointerCapture(event.pointerId); event.preventDefault(); });
    road.addEventListener('pointermove', event => {
        if (!start) return;
        const [x, y] = at(event), set = (name, value) => fields[name].value = value.toFixed(1);
        if (Math.abs(x - start[0]) + Math.abs(y - start[1]) < 3) return; // a tap changes nothing
        set('left', Math.min(x, start[0])); set('right', Math.max(x, start[0]));
        set('top', Math.min(y, start[1])); set('bottom', Math.max(y, start[1]));
        show();
    });
    for (const end of ['pointerup', 'pointercancel']) road.addEventListener(end, () => start = null);
    for (const name of ['left', 'top', 'right', 'bottom']) fields[name].addEventListener('input', show);
    show();
}
