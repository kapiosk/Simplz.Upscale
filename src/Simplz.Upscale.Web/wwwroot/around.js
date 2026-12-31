// Looking around in 360 video: with the mouse, a finger or the keys, by moving the phone, in a cardboard viewer, or with VR glasses.
(() => {
    const box = document.querySelector('.player[data-around]'), video = box?.querySelector('video');
    if (!video) return;
    const canvas = document.createElement('canvas');
    let sphere;
    try { sphere = new Sphere(canvas); } catch { return; } // without WebGL the flat map still plays

    const text = box.querySelector('.watermark')?.textContent;
    box.querySelector('.watermark')?.remove();
    box.querySelector('[data-fullscreen]')?.remove();
    if (text) sphere.write(text);
    video.controls = false;
    canvas.tabIndex = 0;
    canvas.setAttribute('role', 'img');
    canvas.setAttribute('aria-label', '360 video. Drag, or use the arrow keys, to look around.');
    video.after(canvas);
    box.classList.add('around');

    const bar = document.createElement('div');
    bar.className = 'around-bar';
    const button = (label, title, action) => {
        const b = document.createElement('button');
        b.type = 'button'; b.textContent = label; b.title = title;
        if (label.length < 3) b.setAttribute('aria-label', title);
        b.addEventListener('click', action);
        return b;
    };
    const range = (max, title) => {
        const r = document.createElement('input');
        Object.assign(r, { type: 'range', min: 0, max, step: 'any', value: 0 });
        r.setAttribute('aria-label', title);
        return r;
    };
    const play = button('▶', 'Play', toggle), seek = range(1, 'Moment'), clock = document.createElement('span'), sound = button('🔊', 'Sound off', () => { video.muted = !video.muted; });
    const phone = button('Move phone', 'Look around by moving the phone', () => follow(!motion)), card = button('Cardboard', 'Two pictures, for a cardboard viewer', () => cardboard(true));
    const glasses = button('VR glasses', 'Watch with VR glasses', headset), full = button('Full screen', 'Full screen', () => filled(!isFilled()));
    const leave = button('✕', 'Leave cardboard', () => cardboard(false));
    leave.className = 'leave';
    phone.setAttribute('aria-pressed', 'false');
    leave.hidden = phone.hidden = card.hidden = glasses.hidden = true;
    const line = document.createElement('div'), row = document.createElement('div');
    const note = document.createElement('p');
    note.className = 'around-note';
    note.setAttribute('role', 'status');
    line.append(play, seek, clock, sound);
    row.append(phone, card, glasses, full);
    bar.append(line, row, note);
    box.append(bar, leave);

    let yaw = 0, pitch = 0, field = 90, motion = null, start = null, two = false, session = null, dirty = true, lock = null;
    window.viewer = { look: () => ({ yaw: Math.round(((yaw + 180) % 360 + 360) % 360 - 180), pitch: Math.round(pitch), field: Math.round(field) }), video };

    // ---------------------------------------------------------------- playing
    function toggle() { video.paused ? video.play().catch(() => { }) : video.pause(); }
    const awake = async () => {
        try {
            if (!video.paused && !lock) { lock = await navigator.wakeLock?.request('screen'); lock?.addEventListener('release', () => lock = null); }
            else if (video.paused) await lock?.release();
        } catch { /* the screen may then go dark */ }
    };
    for (const e of ['play', 'pause']) video.addEventListener(e, () => { play.textContent = video.paused ? '▶' : '❚❚'; play.setAttribute('aria-label', video.paused ? 'Play' : 'Pause'); awake(); wake(); });
    video.addEventListener('volumechange', () => { sound.textContent = video.muted ? '🔇' : '🔊'; sound.setAttribute('aria-label', video.muted ? 'Sound on' : 'Sound off'); });
    const time = () => {
        const all = video.duration || 0;
        if (!seek.matches(':active')) seek.value = all ? video.currentTime / all : 0;
        clock.textContent = `${writeTime(video.currentTime, 0)} / ${writeTime(all, 0)}`;
        dirty = true;
    };
    for (const e of ['timeupdate', 'loadedmetadata', 'loadeddata', 'seeked']) video.addEventListener(e, time);
    seek.addEventListener('input', () => { if (video.duration) video.currentTime = seek.value * video.duration; });
    time();

    // ---------------------------------------------------------------- looking
    const turnBy = (right, up) => { yaw = (yaw + right) % 360; pitch = Math.max(-90, Math.min(90, pitch + up)); dirty = true; };
    const zoom = by => { field = Math.max(35, Math.min(130, field * by)); dirty = true; };
    const fingers = new Map();
    let moved = 0, apart = 0;
    canvas.addEventListener('pointerdown', e => { canvas.setPointerCapture(e.pointerId); fingers.set(e.pointerId, e); moved = 0; apart = 0; });
    canvas.addEventListener('pointermove', e => {
        const last = fingers.get(e.pointerId);
        if (!last) return;
        fingers.set(e.pointerId, e);
        if (fingers.size === 2) {
            const [a, b] = [...fingers.values()], now = Math.hypot(a.clientX - b.clientX, a.clientY - b.clientY);
            if (apart) zoom(apart / now);
            apart = now; moved = 99;
            return;
        }
        const [x, y] = [e.clientX - last.clientX, e.clientY - last.clientY], scale = field / Math.max(canvas.clientWidth, canvas.clientHeight);
        moved += Math.abs(x) + Math.abs(y);
        turnBy(-x * scale, motion ? 0 : y * scale);
    });
    for (const e of ['pointerup', 'pointercancel']) canvas.addEventListener(e, event => { fingers.delete(event.pointerId); apart = 0; if (e === 'pointerup' && moved < 6) toggle(); });
    canvas.addEventListener('wheel', e => { e.preventDefault(); zoom(e.deltaY > 0 ? 1.08 : 1 / 1.08); }, { passive: false });
    canvas.addEventListener('keydown', e => {
        const act = { ArrowLeft: () => turnBy(-5, 0), ArrowRight: () => turnBy(5, 0), ArrowUp: () => turnBy(0, 5), ArrowDown: () => turnBy(0, -5), '+': () => zoom(1 / 1.1), '=': () => zoom(1 / 1.1), '-': () => zoom(1.1), ' ': toggle, Escape: () => two && cardboard(false) }[e.key];
        if (act) { e.preventDefault(); act(); }
    });

    // The phone says how it is held; this turns it into where it looks.
    const times = (a, b) => [0, 1, 2].flatMap(c => [0, 1, 2].map(r => a[r] * b[c * 3] + a[r + 3] * b[c * 3 + 1] + a[r + 6] * b[c * 3 + 2]));
    const spin = (axis, degrees) => {
        const r = degrees * Math.PI / 180, s = Math.sin(r), c = Math.cos(r);
        return axis === 'x' ? [1, 0, 0, 0, c, s, 0, -s, c] : axis === 'y' ? [c, 0, -s, 0, 1, 0, s, 0, c] : [c, s, 0, -s, c, 0, 0, 0, 1];
    };
    function hold(e) {
        if (e.alpha === null && e.beta === null) return;
        const angle = screen.orientation?.angle ?? window.orientation ?? 0;
        // earth (east, north, up) to the scene (right, up, back)
        let m = times([1, 0, 0, 0, 0, -1, 0, 1, 0], times(times(times(spin('z', e.alpha || 0), spin('x', e.beta || 0)), spin('y', e.gamma || 0)), spin('z', -angle)));
        start ??= Math.atan2(-m[6], m[8]) * 180 / Math.PI; // what is in front now becomes the front
        motion = times(spin('y', start), m);
        dirty = true;
    }
    async function follow(on) {
        if (!on) { removeEventListener('deviceorientation', hold); motion = start = null; phone.setAttribute('aria-pressed', 'false'); dirty = true; return true; }
        let allowed = 'granted';
        try { allowed = await window.DeviceOrientationEvent?.requestPermission?.() ?? allowed; } catch { allowed = 'denied'; }
        note.textContent = allowed === 'granted' ? '' : 'The browser does not let this page see how the phone moves. Allow motion sensors for this site in the browser settings, then load the page again. Until then, drag to look around.';
        if (allowed !== 'granted') return false;
        [start, pitch] = [null, 0];
        motion = Sphere.turn(0, 0);
        addEventListener('deviceorientation', hold);
        phone.setAttribute('aria-pressed', 'true');
        return true;
    }
    if (window.DeviceOrientationEvent && matchMedia('(pointer: coarse)').matches) phone.hidden = card.hidden = false;

    const isFilled = () => document.fullscreenElement === box || box.classList.contains('filled');
    async function filled(on) {
        if (on) { try { await box.requestFullscreen(); } catch { box.classList.add('filled'); } } // iPhones have no full screen for this
        else { if (document.fullscreenElement) await document.exitFullscreen(); box.classList.remove('filled'); }
        shown();
    }
    const shown = () => { full.textContent = isFilled() ? 'Exit full screen' : 'Full screen'; if (!isFilled() && two) cardboard(false); dirty = true; wake(); };
    document.addEventListener('fullscreenchange', shown);

    async function cardboard(on) {
        if (on === two) return;
        if (on) {
            await follow(true); // asks for permission, which only a tap may do
            await filled(true);
            two = true;
            try { await screen.orientation.lock('landscape'); } catch { /* then the person turns the phone */ }
            video.play().catch(() => { });
        } else {
            two = false;
            try { screen.orientation.unlock(); } catch { /* it was not locked */ }
            await follow(false);
            if (isFilled()) await filled(false);
        }
        box.classList.toggle('two', two);
        leave.hidden = !two;
        dirty = true;
    }

    // ---------------------------------------------------------------- VR glasses
    navigator.xr?.isSessionSupported('immersive-vr').then(ok => glasses.hidden = !ok).catch(() => { });
    async function headset() {
        const gl = sphere.gl;
        try {
            session = await navigator.xr.requestSession('immersive-vr');
            await gl.makeXRCompatible();
            const layer = new XRWebGLLayer(session, gl);
            session.updateRenderState({ baseLayer: layer });
            const space = await session.requestReferenceSpace('local');
            session.addEventListener('select', toggle);
            session.addEventListener('end', () => { session = null; gl.bindFramebuffer(gl.FRAMEBUFFER, null); dirty = true; wake(); });
            const from = Sphere.turn(yaw, 0);
            const frame = (_, f) => {
                if (!session) return;
                session.requestAnimationFrame(frame);
                const pose = f.getViewerPose(space);
                gl.bindFramebuffer(gl.FRAMEBUFFER, layer.framebuffer);
                sphere.take(video);
                drift();
                for (const view of pose?.views ?? []) {
                    const p = view.projectionMatrix, m = view.transform.matrix, v = layer.getViewport(view);
                    sphere.draw(times(from, [m[0], m[1], m[2], m[4], m[5], m[6], m[8], m[9], m[10]]), [1 / p[0], 1 / p[5], p[8] / p[0], p[9] / p[5]], 0, [v.x, v.y, v.width, v.height]);
                }
            };
            session.requestAnimationFrame(frame);
            video.play().catch(() => { });
        } catch (e) {
            await session?.end().catch(() => { });
            session = null;
            glasses.textContent = 'VR glasses did not answer';
        }
    }

    // ---------------------------------------------------------------- drawing
    let written = 0;
    function drift() { // the name stays in sight and moves now and then
        if (!sphere.mark || performance.now() - written < 8000) return;
        written = performance.now();
        const m = motion ? times(Sphere.turn(yaw, 0), motion) : Sphere.turn(yaw, pitch);
        sphere.mark = [Math.atan2(-m[6], m[8]) + (Math.random() - .5) * .6, Math.max(-1.2, Math.min(1.2, Math.asin(Math.max(-1, Math.min(1, -m[7]))) + (Math.random() - .5) * .5))];
    }
    let going = false;
    function wake() { if (!going && !session) { going = true; requestAnimationFrame(draw); } }
    function draw() {
        going = false;
        if (session) return;
        if (!document.hidden) {
            const scale = Math.min(devicePixelRatio || 1, 2), [w, h] = [Math.round(canvas.clientWidth * scale), Math.round(canvas.clientHeight * scale)];
            if (canvas.width !== w || canvas.height !== h) { [canvas.width, canvas.height] = [w, h]; dirty = true; }
            if ((dirty || !video.paused) && w && h) {
                dirty = false;
                sphere.take(video);
                drift();
                const turn = motion ? times(Sphere.turn(yaw, 0), motion) : null;
                if (two) {
                    const half = Math.floor(w / 2), wide = .77;
                    for (const x of [0, half]) sphere.draw(turn ?? Sphere.turn(yaw, pitch), [wide, wide * h / half, 0, 0], 1, [x, 0, half, h]);
                } else if (turn) {
                    const most = Math.tan(field * Math.PI / 360);
                    sphere.draw(turn, [w >= h ? most : most * w / h, w >= h ? most * h / w : most, 0, 0], 0, [0, 0, w, h]);
                } else sphere.look(yaw, pitch, field);
            }
        }
        wake();
    }
    wake();
})();
