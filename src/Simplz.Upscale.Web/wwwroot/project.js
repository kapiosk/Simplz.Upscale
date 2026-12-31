// Draws the timeline and the preview of a project. The fields of the form hold everything; this only reads and fills them.
(() => {
    const home = document.getElementById('project');
    let form, stage, tracks, seek, clock, items = [], starts = new Map(), length = 0, now = 0, playing = false, picked = 0, scale = 10;
    const media = new Map(); // one player for each item near the current moment
    const $ = id => document.getElementById(id);
    const field = (item, name) => form.elements[`${name}-${item.id}`];
    const number = (item, name, other) => { const f = field(item, name); const v = f ? parseFloat(f.value.replace(',', '.')) : NaN; return Number.isFinite(v) ? v : other; };
    const time = (item, name, other) => { const v = readTime(field(item, name)?.value); return Number.isFinite(v) ? v : other; };
    const rounded = v => Math.round(v * 100) / 100;

    // ---------------------------------------------------------------- reading the form
    function read() {
        items = [...home.querySelectorAll('.item')].map(box => {
            const item = { box, id: +box.dataset.id, row: box.dataset.row, kind: box.dataset.kind, name: box.dataset.name, ticket: box.dataset.ticket, duration: +box.dataset.duration };
            item.from = time(item, 'from', 0);
            item.volume = number(item, 'volume', 0) / 100;
            if (item.row === 'part') {
                item.speed = Math.max(.25, number(item, 'speed', 1));
                item.to = time(item, 'to', item.from + 1);
                item.length = Math.max(.1, (item.to - item.from) / item.speed);
                item.fade = number(item, 'fade', 0);
            } else {
                item.speed = 1;
                item.start = time(item, 'at', 0);
                item.length = Math.max(.1, time(item, 'length', 1));
                [item.fadeIn, item.fadeOut] = [number(item, 'fadeIn', 0), number(item, 'fadeOut', 0)];
            }
            return item;
        });
        let at = 0, first = true;
        for (const part of items.filter(i => i.row === 'part')) {
            part.box.querySelector('.notfirst')?.toggleAttribute('hidden', first);
            if (first) part.fade = 0;
            part.start = Math.max(0, at - part.fade);
            at = part.start + part.length;
            first = false;
        }
        length = at;
    }

    // ---------------------------------------------------------------- the timeline
    function drawTracks() {
        const wide = $('scroll').clientWidth || 300;
        scale = Math.max(1, wide - 8) / Math.max(length, 1) * +$('zoom').value;
        tracks.replaceChildren();
        tracks.style.width = Math.max(wide - 8, Math.max(length, ...items.map(i => i.start + i.length)) * scale) + 'px';
        const ruler = document.createElement('div');
        ruler.className = 'ruler';
        const step = [.5, 1, 2, 5, 10, 15, 30, 60, 120, 300, 600, 1800].find(s => s * scale > 60) ?? 3600;
        for (let t = 0; t <= length; t += step) {
            const mark = document.createElement('span');
            mark.style.left = t * scale + 'px';
            mark.textContent = writeTime(t, 1);
            ruler.append(mark);
        }
        tracks.append(ruler);
        const row = () => { const r = document.createElement('div'); r.className = 'track'; tracks.append(r); return r; };
        for (const layer of items.filter(i => i.row === 'layer' && i.kind !== 'Sound').reverse()) block(row(), layer);
        const main = row();
        main.classList.add('main');
        for (const part of items.filter(i => i.row === 'part')) block(main, part);
        for (const layer of items.filter(i => i.row === 'layer' && i.kind === 'Sound')) block(row(), layer);
        const head = document.createElement('div');
        head.id = 'head';
        tracks.append(head);
        moveHead();
    }

    function block(row, item) {
        const b = item.block = document.createElement('button');
        b.type = 'button';
        b.className = `block ${item.kind.toLowerCase()}`;
        b.textContent = item.name;
        b.title = item.name;
        b.setAttribute('aria-pressed', item.id === picked);
        place(item);
        if (item.kind === 'Video' || item.kind === 'Picture') b.style.setProperty('--poster', `url("/media/${item.ticket}/poster.jpg")`);
        for (const side of ['start', 'end']) { const h = document.createElement('i'); h.className = side; h.dataset.side = side; b.append(h); }
        b.addEventListener('pointerdown', e => drag(e, item));
        b.addEventListener('click', () => pick(item.id));
        b.addEventListener('keydown', e => {
            const by = { ArrowLeft: -1, ArrowRight: 1 }[e.key];
            if (!by) return;
            e.preventDefault();
            if (item.row === 'part') reorder(item, by); else { field(item, 'at').value = writeTime(Math.max(0, item.start + by * .1)); changed(); }
            items.find(i => i.id === item.id)?.block.focus();
        });
        row.append(b);
    }

    function place(item) {
        item.block.style.left = item.start * scale + 'px';
        item.block.style.width = Math.max(6, item.length * scale - 1) + 'px';
    }

    function reorder(item, by) {
        const parts = items.filter(i => i.row === 'part'), at = parts.indexOf(item), other = parts[at + by];
        if (!other) return;
        by < 0 ? other.box.before(item.box) : other.box.after(item.box);
        changed();
    }

    function drag(e, item) {
        if (e.button) return;
        const side = e.target.dataset.side, x = e.clientX, was = { ...item }, target = item.block;
        let moving = false;
        const move = event => {
            const by = (event.clientX - x) / scale;
            if (!moving && Math.abs(event.clientX - x) < 5) return;
            if (!moving) { moving = true; pick(item.id, false); target.setPointerCapture(e.pointerId); target.classList.add('dragged'); }
            event.preventDefault();
            const limit = item.kind === 'Video' || item.kind === 'Sound' ? item.duration : Infinity;
            if (item.row === 'part') {
                if (side === 'start' && item.kind === 'Video') field(item, 'from').value = writeTime(Math.min(was.to - .1 * item.speed, Math.max(0, was.from + by * item.speed)));
                else if (side === 'end') field(item, 'to').value = writeTime(Math.max(was.from + .1 * item.speed, Math.min(limit, was.to + by * item.speed)));
                else { target.style.translate = `${event.clientX - x}px`; return; }
            } else if (side === 'start') {
                const d = Math.max(limit === Infinity ? -was.start : Math.max(-was.start, -was.from), Math.min(was.length - .1, by));
                field(item, 'at').value = writeTime(was.start + d);
                field(item, 'length').value = writeTime(was.length - d);
                if (limit !== Infinity) field(item, 'from').value = writeTime(was.from + d);
            } else if (side === 'end') field(item, 'length').value = writeTime(Math.max(.1, Math.min(limit - was.from, was.length + by)));
            else field(item, 'at').value = writeTime(Math.max(0, was.start + by));
            const id = item.id, block = target;
            read();
            for (const i of items) { i.block = i.id === id ? block : tracks.querySelector(`[data-id="${i.id}"]`); }
            item = items.find(i => i.id === id);
            for (const i of items) if (i.block) place(i);
            show();
        };
        const stop = event => {
            removeEventListener('pointermove', move); removeEventListener('pointerup', stop); removeEventListener('pointercancel', stop);
            if (!moving) return;
            target.addEventListener('click', c => c.stopImmediatePropagation(), { once: true, capture: true });
            if (item.row === 'part' && !side) {
                const middle = was.start + was.length / 2 + (event.clientX - x) / scale;
                const others = items.filter(i => i.row === 'part' && i.id !== item.id), after = others.filter(i => i.start + i.length / 2 < middle).at(-1);
                after ? after.box.after(item.box) : others[0]?.box.before(item.box);
            }
            changed();
        };
        for (const i of items) if (i.block) i.block.dataset.id = i.id;
        addEventListener('pointermove', move, { passive: false }); addEventListener('pointerup', stop); addEventListener('pointercancel', stop);
    }

    function pick(id, scroll = true) {
        picked = id;
        for (const i of items) { i.box.classList.toggle('picked', i.id === id); i.block?.setAttribute('aria-pressed', i.id === id); }
        $('split').disabled = !id;
        $('help').hidden = !!id;
        const item = items.find(i => i.id === id);
        if (item && scroll && (now < item.start || now > item.start + item.length)) go(item.start + .01);
    }

    function moveHead() {
        const head = $('head');
        if (head) head.style.left = now * scale + 'px';
        seek.max = length;
        if (!seek.matches(':active')) seek.value = now;
        clock.textContent = `${writeTime(now, 1)} / ${writeTime(length, 1)}`;
        form.elements.at.value = writeTime(now);
        if (playing) {
            const s = $('scroll'), x = now * scale;
            if (x < s.scrollLeft || x > s.scrollLeft + s.clientWidth - 20) s.scrollLeft = x - 40;
        }
    }

    // ---------------------------------------------------------------- the preview
    const drawn = item => item.kind !== 'Sound' && item.kind !== 'Black';
    function open(item) {
        const known = media.get(item.id);
        if (known) return known;
        const m = { };
        if (item.kind === 'Text') m.show = Object.assign(document.createElement('div'), { className: 'words' });
        else if (item.kind === 'Black') m.show = document.createElement('div');
        else if (item.kind === 'Picture') m.show = Object.assign(new Image(), { src: `/media/${item.ticket}/poster.jpg`, alt: '' });
        else {
            m.video = document.createElement('video');
            m.video.playsInline = true;
            m.video.preload = 'auto';
            m.stream = openStream(m.video, `/media/${item.ticket}/index.m3u8`, { maxBufferLength: 8, startPosition: Math.max(0, item.from) });
            m.show = m.video;
            if (item.box.dataset.around === 'true' && item.row === 'part' && form.elements.shape.value !== 'Around') {
                m.show = document.createElement('div');
                m.canvas = document.createElement('canvas');
                m.show.append(m.video, m.canvas);
                m.show.className = 'turned';
                try { m.sphere = new Sphere(m.canvas); } catch { m.canvas.remove(); }
            }
        }
        m.show.classList.add('shown');
        stage.append(m.show);
        media.set(item.id, m);
        return m;
    }
    function close(id) {
        const m = media.get(id);
        if (!m) return;
        m.video?.pause();
        m.stream?.destroy();
        m.sphere?.gl.getExtension('WEBGL_lose_context')?.loseContext();
        m.show.remove();
        media.delete(id);
    }

    // Puts everything of this moment on the stage. Says whether it all is ready to go on.
    function show() {
        let ready = true;
        const box = { w: stage.clientWidth, h: stage.clientHeight }, order = [...items.filter(i => i.row === 'part'), ...items.filter(i => i.row === 'layer')];
        order.forEach((item, z) => {
            const into = now - item.start, on = into >= 0 && into < item.length, near = into > -4 && into < item.length + 1;
            if (!near) { close(item.id); return; }
            if (form.dataset.stream !== 'true' && (item.kind === 'Video' || item.kind === 'Sound')) return;
            const m = open(item), next = items.filter(i => i.row === 'part')[items.filter(i => i.row === 'part').indexOf(item) + 1];
            m.show.style.zIndex = z;
            let solid = item.row === 'part' ? (item.fade > 0 ? Math.min(1, into / item.fade) : 1) : number(item, 'opacity', 100) / 100;
            let loud = item.volume;
            if (item.row === 'part') {
                loud *= item.fade > 0 ? Math.min(1, into / item.fade) : 1;
                if (next?.fade > 0) loud *= Math.min(1, (item.length - into) / next.fade);
            } else {
                const f = Math.min(item.fadeIn > 0 ? into / item.fadeIn : 1, item.fadeOut > 0 ? (item.length - into) / item.fadeOut : 1, 1);
                solid *= f; loud *= f;
            }
            m.show.style.opacity = on && item.kind !== 'Sound' ? Math.max(0, solid) : 0;
            if (item.row === 'part') m.show.style.objectFit = form.elements[`fill-${item.id}`]?.checked ? 'cover' : 'contain';
            else if (item.kind !== 'Sound') {
                Object.assign(m.show.style, { left: number(item, 'x', 50) + '%', top: number(item, 'y', 50) + '%' });
                if (item.kind === 'Text') {
                    m.show.textContent = field(item, 'text').value;
                    m.show.style.fontSize = box.h * number(item, 'size', 7) / 100 + 'px';
                    m.show.style.color = field(item, 'colour').value;
                } else m.show.style.width = number(item, 'size', 30) + '%';
            }
            if (!m.video) return;
            const want = Math.min(item.duration - .05, item.from + Math.max(0, into) * item.speed), off = Math.abs(m.video.currentTime - want);
            m.video.volume = Math.max(0, Math.min(1, loud));
            m.video.muted = loud <= 0;
            m.video.playbackRate = item.speed;
            if (!on || !playing) { if (!m.video.paused) m.video.pause(); if (off > .04 && !m.video.seeking && m.video.readyState > 0) m.video.currentTime = want; }
            else {
                if (off > .35 && !m.video.seeking && m.video.readyState > 0) m.video.currentTime = want;
                if (m.video.paused) m.video.play().catch(() => { });
                if (item.row === 'part' && m.video.readyState < 3) ready = false;
            }
            if (m.sphere && on) {
                const [w, h] = [Math.round(box.w), Math.round(box.h)];
                if (m.canvas.width !== w || m.canvas.height !== h) [m.canvas.width, m.canvas.height] = [w, h];
                m.sphere.take(m.video);
                m.sphere.look(number(item, 'yaw', 0), number(item, 'pitch', 0), number(item, 'field', 90));
            }
        });
        for (const id of [...media.keys()]) if (!items.some(i => i.id === id)) close(id);
        return ready;
    }

    let last = 0;
    function tick(at) {
        if (!home.contains(stage)) return;
        const passed = Math.min(.1, (at - last) / 1000);
        last = at;
        if (playing || !document.hidden) {
            const ready = show();
            if (playing && ready) {
                now += passed;
                if (now >= length) { now = length; play(false); }
                moveHead();
            }
        }
        requestAnimationFrame(tick);
    }
    function play(on) {
        if (on && now >= length - .05) now = 0;
        playing = on && length > 0;
        $('play').textContent = playing ? '❚❚' : '▶';
        $('play').setAttribute('aria-label', playing ? 'Pause' : 'Play');
    }
    function go(at) { now = Math.max(0, Math.min(length, at)); moveHead(); }

    // ---------------------------------------------------------------- saving
    let timer = 0, saving = null, again = false;
    function changed() {
        read(); drawTracks(); moveHead();
        if (now > length) go(length);
        $('saved').textContent = 'Not saved yet';
        clearTimeout(timer);
        timer = setTimeout(save, 700);
    }
    const problem = text => { const p = $('problem'); p.hidden = !text; p.textContent = text ?? ''; };
    async function save() {
        clearTimeout(timer); timer = 0;
        if (saving) { again = true; return saving; }
        saving = (async () => {
            try {
                const response = await send('save', { 'X-Save': '1' });
                if (!response.ok || response.redirected) throw 0;
                const result = await response.json();
                form.elements.version.value = result.version;
                problem(result.error);
                $('saved').textContent = result.error ? 'Not saved' : 'Saved';
                if (!result.error) form.querySelector('[value=undo]').disabled = false;
                result.costs?.forEach((c, i) => form.querySelectorAll('[data-cost]')[i].textContent = c);
            } catch { $('saved').textContent = 'Not saved. Check your connection.'; }
        })();
        await saving;
        saving = null;
        if (again) { again = false; await save(); }
    }
    const send = (action, headers) => { const data = new FormData(form); data.set('do', action); return fetch(location.pathname, { method: 'POST', body: data, headers }); };

    async function act(action) {
        if (saving) await saving;
        clearTimeout(timer); timer = 0;
        play(false);
        home.setAttribute('aria-busy', 'true');
        try {
            const response = await send(action, { 'X-Part': '1' });
            if (!response.ok || response.redirected) throw 0;
            for (const id of [...media.keys()]) close(id);
            home.innerHTML = await response.text();
            begin();
            if (action.startsWith('make')) { await refresh(); $('made').scrollIntoView({ block: 'nearest' }); }
        } catch { problem('That did not work. Check your connection and try again.'); }
        home.removeAttribute('aria-busy');
    }

    // How far the video is
    async function refresh() {
        const made = $('made');
        try {
            const response = await fetch(made.dataset.refresh);
            if (response.ok && !response.redirected && !made.contains(document.activeElement)) made.innerHTML = await response.text();
        } catch { /* try again next time */ }
    }
    setInterval(() => { if (!document.hidden && document.querySelector('#made [data-busy=true]')) refresh(); }, 3000);

    // ---------------------------------------------------------------- start
    function begin() {
        form = $('editor'); stage = $('stage'); tracks = $('tracks'); seek = $('seek'); clock = $('clock');
        form.classList.add('drawn');
        $('preview').hidden = false;
        stage.className = form.dataset.shape.toLowerCase();
        read();
        drawTracks();
        go(+form.dataset.at);
        pick(+form.dataset.selected, false);
        $('play').addEventListener('click', () => play(!playing));
        seek.addEventListener('input', () => go(+seek.value));
        $('zoom').addEventListener('input', () => { drawTracks(); $('scroll').scrollLeft = now * scale - $('scroll').clientWidth / 2; });
        $('split').addEventListener('click', () => act('split:' + picked));
        tracks.addEventListener('pointerdown', e => { if (!e.target.closest('.block')) go((e.clientX - tracks.getBoundingClientRect().left) / scale); });
        form.addEventListener('input', e => { if (e.target.closest('.item')) { read(); show(); } });
        form.addEventListener('change', e => {
            if (e.target.name === 'shape') return act('save');
            if (e.target.name === 'item' || e.target.name === 'place' || !e.target.name) return;
            changed();
        });
        form.addEventListener('submit', e => {
            e.preventDefault();
            const action = e.submitter?.value || 'save';
            if (action === 'save') save(); else act(action);
        });
        requestAnimationFrame(at => { last = at; tick(at); });
    }
    addEventListener('beforeunload', e => { if (timer || saving) e.preventDefault(); });
    addEventListener('resize', () => { if (form) drawTracks(); });
    document.addEventListener('keydown', e => { if (e.key === ' ' && !e.target.closest('input, select, textarea, button, a, video')) { e.preventDefault(); play(!playing); } });
    document.addEventListener('submit', e => { const q = e.target.dataset.confirm; if (q && !confirm(q)) e.preventDefault(); });
    begin();
})();
