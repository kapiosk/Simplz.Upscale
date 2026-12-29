// Suggests accounts by name or email while typing. Without this script the box takes an email.
for (const input of document.querySelectorAll('input[data-people]')) {
    const list = document.getElementById(input.getAttribute('aria-controls'));
    let people = [], at = -1, asked = 0, timer;

    const close = () => { list.hidden = true; at = -1; input.setAttribute('aria-expanded', 'false'); input.removeAttribute('aria-activedescendant'); };
    const mark = index => {
        at = index;
        [...list.children].forEach((row, i) => row.setAttribute('aria-selected', i === at));
        list.children[at]?.scrollIntoView({ block: 'nearest' });
        if (at < 0) input.removeAttribute('aria-activedescendant'); else input.setAttribute('aria-activedescendant', list.children[at].id);
    };
    const choose = person => { asked++; clearTimeout(timer); input.value = person.email; input.setCustomValidity(''); close(); };
    const show = () => {
        list.replaceChildren(...people.map((person, i) => {
            const row = document.createElement('li'), name = document.createElement('strong'), email = document.createElement('small');
            row.id = `${list.id}-${i}`; row.role = 'option';
            name.textContent = person.name;
            email.textContent = person.email + (person.shared ? ' · Already shared' : '');
            row.append(name, email);
            row.addEventListener('mousedown', e => e.preventDefault()); // keeps the box focused
            row.addEventListener('click', () => choose(person));
            return row;
        }));
        list.hidden = people.length === 0;
        input.setAttribute('aria-expanded', String(!list.hidden));
        mark(-1);
    };
    const ask = async () => {
        const turn = ++asked;
        try {
            const answer = await fetch(input.dataset.people + encodeURIComponent(input.value.trim()));
            const found = answer.ok ? await answer.json() : [];
            if (turn !== asked || document.activeElement !== input) return; // something newer was typed, or they left
            people = found;
            show();
        } catch { close(); }
    };

    input.addEventListener('focus', ask);
    input.addEventListener('blur', close);
    input.addEventListener('input', () => { input.setCustomValidity(''); clearTimeout(timer); timer = setTimeout(ask, 150); });
    input.addEventListener('invalid', () => { if (input.value) input.setCustomValidity('Choose someone from the list, or type their whole email.'); });
    input.addEventListener('keydown', e => {
        if (list.hidden) { if (e.key === 'ArrowDown') { e.preventDefault(); ask(); } return; }
        if (e.key === 'ArrowDown' || e.key === 'ArrowUp') { e.preventDefault(); mark((at + (e.key === 'ArrowDown' ? 1 : at < 0 ? 0 : -1) + people.length) % people.length); }
        else if (e.key === 'Enter' && at >= 0) { e.preventDefault(); choose(people[at]); }
        else if (e.key === 'Escape') close();
    });
}
