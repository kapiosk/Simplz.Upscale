const form = document.getElementById('restore');
const field = name => form.elements['Settings.' + name];

function label(input) {
    const time = 'time' in input.dataset, v = +input.value;
    input.closest('label').querySelector('output').textContent = time ? `${Math.floor(v / 60)}:${String(v % 60).padStart(2, '0')}` : v + (input.dataset.unit ?? '');
}
const ranges = [...form.querySelectorAll('input[type=range]')];
ranges.forEach(input => { label(input); input.addEventListener('input', () => label(input)); });

for (const preset of form.querySelectorAll('[data-values]')) preset.addEventListener('change', () => {
    const values = JSON.parse(preset.dataset.values);
    // Trimmed edges belong to this video, not to a preset.
    for (const name of ['Clarity', 'Stripes', 'Steady', 'Colour', 'Brighten', 'Saturation', 'Detail', 'Noise', 'Sound']) field(name).value = values[name];
    ranges.forEach(label);
});
form.querySelector('details').addEventListener('input', () => form.querySelectorAll('[data-values]').forEach(p => p.checked = false));
