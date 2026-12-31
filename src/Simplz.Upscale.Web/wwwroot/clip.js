// Fills in the clip form with what the player shows now.
(() => {
    const form = document.getElementById('clip'), video = document.querySelector('video[data-stream]');
    if (!form || !video) return;
    for (const button of form.querySelectorAll('[data-now]')) {
        button.hidden = false;
        button.addEventListener('click', () => { form.elements[button.dataset.now].value = writeTime(video.currentTime); });
    }
    const here = form.querySelector('[data-look]');
    if (here && window.viewer) {
        here.hidden = false;
        here.addEventListener('click', () => {
            const look = window.viewer.look();
            for (const name of ['yaw', 'pitch', 'field']) form.elements[name].value = look[name];
        });
    }
})();
