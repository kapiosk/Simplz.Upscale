// Keeps the list of jobs up to date.
const jobs = document.getElementById('jobs');
setInterval(async () => {
    if (document.hidden || jobs.contains(document.activeElement)) return;
    try {
        const response = await fetch(jobs.dataset.refresh);
        if (!response.ok || response.redirected) return;
        const text = await response.text();
        if (text !== jobs.dataset.last) jobs.innerHTML = jobs.dataset.last = text;
    } catch { /* try again next time */ }
}, 5000);

jobs.addEventListener('submit', event => {
    const question = event.target.dataset.confirm;
    if (question && !confirm(question)) event.preventDefault();
});
