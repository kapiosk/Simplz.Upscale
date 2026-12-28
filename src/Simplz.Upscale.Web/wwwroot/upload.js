// Sends each file in pieces. If the connection drops, a piece is retried; choosing the same file again continues it.
const list = document.getElementById('uploads');
const picker = document.getElementById('files');
let active = 0;

picker.addEventListener('change', async () => {
    const files = [...picker.files];
    picker.value = '';
    for (const row of files.map(show)) await send(row);
    if (active === 0 && files.length && !list.querySelector('.error')) location.reload();
});
addEventListener('beforeunload', e => { if (active) e.preventDefault(); });

function show(file) {
    const box = document.createElement('div');
    box.className = 'notice upload';
    const name = document.createElement('strong'), text = document.createElement('small'), bar = document.createElement('progress');
    name.textContent = file.name;
    text.textContent = 'Waiting';
    bar.max = file.size || 1;
    bar.value = 0;
    bar.setAttribute('aria-label', 'Upload progress of ' + file.name);
    box.append(name, text, bar);
    list.append(box);
    return { file, text, bar };
}

async function call(url, options) {
    for (let attempt = 0; ; attempt++) {
        try {
            const response = await fetch(url, options);
            if (response.ok) return response;
            if (response.status < 500 || attempt === 5) throw Object.assign(new Error(response.status === 401 ? 'Please sign in again.' : (await response.text()).replace(/^"|"$/g, '') || 'The upload was refused.'), { final: true });
        } catch (error) {
            if (error.final || attempt === 5) throw error;
        }
        await new Promise(done => setTimeout(done, 1000 * 2 ** attempt));
    }
}

async function send({ file, text, bar }) {
    active++;
    try {
        const json = { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ fileName: file.name, size: file.size }) };
        const upload = await (await call('/api/uploads', json)).json();
        const have = new Set(upload.have);
        let next = 1;
        const sendPieces = async () => { while (next <= upload.parts) {
            const n = next++;
            const piece = file.slice((n - 1) * upload.partSize, n * upload.partSize);
            if (!have.has(n)) await call(`/api/uploads/${upload.id}/parts/${n}`, { method: 'PUT', body: piece });
            bar.value += piece.size;
            text.textContent = `Uploading, ${Math.floor(bar.value / file.size * 100)}%`;
        } };
        await Promise.all([sendPieces(), sendPieces(), sendPieces()]);
        await call(`/api/uploads/${upload.id}/complete`, { method: 'POST' });
        text.textContent = 'Uploaded';
    } catch (error) {
        text.className = 'error';
        text.textContent = (error.final ? error.message : 'The connection was lost.') + ' Choose the same file again to continue.';
    } finally {
        active--;
    }
}

if (document.querySelector('[data-pending=true]')) setInterval(() => { if (!active) location.reload(); }, 10000);
