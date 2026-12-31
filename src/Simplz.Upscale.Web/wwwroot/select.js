// Ticks all videos at once, and asks for at least one before sharing or making a project.
const all = document.querySelector('[data-all]'), form = document.getElementById('share-several');
const boxes = [...document.querySelectorAll('input[name=ids]')], master = all?.querySelector('input'), button = document.querySelector('.finish button'), project = document.querySelector('[data-any]');
const count = () => {
    const ticked = boxes.filter(b => b.checked).length;
    master.checked = ticked === boxes.length;
    master.indeterminate = ticked > 0 && ticked < boxes.length;
    button.disabled = ticked === 0;
    if (project) project.disabled = ticked === 0;
    button.textContent = ticked === 0 ? 'Share' : ticked === 1 ? 'Share 1 video' : `Share ${ticked} videos`;
};
if (form) {
    all.hidden = false;
    master.addEventListener('change', () => { boxes.forEach(b => b.checked = master.checked); count(); });
    boxes.forEach(b => b.addEventListener('change', count));
    count();
}
