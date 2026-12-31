const video = document.querySelector('video[data-stream]');
if (video) {
    const box = video.closest('.player');
    const fail = () => {
        const note = box.querySelector('.player-error');
        note.textContent = 'The video stopped. The link may have ended; reload the page to try again.';
        note.hidden = false;
    };
    if (window.Hls?.isSupported()) {
        const hls = new Hls({ maxBufferLength: 30 });
        hls.on(Hls.Events.ERROR, (_, data) => { if (data.fatal) { hls.destroy(); fail(); } });
        hls.loadSource(video.dataset.stream);
        hls.attachMedia(video);
    } else {
        video.src = video.dataset.stream; // iPhones play the encrypted stream themselves
        video.addEventListener('error', fail);
    }
    if (video.dataset.protected === 'true') video.addEventListener('contextmenu', e => e.preventDefault());

    const full = box.querySelector('[data-fullscreen]');
    if (full && document.fullscreenEnabled) {
        full.hidden = false;
        full.addEventListener('click', () => document.fullscreenElement ? document.exitFullscreen() : box.requestFullscreen());
        document.addEventListener('fullscreenchange', () => full.textContent = document.fullscreenElement ? 'Exit full screen' : 'Full screen');
    }

    // The name moves around on the picture itself (not the black bars), so it cannot simply be cropped away.
    const mark = box.querySelector('.watermark');
    if (mark) {
        const move = () => {
            const ratio = video.videoWidth / video.videoHeight || 16 / 9;
            const width = Math.min(video.clientWidth, video.clientHeight * ratio), height = width / ratio;
            const place = (outer, inner, size) => (outer - inner) / 2 + inner * .04 + Math.random() * Math.max(0, inner * .84 - size);
            mark.style.left = place(video.clientWidth, width, mark.offsetWidth) + 'px';
            mark.style.top = video.offsetTop + place(video.clientHeight, height, mark.offsetHeight) + 'px';
        };
        video.addEventListener('loadedmetadata', move);
        addEventListener('resize', move);
        document.addEventListener('fullscreenchange', () => setTimeout(move, 300));
        setInterval(move, 15000);
        move();
    }
}

for (const button of document.querySelectorAll('[data-copy]')) button.addEventListener('click', async () => {
    const input = button.previousElementSibling;
    input.select();
    try { await navigator.clipboard.writeText(input.value); } catch { document.execCommand('copy'); }
    button.textContent = 'Copied';
    setTimeout(() => button.textContent = 'Copy', 2000);
});
for (const form of document.querySelectorAll('[data-confirm]')) form.addEventListener('submit', e => { if (!confirm(form.dataset.confirm)) e.preventDefault(); });
// Shows progress, but never while someone is watching or filling in a form.
let busy = false;
document.addEventListener('input', () => busy = true);
if (document.querySelector('[data-pending=true]')) setInterval(() => { if (!busy && !document.hidden && (!video || video.paused) && !document.querySelector('details[open]')) location.reload(); }, 10000);
