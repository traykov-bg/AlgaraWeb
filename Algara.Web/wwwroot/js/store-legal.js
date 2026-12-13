(() => {
    'use strict';
    const side = document.querySelector('.ixDocSide');
    if (!side) return;

    const toggle = side.querySelector('.ixDocToggle');
    const count = toggle.querySelector('span');
    const index = side.querySelector('.ixDocIndex');
    const links = Array.from(index.querySelectorAll('a'));
    const headings = links.map(link => document.getElementById(link.hash.slice(1)));
    let active;

    function revealCurrent() {
        if (!index.clientHeight || !active) return;
        const top = active.offsetTop;
        const bottom = top + active.offsetHeight;
        if (top < index.scrollTop) index.scrollTop = top;
        else if (bottom > index.scrollTop + index.clientHeight) index.scrollTop = bottom - index.clientHeight;
    }

    function followReading() {
        let current = 0;
        const atEnd = window.scrollY + window.innerHeight >= document.documentElement.scrollHeight - 1;
        const boundary = atEnd ? window.innerHeight : Math.max(92, window.innerHeight * .23);
        for (const [i, heading] of headings.entries()) {
            const top = heading.getBoundingClientRect().top;
            if (heading === document.activeElement && top >= 0 && top < window.innerHeight) {
                current = i;
                break;
            }
            if (top <= boundary) current = i;
        }
        if (active === links[current]) return;
        active?.removeAttribute('aria-current');
        active = links[current];
        active.setAttribute('aria-current', 'location');
        count.textContent = String(current + 1).padStart(2, '0') + ' / ' + links.length;
        if (!index.contains(document.activeElement)) revealCurrent();
    }

    function collapse() {
        toggle.setAttribute('aria-expanded', 'false');
    }

    side.classList.add('enhanced');
    toggle.hidden = false;
    toggle.addEventListener('click', () => {
        const opening = toggle.getAttribute('aria-expanded') === 'false';
        toggle.setAttribute('aria-expanded', String(opening));
        if (opening) revealCurrent();
    });
    side.addEventListener('keydown', event => {
        if (event.key === 'Escape' && toggle.getAttribute('aria-expanded') === 'true') {
            collapse();
            toggle.focus();
        }
    });
    document.addEventListener('click', event => {
        if (!toggle.contains(event.target)) collapse();
    });
    document.addEventListener('focusin', event => {
        if (!side.contains(event.target)) collapse();
    });

    window.addEventListener('scroll', followReading, { passive: true });
    window.addEventListener('hashchange', followReading);
    window.addEventListener('resize', () => {
        followReading();
        revealCurrent();
    });
    followReading();
})();
