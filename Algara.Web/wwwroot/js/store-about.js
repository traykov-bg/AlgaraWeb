(() => {
    const group = document.querySelector('.ixSamples');
    const fabric = document.getElementById('ixFabric');
    const colour = document.getElementById('ixColour');
    if (!group || !fabric || !colour) return;

    const samples = group.querySelectorAll('button');
    for (const sample of samples) {
        sample.addEventListener('click', () => {
            for (const item of samples) item.setAttribute('aria-pressed', String(sample === item));
            fabric.src = sample.querySelector('img').src;
            colour.textContent = sample.getAttribute('aria-label');
        });
    }
    group.hidden = false;
})();
